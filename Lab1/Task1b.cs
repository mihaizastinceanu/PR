using System.Diagnostics;

namespace Lab1;

/// <summary>
/// Task 1b: all numbers are loaded into an int[] first (not measured), then counted with
/// T threads (default: number of logical processors) in three ways:
///   1 - shared counters without synchronisation (race condition, wrong totals);
///   2 - shared counters protected by a lock;
///   3 - a separate counter per thread, summed after all threads finish.
///
/// task1b [--file numbers.txt] [--threads N] [--version 1|2|3|all] [--repeat R]
/// With --version all: version 1 is run 3 times, then versions 2 and 3 once.
/// </summary>
public static class Task1b
{
    /// <summary>Counters shared by all threads (versions 1 and 2).</summary>
    private sealed class SharedCounters
    {
        public long Negative;
        public long Positive;
        public long Zero;
        public Counts ToCounts() => new(Negative, Positive, Zero);
    }

    public static void Run(Options o)
    {
        int threadCount = o.GetInt("threads", Environment.ProcessorCount);
        string version = o.Get("version", "all");

        Report.Info($"Loading {o.File} into memory (not measured)...");
        var load = Stopwatch.StartNew();
        int[] numbers = NumberParser.LoadAll(o.File);
        Report.Info($"Loaded {numbers.Length:N0} numbers in {load.Elapsed.TotalSeconds:F1} s. " +
                    $"Counting with {threadCount} threads (logical processors: {Environment.ProcessorCount}).");

        switch (version)
        {
            case "1": Repeat(o, () => RunOnce(o, numbers, threadCount, 1), o.GetInt("repeat", 3)); break;
            case "2": Repeat(o, () => RunOnce(o, numbers, threadCount, 2), o.GetInt("repeat", 1)); break;
            case "3": Repeat(o, () => RunOnce(o, numbers, threadCount, 3), o.GetInt("repeat", 1)); break;
            case "all":
                var runs = new List<RunResult>();
                Repeat(o, () => runs.Add(RunOnce(o, numbers, threadCount, 1)), 3);
                runs.Add(RunOnce(o, numbers, threadCount, 2));
                runs.Add(RunOnce(o, numbers, threadCount, 3));
                Report.PrintComparison(runs);
                break;
            default: throw new ArgumentException("--version must be 1, 2, 3 or all");
        }
    }

    private static void Repeat(Options o, Action action, int times)
    {
        for (int i = 0; i < times; i++) action();
    }

    private static RunResult RunOnce(Options o, int[] numbers, int threadCount, int version)
    {
        var shared = new SharedCounters();
        var locker = new object();
        var perThread = new Counts[threadCount];

        var sw = Stopwatch.StartNew();

        var threads = new Thread[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            int id = t;
            int from = (int)((long)numbers.Length * id / threadCount);
            int to = (int)((long)numbers.Length * (id + 1) / threadCount);

            threads[t] = version switch
            {
                1 => new Thread(() => Unsynchronised(numbers, from, to, shared)),
                2 => new Thread(() => Locked(numbers, from, to, shared, locker)),
                _ => new Thread(() => perThread[id] = Local(numbers, from, to)),
            };
        }
        foreach (var th in threads) th.Start();
        foreach (var th in threads) th.Join();

        Counts total;
        if (version == 3)
        {
            total = new Counts();
            foreach (var c in perThread) total.Add(c);
        }
        else
        {
            total = shared.ToCounts();
        }

        sw.Stop();
        string name = version switch { 1 => "v1-unsynchronised", 2 => "v2-lock", _ => "v3-per-thread" };
        return Report.Print("task1b", name, threadCount, sw.Elapsed, total, o);
    }

    // Version 1: "counter++" is read-modify-write; concurrent threads overwrite each other's updates.
    private static void Unsynchronised(int[] a, int from, int to, SharedCounters c)
    {
        for (int i = from; i < to; i++)
        {
            int v = a[i];
            if (v < 0) c.Negative++;
            else if (v > 0) c.Positive++;
            else c.Zero++;
        }
    }

    // Version 2: every increment is done while holding the lock.
    private static void Locked(int[] a, int from, int to, SharedCounters c, object locker)
    {
        for (int i = from; i < to; i++)
        {
            int v = a[i];
            lock (locker)
            {
                if (v < 0) c.Negative++;
                else if (v > 0) c.Positive++;
                else c.Zero++;
            }
        }
    }

    // Version 3: private counters (local variables), no sharing until the end.
    private static Counts Local(int[] a, int from, int to)
    {
        long negative = 0, positive = 0, zero = 0;
        for (int i = from; i < to; i++)
        {
            int v = a[i];
            if (v < 0) negative++;
            else if (v > 0) positive++;
            else zero++;
        }
        return new Counts(negative, positive, zero);
    }
}
