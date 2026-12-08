using System.Text;

namespace Lab3;

// Messages from the network are printed at once, above the line the user is typing.
public sealed class ConsoleUi
{
    private const string Prompt = "> ";
    private readonly object _lock = new();
    private readonly StringBuilder _typed = new();
    private bool _promptShown;   // the prompt is drawn only while ReadLine waits for a line

    public void Print(string text)
    {
        lock (_lock)
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected) { Console.WriteLine(text); return; }
            if (!_promptShown) { Console.WriteLine(text); return; }
            int width = Math.Max(1, Console.BufferWidth - 1);
            Console.Write("\r" + new string(' ', Math.Min(width, Prompt.Length + _typed.Length)) + "\r");
            Console.WriteLine(text);
            Console.Write(Prompt + _typed);
        }
    }

    public string? ReadLine()
    {
        if (Console.IsInputRedirected) return Console.ReadLine();
        lock (_lock) { Console.Write(Prompt); _promptShown = true; }
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            lock (_lock)
            {
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();
                    _promptShown = false;
                    string line = _typed.ToString();
                    _typed.Clear();
                    return line;
                }
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (_typed.Length > 0) { _typed.Length--; Console.Write("\b \b"); }
                }
                else if (!char.IsControl(key.KeyChar) && _typed.Length < 600)
                {
                    _typed.Append(key.KeyChar);
                    Console.Write(key.KeyChar);
                }
            }
        }
    }
}
