using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace BrokerCore;

// A message as the broker keeps it: the broker adds the id (1, 2, 3 ... per topic) and the time (UTC).
public sealed record Message(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("topic")] string Topic,
    [property: JsonPropertyName("sender")] string Sender,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("time")] DateTime Time);

public sealed record TopicInfo(
    [property: JsonPropertyName("topic")] string Topic,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("subscribers")] int Subscribers);

// One topic: its messages and its subscribers, both guarded by Lock.
public sealed class Topic
{
    public string Name { get; }
    public object Lock { get; } = new();
    public List<Message> Messages { get; } = new();
    public List<Subscriber> Subscribers { get; } = new();
    public long LastId => Messages.Count == 0 ? 0 : Messages[^1].Id;

    public Topic(string name) => Name = name;
}

// One open subscription (an open HTTP answer or a gRPC stream).
// The delivery task drops messages in its mailbox; the HTTP/gRPC loop of this subscriber sends them.
// So a slow or dead subscriber only slows down itself.
public sealed class Subscriber
{
    private static long _next;

    public long Number { get; } = Interlocked.Increment(ref _next);
    public string Topic { get; }
    public string Client { get; }
    public Channel<Message> Mailbox { get; } = Channel.CreateUnbounded<Message>(new() { SingleReader = true });
    public long LastQueued { get; set; }   // highest id put in the mailbox (guarded by the topic lock)

    public Subscriber(string topic, string client)
    {
        Topic = topic;
        Client = client;
    }
}

public static class Rules
{
    public const int MaxBody = 4000;
    public const int MaxSender = 40;

    private static readonly Regex TopicName = new("^[a-z0-9_-]{1,40}$", RegexOptions.Compiled);

    public static bool IsTopic(string? s) => s != null && TopicName.IsMatch(s);

    // null = ok, otherwise the reason
    public static string? CheckPublish(string? topic, string? sender, string? body)
    {
        if (!IsTopic(topic)) return "bad topic name (1-40 of a-z 0-9 - _)";
        if (string.IsNullOrWhiteSpace(sender) || sender.Length > MaxSender) return $"sender must have 1-{MaxSender} characters";
        if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBody) return $"body must have 1-{MaxBody} characters";
        return null;
    }
}
