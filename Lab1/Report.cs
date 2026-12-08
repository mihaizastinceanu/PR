using System.Diagnostics;
using System.Globalization;

namespace Lab1;

/// <summary>One measured run, as printed by <see cref="Report.Print"/>.</summary>
public sealed record RunResult(string Task, string Variant, int Threads, TimeSpan Time, Counts Counts, Counts? Expected,
    bool Correct, double PeakWorkingSetMb, double PeakPrivateMb);

/// <summary>Prints a result box, checks correctness and optionally appends the result to a CSV file.</summary>
public static class Report
{
    private const string CsvHeader =
        "task,variant,threads,time_ms,peak_working_set_mb,peak_private_mb,negative,positive,zero,total,correct";

    private const int Width = 64; // inner width of the result box

    private static readonly Dictionary<string, string> Titles = new()
    {
        ["task1a"] = "Task 1a - file split into byte ranges, one per thread",
        ["task1b"] = "Task 1b - counting an in-memory array",
        ["task1c"] = "Task 1c - one reader (producer) + N workers (consumers)",
        ["task2"] = "Task 2 - many files on a USB drive",
    };

    private static readonly Dictionary<string, string> VariantNames = new()
    {
        ["v1-unsynchronised"] = "v1: shared counters, NO synchronisation",
        ["v2-lock"] = "v2: shared counters inside a lock",
        ["v3-per-thread"] = "v3: private counter per thread, added after Join",
    };

