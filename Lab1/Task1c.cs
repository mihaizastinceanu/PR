using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Lab1;

/// <summary>
/// Task 1c: producer–consumer.
/// One reader thread reads the file line by line and puts batches of lines (default 10 000)
/// into a bounded BlockingCollection (default capacity 100 batches). When the queue is full the
/// reader blocks; when it is empty the workers block. At end of file the reader calls
/// CompleteAdding() ("closes" the queue) and the workers stop once the queue is empty.
///
/// task1c [--file numbers.txt] --workers N [--batch 10000] [--capacity 100]   (capacity 0 = unbounded)
/// </summary>
public static class Task1c
{
    public static void Run(Options o)
    {
        int workerCount = o.GetInt("workers", o.GetInt("threads", 1));
        int batchSize = o.GetInt("batch", 10_000);
        int capacity = o.GetInt("capacity", 100);

        var sw = Stopwatch.StartNew();

        using var queue = capacity > 0
            ? new BlockingCollection<string[]>(new ConcurrentQueue<string[]>(), capacity)
            : new BlockingCollection<string[]>(new ConcurrentQueue<string[]>());

        // The reader's own time shows whether the reader (one thread) is the bottleneck.
        TimeSpan readerTime = TimeSpan.Zero;
        var reader = new Thread(() =>
        {
            Produce(o.File, queue, batchSize);
            readerTime = sw.Elapsed;
        }) { Name = "reader" };

        var results = new Counts[workerCount];
        var workers = new Thread[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            int id = w;
            workers[w] = new Thread(() => results[id] = Consume(queue)) { Name = $"worker-{id}" };
        }

        reader.Start();
        foreach (var th in workers) th.Start();
        reader.Join();
        foreach (var th in workers) th.Join();

        var total = new Counts();
        foreach (var r in results) total.Add(r);

        sw.Stop();
        string variant = $"batch={batchSize};capacity={(capacity > 0 ? capacity.ToString() : "unbounded")}";
        double readerShare = readerTime.TotalMilliseconds / sw.Elapsed.TotalMilliseconds;
        Report.Print("task1c", variant, workerCount, sw.Elapsed, total, o, new[]
        {
            ("Queue", $"{batchSize:N0} lines per batch, capacity {(capacity > 0 ? $"{capacity} batches" : "unbounded")}"),
            ("Reader busy", $"{readerTime.TotalMilliseconds:N1} ms = {readerShare:P0} of the total time"),
            ("", readerShare > 0.9 ? "-> the single reader is the bottleneck" : "-> the workers are the bottleneck"),
        });
    }

    private static void Produce(string path, BlockingCollection<string[]> queue, int batchSize)
    {
        try
        {
            using var reader = new StreamReader(path, System.Text.Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
            var batch = new string[batchSize];
            int count = 0;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                batch[count++] = line;
                if (count == batchSize)
                {
                    queue.Add(batch); // blocks while the queue is full
                    batch = new string[batchSize];
                    count = 0;
                }
            }
            if (count > 0)
            {
                Array.Resize(ref batch, count);
                queue.Add(batch);
            }
        }
        finally
        {
            queue.CompleteAdding(); // close the queue
        }
    }

    private static Counts Consume(BlockingCollection<string[]> queue)
    {
        var counts = new Counts();
        // Blocks while the queue is empty; ends when it is empty AND closed.
        foreach (var batch in queue.GetConsumingEnumerable())
        {
            foreach (var line in batch)
            {
                if (line.Length == 0) continue;
                counts.Add(int.Parse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
            }
        }
        return counts;
    }
}
