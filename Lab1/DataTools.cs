using System.Buffers.Text;
using System.Diagnostics;

namespace Lab1;

/// <summary>Data preparation: generating numbers.txt and splitting it for Task 2.</summary>
public static class DataTools
{
    /// <summary>
    /// generate [--file numbers.txt] [--count 50000000] [--min -1000000] [--max 1000000] [--seed 42]
    /// Writes one number per line ('\n') and the reference counts to numbers.expected.txt.
    /// </summary>
    public static void Generate(Options o)
    {
        long count = o.GetLong("count", 50_000_000);
        int min = o.GetInt("min", -1_000_000);
        int max = o.GetInt("max", 1_000_000);
        var random = new Random(o.GetInt("seed", 42));

        var sw = Stopwatch.StartNew();
        var expected = new Counts();
        using (var fs = new FileStream(o.File, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            var buffer = new byte[1 << 20];
            int used = 0;
            for (long i = 0; i < count; i++)
            {
                int value = random.Next(min, max + 1); // max inclusive
                expected.Add(value);

                if (buffer.Length - used < 16)
                {
                    fs.Write(buffer, 0, used);
                    used = 0;
                }
                Utf8Formatter.TryFormat(value, buffer.AsSpan(used), out int written);
                used += written;
                buffer[used++] = (byte)'\n';
            }
            fs.Write(buffer, 0, used);
        }

        expected.Save(o.ExpectedFile);
        Console.WriteLine($"Generated {o.File}: {count:N0} numbers in [{min}, {max}] in {sw.Elapsed.TotalSeconds:F1} s");
        Console.WriteLine($"Reference counts ({o.ExpectedFile}): {expected}");
    }

    /// <summary>
    /// split [--file numbers.txt] [--out parts] [--parts 8]
    /// Splits the file, in order, into N files with the same number of lines each (part_1.txt ... part_N.txt).
    /// </summary>
    public static void Split(Options o)
    {
        int parts = o.GetInt("parts", 8);
        string outDir = o.Get("out", "parts");
        Directory.CreateDirectory(outDir);

        long totalLines = CountLines(o.File);
        if (totalLines % parts != 0)
            throw new InvalidOperationException($"{totalLines} lines cannot be split evenly into {parts} files.");
        long perPart = totalLines / parts;

        var buffer = new byte[1 << 20];
        using var input = new FileStream(o.File, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);

        int part = 1;
        long linesInPart = 0;
        var output = OpenPart(outDir, part);
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            int from = 0;
            for (int i = 0; i < n; i++)
            {
                if (buffer[i] != (byte)'\n') continue;
                if (++linesInPart == perPart && part < parts)
                {
                    output.Write(buffer, from, i + 1 - from);
                    output.Dispose();
                    Console.WriteLine($"  part_{part}.txt: {perPart:N0} lines");
                    from = i + 1;
                    part++;
                    linesInPart = 0;
                    output = OpenPart(outDir, part);
                }
            }
            output.Write(buffer, from, n - from);
        }
        output.Dispose();
        Console.WriteLine($"  part_{part}.txt: {linesInPart:N0} lines");
        Console.WriteLine($"Split {o.File} ({totalLines:N0} lines) into {parts} files in '{outDir}'.");
    }

    private static FileStream OpenPart(string dir, int part) =>
        new(Path.Combine(dir, $"part_{part}.txt"), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);

    private static long CountLines(string path)
    {
        long lines = 0;
        var buffer = new byte[1 << 20];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
            lines += buffer.AsSpan(0, n).Count((byte)'\n');
        return lines;
    }
}
