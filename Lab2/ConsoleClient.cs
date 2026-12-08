using System.Net.Sockets;
using System.Text;

namespace Lab2;

// The interactive client and provider (same code, different HELLO).
// Thread 1 (main) reads the keyboard, thread 2 receives, thread 3 sends PING.
// Messages from the server are printed at once, even while the user is typing.
public sealed class ConsoleClient
{
    private const string Prompt = "> ";
    private const int ServerSilenceMs = 10_000;

    private readonly Connection _conn;
    private readonly object _console = new();
    private readonly StringBuilder _typed = new();
    private bool _promptShown;   // the prompt is drawn only while ReadInput waits for a line
    private readonly object _pingGate = new();   // keeps a PING from landing between the two halves of 'test split'
    private volatile bool _heartbeat = true;
    private volatile bool _quitting;

    private ConsoleClient(Connection conn) => _conn = conn;

    public static void Run(string role, string host, int port)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        socket.Connect(host, port);
        socket.ReceiveTimeout = ServerSilenceMs;   // server sends PONG every second; silence = server lost
        var app = new ConsoleClient(new Connection(socket));
        Console.WriteLine($"connected to {host}:{port} as {role}, type help");
        app.Start(role);
    }

    private void Start(string role)
    {
        new Thread(ReceiveLoop) { IsBackground = true }.Start();
        new Thread(HeartbeatLoop) { IsBackground = true }.Start();
        _conn.Send("HELLO " + role);

        while (true)
        {
            string? text = ReadInput();
            if (text == null) break;
            text = text.Trim();
            string lower = text.ToLowerInvariant();
            if (lower is "quit" or "exit") break;
            if (lower == "help") Print(Help);
            else if (lower.StartsWith("test")) Test(lower);
            else if (text.Length > 0) _conn.Send(text);
        }

        _quitting = true;
        _conn.Send("QUIT");
        _conn.CloseAfterSending();
    }

    private const string Help = """
        menu                              products and stock
        order coffee 1 tea 2 croissant 3  place an order
        deliver coffee 20                 add stock (provider only)
        quit                              leave
        test split    one message in two pieces, then two messages in one piece
        test long     a 400 byte message
        test junk     invalid bytes
        test silent   stop sending PING (looks like a lost network to the server)
        """;

    private void Test(string what)
    {
        switch (what)
        {
            case "test split":
                lock (_pingGate)
                {
                    _conn.SendRaw(Encoding.ASCII.GetBytes("ME"));
                    Thread.Sleep(300);
                    _conn.SendRaw(Encoding.ASCII.GetBytes("NU\nMENU\n"));
                }
                Print("sent 'ME' + 'NU\\nMENU\\n' -> expect two MENU answers");
                break;
            case "test long":
                _conn.Send("ORDER " + new string('x', 400));
                break;
            case "test junk":
                var junk = new byte[40];
                Random.Shared.NextBytes(junk);
                for (int i = 0; i < junk.Length; i++) if (junk[i] == '\n') junk[i] = 0xFF;
                junk[0] = 0xFF;   // never valid UTF-8
                _conn.SendRaw(junk.Append((byte)'\n').ToArray());
                break;
            case "test silent":
                _heartbeat = false;
                Print("PING stopped. The server should drop us in about 5 s.");
                break;
            default:
                Print("tests: split, long, junk, silent");
                break;
        }
    }

    private void HeartbeatLoop()
    {
        while (!_conn.IsClosed)
        {
            Thread.Sleep(1000);
            if (_heartbeat)
                lock (_pingGate) _conn.Send("PING");
        }
    }

    private void ReceiveLoop()
    {
        string why = "the server closed the connection";
        try
        {
            while (true)
            {
                var status = _conn.ReadLine(out string line);
                if (status == ReadStatus.Closed) break;
                if (status != ReadStatus.Line || line == "PONG") continue;
                Print(line);
            }
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut)
        {
            why = "no answer from the server for 10 s";
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            why = "connection lost";
        }
        if (_quitting) return;
        Print($"*** {why}, bye");
        _conn.Close();
        Environment.Exit(0);
    }

    // Prints a server message above the line the user is typing, then puts the typed text back.
    private void Print(string text)
    {
        lock (_console)
        {
            if (Console.IsInputRedirected || !_promptShown) { Console.WriteLine(text); return; }
            int width = Math.Max(1, Console.BufferWidth - 1);
            Console.Write("\r" + new string(' ', Math.Min(width, Prompt.Length + _typed.Length)) + "\r");
            Console.WriteLine(text);
            Console.Write(Prompt + _typed);
        }
    }

    // Reads one line key by key, so Print can redraw it.
    private string? ReadInput()
    {
        if (Console.IsInputRedirected) return Console.ReadLine();
        lock (_console) { Console.Write(Prompt); _promptShown = true; }
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            lock (_console)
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
                    if (_typed.Length > 0)
                    {
                        _typed.Length--;
                        Console.Write("\b \b");
                    }
                }
                else if (!char.IsControl(key.KeyChar) && _typed.Length < 300)
                {
                    _typed.Append(key.KeyChar);
                    Console.Write(key.KeyChar);
                }
            }
        }
    }
}
