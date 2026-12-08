using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrokerCore;

public sealed class Publisher
{
    [JsonPropertyName("token")] public string Token { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("topics")] public List<string> Topics { get; set; } = new();   // "*" = every topic

    public bool MayPublishTo(string topic) => Topics.Contains("*") || Topics.Contains(topic);
}

// Task 3: who may publish to which topics. tokens.json is created with random tokens at the first start
// and is in .gitignore: tokens never go into git.
public sealed class Tokens
{
    private readonly List<Publisher> _publishers;

    public string File { get; }
    public int Count => _publishers.Count;

    private Tokens(string file, List<Publisher> publishers)
    {
        File = file;
        _publishers = publishers;
    }

    public static Tokens Load(string file)
    {
        file = Path.GetFullPath(file);
        if (!System.IO.File.Exists(file))
        {
            var fresh = new List<Publisher>
            {
                new() { Name = "teacher", Topics = { "grades", "news" }, Token = NewToken() },
                new() { Name = "student", Topics = { "news" }, Token = NewToken() },
                new() { Name = "admin", Topics = { "*" }, Token = NewToken() },
            };
            System.IO.File.WriteAllText(file, JsonSerializer.Serialize(fresh, new JsonSerializerOptions { WriteIndented = true }));
            Log.Info($"created {file} with new random tokens");
        }
        var list = JsonSerializer.Deserialize<List<Publisher>>(System.IO.File.ReadAllText(file)) ?? new();
        return new Tokens(file, list);
    }

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    // "Bearer <token>" -> the publisher, or null
    public Publisher? FromHeader(string? authorization)
    {
        if (authorization == null || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        string token = authorization[7..].Trim();
        byte[] given = System.Text.Encoding.UTF8.GetBytes(token);
        // Constant-time comparison, so the time of the answer does not leak how much of a token was right.
        return _publishers.FirstOrDefault(p =>
            CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(p.Token), given));
    }
}
