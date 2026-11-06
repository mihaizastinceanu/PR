namespace Lab1;

/// <summary>
/// Byte-level parsing of "one integer per line" text (ASCII, '\n' or "\r\n" line endings).
/// Every line is parsed into an int and then classified by sign.
/// </summary>
public static class NumberParser
{
    private const int BufferSize = 256 * 1024;

    /// <summary>Parses every line of an in-memory buffer (used by Task 2).</summary>
    public static Counts CountBuffer(ReadOnlySpan<byte> data)
    {
        var counts = new Counts();
        bool negative = false, hasDigits = false;
        int value = 0;

        foreach (byte b in data)
        {
            if (b == (byte)'\n')
            {
                if (hasDigits) counts.Add(negative ? -value : value);
                negative = false; hasDigits = false; value = 0;
            }
            else if ((uint)(b - '0') <= 9)
            {
                value = value * 10 + (b - '0');
                hasDigits = true;
            }
            else if (b == (byte)'-')
            {
                negative = true;
            }
            // '\r' and anything else is ignored
        }

        if (hasDigits) counts.Add(negative ? -value : value); // last line without '\n'
        return counts;
    }

    /// <summary>
    /// Counts the lines that START inside the byte range [start, end) of the file (used by Task 1a).
    ///
    /// Boundary rule: a line belongs to the part in which its first byte lies.
    ///  - If the byte before <paramref name="start"/> is not '\n', we are in the middle of a line that
    ///    started in the previous part, so we skip up to and including the next '\n'.
    ///  - A line that starts before <paramref name="end"/> is read to its end even if it crosses
    ///    <paramref name="end"/>; the next part will skip that same tail.
    /// Therefore every line is counted exactly once.
    /// </summary>
    public static Counts CountRange(string path, long start, long end)
    {
        var counts = new Counts();
        if (start >= end) return counts;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1, FileOptions.SequentialScan);

        bool skipping = false;
        if (start > 0)
        {
            fs.Position = start - 1;
            skipping = fs.ReadByte() != '\n';
        }
        fs.Position = start;

        var buffer = new byte[BufferSize];
        long pos = start;          // absolute position of the current byte
        bool atLineStart = !skipping;
        bool negative = false, hasDigits = false;
        int value = 0;

        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i < n; i++, pos++)
            {
                byte b = buffer[i];

                if (skipping)
                {
                    if (b == (byte)'\n') { skipping = false; atLineStart = true; }
                    continue;
                }

                if (atLineStart)
                {
                    if (pos >= end) return counts; // this line belongs to the next part
                    atLineStart = false;
                }

                if (b == (byte)'\n')
                {
                    if (hasDigits) counts.Add(negative ? -value : value);
                    negative = false; hasDigits = false; value = 0;
                    atLineStart = true;
                }
                else if ((uint)(b - '0') <= 9)
                {
                    value = value * 10 + (b - '0');
                    hasDigits = true;
                }
                else if (b == (byte)'-')
                {
                    negative = true;
                }
            }
        }

        // End of file reached inside a line without trailing '\n'.
        if (!skipping && hasDigits) counts.Add(negative ? -value : value);
        return counts;
    }

    /// <summary>Loads every number of the file into an int array (Task 1b, not measured).</summary>
    public static int[] LoadAll(string path)
    {
        long length = new FileInfo(path).Length;
        var result = new int[Math.Max(16, (int)Math.Min(int.MaxValue / 2, length / 7))];
        int count = 0;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1, FileOptions.SequentialScan);
        var buffer = new byte[BufferSize];
        bool negative = false, hasDigits = false;
        int value = 0;

        void Push(int v)
        {
            if (count == result.Length) Array.Resize(ref result, result.Length * 2);
            result[count++] = v;
        }

        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                byte b = buffer[i];
                if (b == (byte)'\n')
                {
                    if (hasDigits) Push(negative ? -value : value);
                    negative = false; hasDigits = false; value = 0;
                }
                else if ((uint)(b - '0') <= 9)
                {
                    value = value * 10 + (b - '0');
                    hasDigits = true;
                }
                else if (b == (byte)'-')
                {
                    negative = true;
                }
            }
        }
        if (hasDigits) Push(negative ? -value : value);

        Array.Resize(ref result, count);
        return result;
    }
}
