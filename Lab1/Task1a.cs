using System.Diagnostics;

namespace Lab1;

/// <summary>
/// Task 1a: the file is divided into T byte ranges of (almost) equal size; each of T threads
/// reads and parses only its own range. Lines are assigned by the rule in NumberParser.CountRange,
/// so no line is counted twice or skipped.
///
/// task1a [--file numbers.txt] --threads N
/// </summary>
public static class Task1a
{
    public static void Run(Options o)
    {
        int threadCount = o.GetInt("threads", 1);
        long length = new FileInfo(o.File).Length;

        var sw = Stopwatch.StartNew();

        var results = new Counts[threadCount];
        var threads = new Thread[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            int id = t;
            long start = length * id / threadCount;
            long end = length * (id + 1) / threadCount;
            threads[t] = new Thread(() => results[id] = NumberParser.CountRange(o.File, start, end))
            {
                Name = $"part-{id}",
            };
        }
        foreach (var th in threads) th.Start();
        foreach (var th in threads) th.Join();

        var total = new Counts();
        foreach (var r in results) total.Add(r);

        sw.Stop();
        Report.Print("task1a", "", threadCount, sw.Elapsed, total, o);
    }
}
