namespace Lab2;

// One log line: time | endpoint | text. Console writes are serialised so lines never mix.
public static class Log
{
    private static readonly object Gate = new();

    public static void Write(string who, string text)
    {
        lock (Gate)
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} | {who,-21} | {text}");
    }
}
