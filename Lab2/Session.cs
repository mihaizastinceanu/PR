using System.Net.Sockets;

namespace Lab2;

// One client or provider on the server side. Its thread reads and executes the commands.
public sealed class Session
{
    // Silence allowed after the client showed it sends PING (lost network detection).
    private const int HeartbeatTimeoutMs = 5000;

    private readonly Connection _conn;
    private readonly Shop _shop;
    private string _role = "client";
    private bool _helloDone;
    private bool _heartbeat;

    public string Remote => _conn.Remote;

    public Session(Socket socket, Shop shop)
    {
        _conn = new Connection(socket);
        _conn.EnableKeepAlive();
        _shop = shop;
    }

    public void Send(string message) => _conn.Send(message);

    public void Run()
    {
        Log.Write(Remote, "connected");
        string reason = "closed the connection";
        try
        {
            Send("WELCOME to the coffee shop. HELLO client|provider, MENU, ORDER <product> <qty> ..., HELP");
            while (true)
            {
                var status = _conn.ReadLine(out string line);
                if (status == ReadStatus.Closed) break;
                if (status == ReadStatus.TooLong)
                {
                    Send($"ERROR message too long (max {Connection.MaxLineBytes} bytes)");
                    Log.Write(Remote, "invalid input: message too long");
                    continue;
                }
                if (status == ReadStatus.Invalid)
                {
                    Send("ERROR invalid bytes, send UTF-8 text lines");
                    Log.Write(Remote, "invalid input: not text");
                    continue;
                }
                if (!Handle(line.Trim())) { reason = "said QUIT"; break; }
            }
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut)
        {
            reason = "no heartbeat for 5 s, network lost";
        }
        catch (SocketException e)
        {
            reason = "connection broken: " + e.SocketErrorCode;
        }
        catch (ObjectDisposedException)
        {
            reason = "connection closed";
        }
        finally
        {
            _shop.ClientGone(this);
            _conn.Close();
            Log.Write(Remote, $"{_role} left: {reason}");
        }
    }

    // Returns false when the client wants to quit.
    private bool Handle(string line)
    {
        if (line.Length == 0) return true;
        string[] w = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmd = w[0].ToUpperInvariant();

        if (cmd != "PING") Log.Write(Remote, $"{_role}: {Shop.Cut(line)}");

        switch (cmd)
        {
            case "PING":
                if (!_heartbeat)
                {
                    _heartbeat = true;
                    _conn.SetReceiveTimeout(HeartbeatTimeoutMs);
                }
                Send("PONG");
                break;
            case "HELLO":
                Hello(w);
                break;
            case "MENU":
                Send(_shop.Menu());
                break;
            case "ORDER":
            case "DELIVER":
            {
                if (!_shop.TryParse(w, 1, out var items, out string error))
                {
                    Send("ERROR " + error);
                    Log.Write(Remote, "invalid input: " + error);
                }
                else if (cmd == "ORDER") _shop.PlaceOrder(this, items);
                else _shop.Deliver(this, items);
                break;
            }
            case "HELP":
                Send("HELP HELLO client|provider; MENU; ORDER coffee 1 tea 2; DELIVER coffee 20 (provider); PING; QUIT");
                break;
            case "QUIT":
                Send("BYE");
                return false;
            default:
                Send($"ERROR unknown command '{Shop.Cut(w[0])}', try HELP");
                break;
        }
        return true;
    }

    private void Hello(string[] w)
    {
        string role = w.Length == 2 ? w[1].ToLowerInvariant() : "";
        if (role != "client" && role != "provider")
        {
            Send("ERROR usage: HELLO client | HELLO provider");
            return;
        }
        if (_helloDone)
        {
            Send($"ERROR role already set to {_role}");
            return;
        }
        if (role == "provider" && !_shop.TrySetProvider(this))
        {
            Send("ERROR a provider is already connected");
            return;
        }
        _helloDone = true;
        _role = role;
        if (role == "client") Send("OK role=client");   // the provider's OK is sent by the shop, before its alerts
    }
}
