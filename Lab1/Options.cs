namespace Lab1;

/// <summary>Command-line options: "Lab1 &lt;command&gt; --key value --key value ...".</summary>
public sealed class Options
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public string Command { get; }

    public Options(string[] args)
    {
        Command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        for (int i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--"))
                throw new ArgumentException($"Unexpected argument '{args[i]}'. Options look like --name value.");
            string key = args[i][2..];
            string value = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
            _values[key] = value;
        }
    }

    public string Get(string key, string defaultValue) =>
        _values.TryGetValue(key, out var v) ? v : defaultValue;

    public int GetInt(string key, int defaultValue) =>
        _values.TryGetValue(key, out var v) ? int.Parse(v) : defaultValue;

    public long GetLong(string key, long defaultValue) =>
        _values.TryGetValue(key, out var v) ? long.Parse(v) : defaultValue;

    /// <summary>Input file, default numbers.txt.</summary>
    public string File => Get("file", "numbers.txt");

    /// <summary>Reference counts produced by "generate"; used for the correctness check.</summary>
    public string ExpectedFile => Get("expected", Path.ChangeExtension(File, ".expected.txt"));

    public long ExpectedTotal => GetLong("total", 50_000_000);

    /// <summary>If set, every result is also appended to this CSV file.</summary>
    public string? CsvFile => _values.TryGetValue("csv", out var v) ? v : null;
}