    public static double PeakWorkingSetMb()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return p.PeakWorkingSet64 / (1024.0 * 1024.0);
    }

    public static double PeakPrivateMb()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return p.PeakPagedMemorySize64 / (1024.0 * 1024.0);
    }

    /// <summary>
    /// Correct = total is the expected number of lines AND (when numbers.expected.txt exists)
    /// the three counts equal the reference counts written by the generator.
    /// </summary>
    public static bool Check(Counts counts, Options o)
    {
        bool ok = counts.Total == o.ExpectedTotal;
        var reference = Counts.LoadExpected(o.ExpectedFile);
        if (reference is { } r) ok &= counts.SameAs(r);
        return ok;
    }

    /// <summary>A grey "info" line, for progress messages printed before the result box.</summary>
    public static void Info(string text) => WriteColored("  > " + text, ConsoleColor.DarkGray, newLine: true);

    public static RunResult Print(string task, string variant, int threads, TimeSpan time, Counts counts, Options o,
        IEnumerable<(string Label, string Value)>? extra = null)
    {
        bool ok = Check(counts, o);
        double ws = PeakWorkingSetMb();
        double priv = PeakPrivateMb();
        var expected = Counts.LoadExpected(o.ExpectedFile);
        var result = new RunResult(task, variant, threads, time, counts, expected, ok, ws, priv);

        PrintBox(result, o, extra);
        AppendCsv(result, o);
        return result;
    }

    private static void PrintBox(RunResult r, Options o, IEnumerable<(string Label, string Value)>? extra)
    {
        string title = Titles.GetValueOrDefault(r.Task, r.Task);
        string threadsLabel = r.Task == "task1c" ? "Workers" : "Threads";

        Console.WriteLine();
        Top(title);
        if (r.Variant.Length > 0 && r.Task != "task1c") Row("Variant", VariantNames.GetValueOrDefault(r.Variant, r.Variant));
        Row(threadsLabel, $"{r.Threads}   (logical processors on this PC: {Environment.ProcessorCount})");
        Row("Time", $"{r.Time.TotalMilliseconds:N1} ms", ConsoleColor.Cyan);
        Row("Peak memory", $"{r.PeakWorkingSetMb:N1} MB   (private {r.PeakPrivateMb:N1} MB)");
        if (extra != null)
            foreach (var (label, value) in extra) Row(label, value);

        Separator();
        Row("", $"{"counted",14}  {"expected",14}");
        CountRow("Negative", r.Counts.Negative, r.Expected?.Negative);
        CountRow("Positive", r.Counts.Positive, r.Expected?.Positive);
        CountRow("Zero", r.Counts.Zero, r.Expected?.Zero);
        CountRow("Total", r.Counts.Total, o.ExpectedTotal);

        Separator();
        if (r.Correct)
        {
            Row("Result", "CORRECT", ConsoleColor.Green);
        }
        else
        {
            double lost = 1.0 - (double)r.Counts.Total / o.ExpectedTotal;
            Row("Result", "WRONG", ConsoleColor.Red);
            if (lost > 0)
                Row("", $"{lost:P1} of the numbers were lost (race condition)", ConsoleColor.Red);
        }
        Bottom();
    }

    private static void CountRow(string label, long counted, long? expected)
    {
        bool match = expected is null || counted == expected;
        string exp = expected is { } e ? e.ToString("N0") : "-";
        Row(label, $"{counted,14:N0}  {exp,14}  {(match ? "ok" : "MISMATCH")}", match ? null : ConsoleColor.Red);
    }

    /// <summary>Task 1b with --version all: one table comparing all runs.</summary>
    public static void PrintComparison(IReadOnlyList<RunResult> runs)
    {
        if (runs.Count == 0) return;
        double fastest = runs.Min(r => r.Time.TotalMilliseconds);
        double slowest = runs.Max(r => r.Time.TotalMilliseconds);
        const int barWidth = 12;

        Console.WriteLine();
        Top("Task 1b - summary (shorter bar = faster)");
        foreach (var r in runs)
        {
            string name = r.Variant switch
            {
                "v1-unsynchronised" => "v1 no sync",
                "v2-lock" => "v2 lock",
                "v3-per-thread" => "v3 per-thread",
                _ => r.Variant,
            };
            double ms = r.Time.TotalMilliseconds;
            int bar = Math.Max(1, (int)Math.Round(barWidth * ms / slowest));
            string factor = ms <= fastest ? "fastest" : $"x{ms / fastest:F0} slower";
            string text = $"{name,-13} {ms,10:N1} ms  {new string('#', bar),-barWidth} {factor,-12} {(r.Correct ? "CORRECT" : "WRONG")}";
            FullRow(text, r.Correct ? ConsoleColor.Green : ConsoleColor.Red);
        }
        Bottom();
    }

    // ---- box drawing ------------------------------------------------------------------------

    private static void Top(string title)
    {
        string head = $"─ {title} ";
        if (head.Length > Width) head = head[..Width];
        Console.WriteLine("┌" + head + new string('─', Width - head.Length) + "┐");
    }

    private static void Separator() => Console.WriteLine("├" + new string('─', Width) + "┤");

    private static void Bottom() => Console.WriteLine("└" + new string('─', Width) + "┘");

    private static void Row(string label, string value, ConsoleColor? color = null)
    {
        string labelPart = $" {label,-12} ";
        int room = Width - labelPart.Length - 1;
        if (value.Length > room) value = value[..room];

        Console.Write("│" + labelPart);
        WriteColored(value.PadRight(room), color, newLine: false);
        Console.WriteLine(" │");
    }

    private static void FullRow(string text, ConsoleColor? color = null)
    {
        int room = Width - 2;
        if (text.Length > room) text = text[..room];
        Console.Write("│ ");
        WriteColored(text.PadRight(room), color, newLine: false);
        Console.WriteLine(" │");
    }

    private static void WriteColored(string text, ConsoleColor? color, bool newLine)
    {
        if (color is { } c) Console.ForegroundColor = c;
        if (newLine) Console.WriteLine(text); else Console.Write(text);
        if (color is not null) Console.ResetColor();
    }

    // ---- CSV --------------------------------------------------------------------------------

    private static void AppendCsv(RunResult r, Options o)
    {
        if (o.CsvFile is not { } csv) return;
        bool newFile = !File.Exists(csv);
        using var w = new StreamWriter(csv, append: true);
        if (newFile) w.WriteLine(CsvHeader);
        w.WriteLine(string.Join(",",
            r.Task, r.Variant, r.Threads.ToString(CultureInfo.InvariantCulture),
            r.Time.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture),
            r.PeakWorkingSetMb.ToString("F1", CultureInfo.InvariantCulture),
            r.PeakPrivateMb.ToString("F1", CultureInfo.InvariantCulture),
            r.Counts.Negative, r.Counts.Positive, r.Counts.Zero, r.Counts.Total,
            r.Correct ? "yes" : "no"));
    }
}
