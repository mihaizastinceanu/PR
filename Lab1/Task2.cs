using System.Diagnostics;

namespace Lab1;

/// <summary>
/// Task 2: many files on slow storage (USB drive).
/// A file is the unit of work: a thread reads the whole file in one operation into one byte[]
/// (File.ReadAllBytes), parses it and counts its numbers. Files are divided among threads
/// round-robin (file i goes to thread i mod T), which is as even as possible.
/// For each file the read time and the parse time are printed separately, which shows whether
/// the work is I/O-bound or CPU-bound.
///
/// task2 --dir E:\parts --threads N
/// </summary>
public static class Task2
{
    public static void Run(Options o)
    {
        int threadCount = o.GetInt("threads", 1);
        string dir = o.Get("dir", "parts");
        string[] files = Directory.GetFiles(dir, o.Get("pattern", "part_*.txt"))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0) throw new FileNotFoundException($"No part_*.txt files in '{dir}'.");

        Console.WriteLine($"{files.Length} files in '{dir}', {threadCount} thread(s).");

        var sw = Stopwatch.StartNew();

        var results = new Counts[threadCount];
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var threads = new Thread[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            int id = t;
            threads[t] = new Thread(() =>
            {
                var counts = new Counts();
                for (int f = id; f < files.Length; f += threadCount)
                {
                    var read = Stopwatch.StartNew();
                    byte[] data = File.ReadAllBytes(files[f]); // one read into one byte buffer
                    read.Stop();

                    var parse = Stopwatch.StartNew();
                    counts.Add(NumberParser.CountBuffer(data));
                    parse.Stop();

                    log.Enqueue($"    thread {id}: {Path.GetFileName(files[f])}  " +
                                $"{data.Length / 1048576.0:F1} MB  read {read.Elapsed.TotalMilliseconds:F0} ms " +
                                $"({data.Length / 1048576.0 / read.Elapsed.TotalSeconds:F1} MB/s)  " +
                                $"parse {parse.Elapsed.TotalMilliseconds:F0} ms");
                }
                results[id] = counts;
            }) { Name = $"files-{id}" };
        }
        foreach (var th in threads) th.Start();
        foreach (var th in threads) th.Join();

        var total = new Counts();
        foreach (var r in results) total.Add(r);

        sw.Stop();
        foreach (var line in log) Console.WriteLine(line);
        Report.Print("task2", "", threadCount, sw.Elapsed, total, o);
    }
}
