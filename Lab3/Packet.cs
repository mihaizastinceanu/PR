using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lab3;

// One datagram = one flat JSON object, all values are strings, UTF-8.
// Common fields: app, v, type, id (random per run, identifies the peer), name.
public sealed class Packet
{
    public const string App = "lanchat-mz";
    public const string Version = "1";
    public const string NamePattern = "^[A-Za-z0-9_.-]{1,20}$";
    public const int MaxText = 500;

    private static readonly string[] Types = { "join", "here", "taken", "ping", "bye", "msg", "pm" };

    public Dictionary<string, string> Fields { get; } = new();

    public string Type => Fields["type"];
    public string Id => Fields["id"];
    public string Name => Fields["name"];
    public string? this[string key]
    {
        get => Fields.TryGetValue(key, out var v) ? v : null;
        set { if (value != null) Fields[key] = value; }
    }

    public static Packet Create(string type, string id, string name)
    {
        var p = new Packet();
        p["app"] = App;
        p["v"] = Version;
        p["type"] = type;
        p["id"] = id;
        p["name"] = name;
        return p;
    }

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(Fields);

    public override string ToString() => Encoding.UTF8.GetString(ToBytes());

    // Returns null and the reason when the datagram is not a valid message of this chat.
    public static Packet? Parse(byte[] data, int length, out string error)
    {
        error = "";
        Dictionary<string, string>? fields;
        try
        {
            fields = JsonSerializer.Deserialize<Dictionary<string, string>>(new ReadOnlySpan<byte>(data, 0, length));
        }
        catch (Exception e) when (e is JsonException or ArgumentException or DecoderFallbackException)
        {
            error = "not a flat JSON object of strings";
            return null;
        }
        if (fields == null) { error = "empty"; return null; }

        var p = new Packet();
        foreach (var (k, v) in fields) p.Fields[k] = v;

        if (p["app"] != App || p["v"] != Version) { error = "other application or version"; return null; }
        if (p["type"] is not { } type || Array.IndexOf(Types, type) < 0) { error = "unknown type"; return null; }
        if (string.IsNullOrEmpty(p["id"]) || p["id"]!.Length > 64) { error = "bad id"; return null; }
        if (p["name"] is not { } name || !Regex.IsMatch(name, NamePattern)) { error = "bad name"; return null; }
        if (type == "msg" && (p["mid"] is null || p["text"] is not { } t || t.Length == 0 || t.Length > MaxText))
        {
            error = "bad general message (no mid, or text empty / over 500 characters)";
            return null;
        }
        if (type == "pm" && (p["nonce"] is null || p["data"] is null)) { error = "bad private message"; return null; }
        return p;
    }
}
