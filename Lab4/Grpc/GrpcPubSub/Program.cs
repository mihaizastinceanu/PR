// Lab 4, Part 2: publisher / subscriber / topic list over gRPC.
//   GrpcPubSub publish   <broker> <topic> <name> [token]
//   GrpcPubSub subscribe <broker> <topic>
//   GrpcPubSub topics    <broker>
using System.Text;
using Grpc.Core;
using Grpc.Net.Client;
using Lab4.Contract;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 2)
{
    Console.WriteLine("""
        Usage:
          GrpcPubSub publish   <broker> <topic> <name> [token]
          GrpcPubSub subscribe <broker> <topic>
          GrpcPubSub topics    <broker>
        e.g. GrpcPubSub subscribe http://localhost:50051 grades
        """);
    return 1;
}

using var channel = GrpcChannel.ForAddress(args[1]);
var client = new Broker.BrokerClient(channel);

switch (args[0])
{
    case "publish" when args.Length >= 4: return await Publish(client, args[2], args[3], args.Length > 4 ? args[4] : null);
    case "subscribe" when args.Length >= 3: await Subscribe(client, args[2]); return 0;
    case "topics": return await Topics(client);
    default: Console.WriteLine("bad arguments, run without arguments for help"); return 1;
}

static async Task<int> Publish(Broker.BrokerClient client, string topic, string name, string? token)
{
    if (token == null)
    {
        Console.Write($"token of {name} (from the broker's tokens.json): ");
        token = ReadSecret();
    }
    var headers = new Metadata { { "authorization", "Bearer " + token } };
    Console.WriteLine($"publishing to [{topic}] as {name}. Type a line and press Enter (empty line or Ctrl+Z to stop).");

    while (Console.ReadLine() is { } line && line.Length > 0)
    {
        try
        {
            var reply = await client.PublishAsync(new PublishRequest { Topic = topic, Sender = name, Body = line },
                                                  headers, deadline: DateTime.UtcNow.AddSeconds(10));
            Console.WriteLine($"  accepted: #{reply.Id} at {reply.Time.ToDateTime().ToLocalTime():HH:mm:ss}");
        }
        catch (RpcException e)
        {
            Console.WriteLine($"  {e.StatusCode}: {e.Status.Detail}");
            if (e.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied) return 2;
        }
    }
    return 0;
}

static async Task Subscribe(Broker.BrokerClient client, string topic)
{
    long? lastId = null;
    while (true)
    {
        try
        {
            var request = new SubscribeRequest { Topic = topic };
            if (lastId is long a) request.After = a;
            using var call = client.Subscribe(request);

            var headers = await call.ResponseHeadersAsync;
            if (lastId == null && headers.GetValue("last-id") is { } l) lastId = long.Parse(l);
            Console.WriteLine($"subscribed to [{topic}] (last id {lastId}), waiting for messages, Ctrl+C to stop");

            await foreach (var m in call.ResponseStream.ReadAllAsync())
            {
                Console.WriteLine($"[{m.Topic}] {m.Sender}: {m.Body}   (#{m.Id}, {m.Time.ToDateTime().ToLocalTime():HH:mm:ss})");
                lastId = m.Id;
            }
            Console.WriteLine("the broker closed the stream");
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.InvalidArgument)
        {
            Console.WriteLine($"{e.StatusCode}: {e.Status.Detail}");
            return;
        }
        catch (RpcException e)
        {
            Console.WriteLine($"broker unreachable: {e.StatusCode} {e.Status.Detail}");
        }
        Console.WriteLine("trying again in 2 s ...");
        await Task.Delay(2000);
    }
}

static async Task<int> Topics(Broker.BrokerClient client)
{
    try
    {
        var reply = await client.ListTopicsAsync(new ListTopicsRequest(), deadline: DateTime.UtcNow.AddSeconds(10));
        Console.WriteLine($"{reply.Topics.Count} topics");
        foreach (var t in reply.Topics)
            Console.WriteLine($"  {t.Topic,-15} {t.Size,6} messages {t.Subscribers,4} subscribers");
        return 0;
    }
    catch (RpcException e)
    {
        Console.WriteLine($"{e.StatusCode}: {e.Status.Detail}");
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
