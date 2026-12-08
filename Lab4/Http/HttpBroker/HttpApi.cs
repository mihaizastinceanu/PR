using System.Net;
using System.Text;
using System.Text.Json;
using BrokerCore;

namespace HttpBroker;

// The 3 requests:
//   POST /topics/{topic}/messages   publish            -> 202 Accepted + the message
//   GET  /topics/{topic}/stream     subscribe          -> 200, an answer that stays open (one JSON per line)
//   GET  /topics                    list the topics    -> 200
public sealed class HttpApi
{
    private const int MaxRequestBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new();

    private readonly Broker _broker;
    private readonly Tokens _tokens;

    public HttpApi(Broker broker, Tokens tokens)
    {
        _broker = broker;
        _tokens = tokens;
    }

    public async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        string client = req.RemoteEndPoint?.ToString() ?? "?";
        string what = $"{req.HttpMethod} {req.Url?.AbsolutePath}";
        string[] parts = (req.Url?.AbsolutePath ?? "/").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string topic = parts.Length >= 2 ? parts[1] : "-";
        try
        {
            if (parts.Length == 1 && parts[0] == "topics")
            {
                if (req.HttpMethod != "GET") { await MethodNotAllowed(ctx, "GET", client, what, topic); return; }
                await SendJson(ctx.Response, 200, _broker.ListTopics());
                Log.Request(client, what, "-", "-", "200 OK");
            }
            else if (parts.Length == 3 && parts[0] == "topics" && parts[2] == "messages")
            {
                if (req.HttpMethod != "POST") { await MethodNotAllowed(ctx, "POST", client, what, topic); return; }
                await Publish(ctx, topic, client, what);
            }
            else if (parts.Length == 3 && parts[0] == "topics" && parts[2] == "stream")
            {
                if (req.HttpMethod != "GET") { await MethodNotAllowed(ctx, "GET", client, what, topic); return; }
                await Stream(ctx, topic, client, what);
            }
            else
            {
                await Error(ctx.Response, 404, "no such address; use /topics, /topics/{topic}/messages, /topics/{topic}/stream");
                Log.Request(client, what, topic, "-", "404 Not Found");
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
        {
            Log.Request(client, what, topic, "-", "client gone: " + e.Message);
        }
        catch (Exception e)
        {
            Log.Request(client, what, topic, "-", $"500 Internal Server Error: {e.GetType().Name}: {e.Message}");
            try { await Error(ctx.Response, 500, "internal error"); } catch { }
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private async Task Publish(HttpListenerContext ctx, string topic, string client, string what)
    {
        var req = ctx.Request;

        // Task 3: who is it, and may it publish here?
        var publisher = _tokens.FromHeader(req.Headers["Authorization"]);
        if (publisher == null)
        {
            ctx.Response.AddHeader("WWW-Authenticate", "Bearer");
            await Error(ctx.Response, 401, "a valid token is needed: Authorization: Bearer <token>");
            Log.Request(client, what, topic, "-", "401 Unauthorized: no or unknown token");
            return;
        }
        if (!Rules.IsTopic(topic))
        {
            await Error(ctx.Response, 400, "bad topic name (1-40 of a-z 0-9 - _)");
            Log.Request(client, what, topic, "-", "400 Bad Request: topic name");
            return;
        }
        if (!publisher.MayPublishTo(topic))
        {
            await Error(ctx.Response, 403, $"{publisher.Name} may not publish to {topic}");
            Log.Request(client, what, topic, "-", $"403 Forbidden: {publisher.Name} may not publish to {topic}");
            return;
        }
        if (req.ContentType == null || !req.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            await Error(ctx.Response, 415, "send Content-Type: application/json");
            Log.Request(client, what, topic, "-", "415 Unsupported Media Type");
            return;
        }

        byte[]? body = await ReadBody(req);
        if (body == null)
        {
            await Error(ctx.Response, 413, $"request bigger than {MaxRequestBytes} bytes");
            Log.Request(client, what, topic, "-", "413 Content Too Large");
            return;
        }

        string? sender, text;
        try
        {
            using var doc = JsonDocument.Parse(body);
            sender = doc.RootElement.TryGetProperty("sender", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            text = doc.RootElement.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            await Error(ctx.Response, 400, "the body is not a JSON object");
            Log.Request(client, what, topic, "-", "400 Bad Request: bad JSON");
            return;
        }
        string? problem = Rules.CheckPublish(topic, sender, text);
        if (problem != null)
        {
            await Error(ctx.Response, 400, problem);
            Log.Request(client, what, topic, "-", "400 Bad Request: " + problem);
            return;
        }

        if (sender != publisher.Name)
        {
            // Nobody can publish in the name of somebody else.
            await Error(ctx.Response, 403, $"this token belongs to {publisher.Name}, not to {sender}");
            Log.Request(client, what, topic, "-", $"403 Forbidden: token of {publisher.Name} used as {sender}");
            return;
        }

        var msg = _broker.Publish(topic, sender!, text!);
        await SendJson(ctx.Response, 202, msg);
        Log.Request(client, what, topic, "#" + msg.Id, $"202 Accepted (token of {publisher.Name})");
    }

    private async Task Stream(HttpListenerContext ctx, string topic, string client, string what)
    {
        if (!Rules.IsTopic(topic))
        {
            await Error(ctx.Response, 400, "bad topic name (1-40 of a-z 0-9 - _)");
            Log.Request(client, what, topic, "-", "400 Bad Request: topic name");
            return;
        }
        long? after = null;
        string? afterText = ctx.Request.QueryString["after"];
        if (afterText != null)
        {
            if (!long.TryParse(afterText, out long a) || a < 0)
            {
                await Error(ctx.Response, 400, "after must be a message id (0 or more)");
                Log.Request(client, what, topic, "-", "400 Bad Request: after");
                return;
            }
            after = a;
        }

        var sub = _broker.Subscribe(topic, client, after, out long lastId);
        Log.Request(client, what, topic, "-", $"200 OK, subscribed (last id {lastId}{(after != null ? $", replay after {after}" : "")})");

        var res = ctx.Response;
        res.StatusCode = 200;
        res.ContentType = "application/x-ndjson; charset=utf-8";
        res.SendChunked = true;               // no end, so no Content-Length
        res.AddHeader("X-Last-Id", lastId.ToString());
        res.AddHeader("Cache-Control", "no-cache");
        var output = res.OutputStream;
        try
        {
            await output.WriteAsync("\n"u8.ToArray());   // an empty first line sends the headers at once
            await output.FlushAsync();

            // While nothing comes, send an empty line every 15 s: it keeps the connection alive
            // and finds out that a silent subscriber is gone.
            var reader = sub.Mailbox.Reader;
            while (true)
            {
                var wait = reader.WaitToReadAsync().AsTask();
                if (await Task.WhenAny(wait, Task.Delay(15_000)) != wait)
                {
                    await output.WriteAsync("\n"u8.ToArray());
                    await output.FlushAsync();
                    continue;
                }
                if (!await wait) break;
                while (reader.TryRead(out var msg))
                {
                    byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg, Json) + "\n");
                    await output.WriteAsync(line);
                    await output.FlushAsync();
                    Log.Request(client, "deliver", topic, "#" + msg.Id, "ok");
                }
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
        {
            Log.Request(client, "deliver", topic, "-", "failed: subscriber gone, removed");
        }
        finally
        {
            _broker.Unsubscribe(sub);
        }
    }

    private static async Task<byte[]?> ReadBody(HttpListenerRequest req)
    {
        if (req.ContentLength64 > MaxRequestBytes) return null;
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await req.InputStream.ReadAsync(buffer)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > MaxRequestBytes) return null;
        }
        return ms.ToArray();
    }

    private static async Task MethodNotAllowed(HttpListenerContext ctx, string allow, string client, string what, string topic)
    {
        ctx.Response.AddHeader("Allow", allow);
        await Error(ctx.Response, 405, $"use {allow}");
        Log.Request(client, what, topic, "-", "405 Method Not Allowed");
    }

    private static Task Error(HttpListenerResponse res, int code, string message) =>
        SendJson(res, code, new Dictionary<string, string> { ["error"] = message });

    private static async Task SendJson<T>(HttpListenerResponse res, int code, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        res.StatusCode = code;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
    }
}
