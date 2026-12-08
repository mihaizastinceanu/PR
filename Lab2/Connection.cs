using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;

namespace Lab2;

public enum ReadStatus { Line, TooLong, Invalid, Closed }

// One TCP connection.
//  * Reading: bytes are cut into lines on '\n' (delimiter framing), max 256 bytes a line.
//  * Writing: everybody drops messages in the outbox; ONE writer thread sends them in order,
//    so two threads never write on the socket at the same time.
public sealed class Connection
{
    public const int MaxLineBytes = 256;

    private readonly Socket _socket;
    private readonly BlockingCollection<byte[]> _outbox = new(boundedCapacity: 500);
    private readonly byte[] _buffer = new byte[1024];
    private readonly List<byte> _line = new();
    private int _count;     // bytes in _buffer
    private int _pos;       // next unread byte in _buffer
    private int _closed;    // 0 = open, 1 = closed (changed with Interlocked)

    public string Remote { get; }
    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    public Connection(Socket socket)
    {
        _socket = socket;
        _socket.NoDelay = true;
        _socket.SendTimeout = 5000;
        Remote = socket.RemoteEndPoint?.ToString() ?? "?";
        new Thread(WriterLoop) { IsBackground = true, Name = "writer " + Remote }.Start();
    }

    // TCP keep-alive: finds a peer that vanished even if it never sends anything (e.g. telnet).
    public void EnableKeepAlive()
    {
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        _socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
        _socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 2);
        _socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
    }

    // After this, Receive throws TimedOut when nothing arrives for `ms` milliseconds.
    public void SetReceiveTimeout(int ms) => _socket.ReceiveTimeout = ms;

    // Reads one whole line, no matter how TCP split or joined the bytes.
    public ReadStatus ReadLine(out string line)
    {
        line = "";
        bool tooLong = false;
        while (true)
        {
            if (_pos == _count)
            {
                _count = _socket.Receive(_buffer);    // blocks; 0 = the other side closed
                _pos = 0;
                if (_count == 0) return ReadStatus.Closed;
            }

            byte b = _buffer[_pos++];
            if (b == (byte)'\n')
            {
                if (tooLong) { _line.Clear(); return ReadStatus.TooLong; }
                if (_line.Count > 0 && _line[^1] == (byte)'\r') _line.RemoveAt(_line.Count - 1);
                byte[] bytes = _line.ToArray();
                _line.Clear();
                return Decode(bytes, out line) ? ReadStatus.Line : ReadStatus.Invalid;
            }

            if (_line.Count >= MaxLineBytes) tooLong = true;   // keep reading until '\n', drop the rest
            else _line.Add(b);
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private static bool Decode(byte[] bytes, out string text)
    {
        try { text = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { text = ""; return false; }
        foreach (char c in text)
            if (char.IsControl(c) && c != '\t') return false;
        return true;
    }

    public void Send(string message) => SendRaw(Encoding.UTF8.GetBytes(message + "\n"));

    public void SendRaw(byte[] bytes)
    {
        if (IsClosed) return;
        try
        {
            // A client that does not read for a long time fills its outbox: drop it instead of blocking the shop.
            if (!_outbox.TryAdd(bytes, 1000)) Close();
        }
        catch (InvalidOperationException) { }   // outbox already completed
    }

    private void WriterLoop()
    {
        try
        {
            foreach (byte[] bytes in _outbox.GetConsumingEnumerable())
            {
                int sent = 0;
                while (sent < bytes.Length)
                    sent += _socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            Close();
        }
    }

    // Lets the writer finish what is queued, then closes (used when quitting politely).
    public void CloseAfterSending(int waitMs = 500)
    {
        try { _outbox.CompleteAdding(); } catch (ObjectDisposedException) { }
        var until = DateTime.UtcNow.AddMilliseconds(waitMs);
        while (_outbox.Count > 0 && DateTime.UtcNow < until) Thread.Sleep(10);
        Close();
    }

    // Safe to call many times, from any thread: only the first call does the work.
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        try { _outbox.CompleteAdding(); } catch (ObjectDisposedException) { }
        try { _socket.Shutdown(SocketShutdown.Both); } catch { }
        _socket.Close();
    }
}
