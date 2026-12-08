// Lab 4, Part 1: publisher / subscriber / topic list over the broker's HTTP API.
//   HttpPubSub publish   <broker> <topic> <name> [token]   every line you type is published
//   HttpPubSub subscribe <broker> <topic>                 shows the messages as they arrive
//   HttpPubSub topics    <broker>                         lists the topics
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 2)
{
    Console.WriteLine("""
        Usage:
          HttpPubSub publish   <broker> <topic> <name> [token]
          HttpPubSub subscribe <broker> <topic>
          HttpPubSub topics    <broker>
        e.g. HttpPubSub subscribe http://localhost:8080 grades
        """);
    return 1;
}

var http = new HttpClient
{
    BaseAddress = new Uri(args[1].TrimEnd('/') + "/"),
    Timeout = Timeout.InfiniteTimeSpan,   // a stream never ends; publish uses its own time limit
};

switch (args[0])
{
    case "publish" when args.Length >= 4: return await Publish(http, args[2], args[3], args.Length > 4 ? args[4] : null);
    case "subscribe" when args.Length >= 3: await Subscribe(http, args[2]); return 0;
    case "topics": return await Topics(http);
    default: Console.WriteLine("bad arguments, run without arguments for help"); return 1;
}

static async Task<int> Publish(HttpClient http, string topic, string name, string? token)
{
    if (token == null)
    {
        Console.Write($"token of {name} (from the broker's tokens.json): ");
        token = ReadSecret();
    }
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    Console.WriteLine($"publishing to [{topic}] as {name}. Type a line and press Enter (empty line or Ctrl+Z to stop).");

    while (Console.ReadLine() is { } line && line.Length > 0)
    {
        string json = JsonSerializer.Serialize(new { sender = name, body = line });
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var res = await http.PostAsync($"topics/{topic}/messages", content, cts.Token);
            string answer = await res.Content.ReadAsStringAsync();
            if (res.StatusCode == HttpStatusCode.Accepted)
            {
                using var doc = JsonDocument.Parse(answer);
                Console.WriteLine($"  accepted: #{doc.RootElement.GetProperty("id")} at {doc.RootElement.GetProperty("time").GetDateTime().ToLocalTime():HH:mm:ss}");
            }
            else
            {
                Console.WriteLine($"  {(int)res.StatusCode} {res.StatusCode}: {answer}");
                if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return 2;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // POST is not idempotent: we don't resend automatically (it could be published twice).
            Console.WriteLine($"  not sent, broker unreachable: {e.Message}");
        }
    }
    return 0;
}

static async Task Subscribe(HttpClient http, string topic)
{
    long? lastId = null;   // after a reconnect we ask for the messages after the last one we showed
    while (true)
    {
        try
        {
            string path = $"topics/{topic}/stream" + (lastId == null ? "" : $"?after={lastId}");
            using var res = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead);
            if (!res.IsSuccessStatusCode)
            {
                Console.WriteLine($"{(int)res.StatusCode} {res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
                if ((int)res.StatusCode < 500) return;   // our mistake, asking again won't help
            }
            else
            {
                if (lastId == null && res.Headers.TryGetValues("X-Last-Id", out var v)) lastId = long.Parse(v.First());
                Console.WriteLine($"subscribed to [{topic}] (last id {lastId}), waiting for messages, Ctrl+C to stop");
                using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(), Encoding.UTF8);
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line.Trim().Length == 0) continue;   // keep-alive line
                    using var doc = JsonDocument.Parse(line);
                    var m = doc.RootElement;
                    long id = m.GetProperty("id").GetInt64();
                    Console.WriteLine($"[{m.GetProperty("topic").GetString()}] {m.GetProperty("sender").GetString()}: " +
                                      $"{m.GetProperty("body").GetString()}   (#{id}, {m.GetProperty("time").GetDateTime().ToLocalTime():HH:mm:ss})");
                    lastId = id;
                }
                Console.WriteLine("the broker closed the stream");
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            Console.WriteLine($"broker unreachable: {e.Message}");
        }
        Console.WriteLine("trying again in 2 s ...");   // GET is safe to repeat
        await Task.Delay(2000);
    }
}

static async Task<int> Topics(HttpClient http)
{
    try
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync("topics"));
        Console.WriteLine($"{doc.RootElement.GetArrayLength()} topics");
        foreach (var t in doc.RootElement.EnumerateArray())
            Console.WriteLine($"  {t.GetProperty("topic").GetString(),-15} {t.GetProperty("size").GetInt64(),6} messages {t.GetProperty("subscribers").GetInt32(),4} subscribers");
        return 0;
    }
    catch (HttpRequestException e)
    {
        Console.WriteLine($"broker unreachable: {e.Message}");
        return 2;
    }
}

// The token is typed without showing it: every character is printed as '*'.
static string ReadSecret()
{
    if (Console.IsInputRedirected) return Console.ReadLine()?.Trim() ?? "";
    var typed = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return typed.ToString().Trim(); }
        if (key.Key == ConsoleKey.Backspace)
        {
            if (typed.Length > 0) { typed.Length--; Console.Write("\b \b"); }
        }
        else if (!char.IsControl(key.KeyChar)) { typed.Append(key.KeyChar); Console.Write('*'); }
    }
}
