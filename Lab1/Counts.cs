namespace Lab1;

/// <summary>Numbers of negative, positive and zero values.</summary>
public struct Counts
{
    public long Negative;
    public long Positive;
    public long Zero;

    public Counts(long negative, long positive, long zero)
    {
        Negative = negative;
        Positive = positive;
        Zero = zero;
    }

    public readonly long Total => Negative + Positive + Zero;

    public void Add(int value)
    {
        if (value < 0) Negative++;
        else if (value > 0) Positive++;
        else Zero++;
    }

    public void Add(in Counts other)
    {
        Negative += other.Negative;
        Positive += other.Positive;
        Zero += other.Zero;
    }

    public readonly bool SameAs(in Counts other) =>
        Negative == other.Negative && Positive == other.Positive && Zero == other.Zero;

    public override readonly string ToString() =>
        $"negative={Negative:N0}  positive={Positive:N0}  zero={Zero:N0}  total={Total:N0}";

    /// <summary>Reference counts written by the generator next to numbers.txt ("neg pos zero").</summary>
    public static Counts? LoadExpected(string path)
    {
        if (!File.Exists(path)) return null;
        var parts = File.ReadAllText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return new Counts(long.Parse(parts[0]), long.Parse(parts[1]), long.Parse(parts[2]));
    }

    public readonly void Save(string path) =>
        File.WriteAllText(path, $"{Negative} {Positive} {Zero}\n");
}
