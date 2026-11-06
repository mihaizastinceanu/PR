using System.Diagnostics;
using System.Globalization;

namespace Lab1;

/// <summary>Prints a result line, checks correctness and optionally appends it to a CSV file.</summary>
public static class Report
{
    private const string CsvHeader =
        "task,variant,threads,time_ms,peak_working_set_mb,peak_private_mb,negative,positive,zero,total,correct";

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

    public static void Print(string task, string variant, int threads, TimeSpan time, Counts counts, Options o)
    {
        bool ok = Check(counts, o);
        double ws = PeakWorkingSetMb();
        double priv = PeakPrivateMb();

        Console.WriteLine(
            $"[{task}{(variant.Length > 0 ? " " + variant : "")}] threads={threads,-3} " +
            $"time={time.TotalMilliseconds,10:F1} ms  peakWS={ws,8:F1} MB  peakPrivate={priv,8:F1} MB");
        Console.WriteLine($"    {counts}  -> {(ok ? "CORRECT" : "WRONG")}");

        if (o.CsvFile is { } csv)
        {
            bool newFile = !File.Exists(csv);
            using var w = new StreamWriter(csv, append: true);
            if (newFile) w.WriteLine(CsvHeader);
            w.WriteLine(string.Join(",",
                task, variant, threads.ToString(CultureInfo.InvariantCulture),
                time.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture),
                ws.ToString("F1", CultureInfo.InvariantCulture),
                priv.ToString("F1", CultureInfo.InvariantCulture),
                counts.Negative, counts.Positive, counts.Zero, counts.Total,
                ok ? "yes" : "no"));
        }
    }
}
