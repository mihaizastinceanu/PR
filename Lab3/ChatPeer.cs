using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Lab3;

public sealed class Peer
{
    public required string Id;
    public required string Name;
    public required IPEndPoint Endpoint;   // its private socket: where private messages go
    public DateTime LastSeen;
}

// One member of the chat.
//  * socket "general": 0.0.0.0:<port>, SO_REUSEADDR + broadcast -> receives the general channel
//    (several peers on one computer can bind the same port, all of them get every broadcast)
//  * socket "private": 0.0.0.0:<random port> -> sends every datagram and receives the unicast ones
//    (a private message must reach ONE peer, so it needs an endpoint that only that peer owns)
// Threads: main (keyboard), 2 receivers (one per socket), housekeeping (ping + timeouts).
public sealed class ChatPeer
{
    private const int BufferSize = 4096;
    private const int PingEveryMs = 5000;
    private const int GoneAfterMs = 15000;
    private const int JoinWaitMs = 1000;

    private readonly string _name;
    private readonly int _port;
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly Crypto _crypto;
    private readonly ConsoleUi _ui = new();

    private readonly object _lock = new();                      // guards _peers, _seen, _joining
    private readonly Dictionary<string, Peer> _peers = new();   // key = peer id
    private readonly HashSet<string> _seen = new();             // message ids already shown
    private readonly Queue<string> _seenOrder = new();
    private bool _joining = true;
    private volatile bool _running = true;

    private Socket _general = null!;
    private Socket _private = null!;
    private List<IPAddress> _broadcasts = new();
    private StreamWriter _log = null!;
    private readonly object _logLock = new();

    public ChatPeer(string name, int port, string passphrase)
    {
        _name = name;
        _port = port;
        _crypto = new Crypto(passphrase);
    }

    public int Run()
    {
        // FileShare.ReadWrite: a second copy with the same name (rejected later with "taken") can still open it.
        var file = new FileStream($"chat-{_name}-{_port}.log", FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _log = new StreamWriter(file, Encoding.UTF8) { AutoFlush = true };
        OpenSockets();
        Log("START", "-", $"name={_name} id={_id} port={_port} private={_private.LocalEndPoint} broadcast={string.Join(",", _broadcasts)}");

        new Thread(() => ReceiveLoop(_general)) { IsBackground = true, Name = "recv general" }.Start();
        new Thread(() => ReceiveLoop(_private)) { IsBackground = true, Name = "recv private" }.Start();

        // Task 2: announce ourselves, wait one second for the answers.
        Broadcast(Packet.Create("join", _id, _name));
        Thread.Sleep(JoinWaitMs / 2);
        Broadcast(Packet.Create("join", _id, _name));   // a second time, in case the first was lost
        Thread.Sleep(JoinWaitMs / 2);
        if (!_running) return Fail();
        lock (_lock) _joining = false;

        _ui.Print($"joined the chat on port {_port} as {_name}. {UsersLine()}");
        _ui.Print("type a message, /msg <name> <text>, /users, /quit, /help");
        new Thread(Housekeeping) { IsBackground = true, Name = "housekeeping" }.Start();

        while (_running)
        {
            string? line = _ui.ReadLine();
            if (line == null || !_running) break;
            if (!Command(line.Trim())) break;
        }

        if (!_running) return Fail();
        Broadcast(Packet.Create("bye", _id, _name));
        Log("STOP", "-", "quit");
        _running = false;
        _general.Close();
        _private.Close();
        return 0;
    }

    private int Fail()
    {
        _running = false;
        _general.Close();
        _private.Close();
        return 2;
    }

    // ---------- sockets ----------

    private void OpenSockets()
    {
        _general = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _general.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _general.EnableBroadcast = true;
        _general.Bind(new IPEndPoint(IPAddress.Any, _port));

        _private = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _private.EnableBroadcast = true;
        _private.Bind(new IPEndPoint(IPAddress.Any, 0));

        // Windows: an ICMP "port unreachable" (peer closed) would otherwise make the next ReceiveFrom throw.
        const int SioUdpConnReset = -1744830452;
        foreach (var s in new[] { _general, _private })
            s.IOControl(SioUdpConnReset, new byte[4], null);

        _broadcasts = BroadcastAddresses();
    }

    // The directed broadcast address of every IPv4 interface that is up (address | ~mask).
    private static List<IPAddress> BroadcastAddresses()
    {
        var list = new List<IPAddress>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                byte[] ip = ua.Address.GetAddressBytes(), mask = ua.IPv4Mask.GetAddressBytes();
                byte[] b = new byte[4];
                for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                var addr = new IPAddress(b);
                if (!list.Contains(addr)) list.Add(addr);
            }
        }
        if (list.Count == 0) list.Add(IPAddress.Broadcast);   // 255.255.255.255
        return list;
    }

    private void Broadcast(Packet p) => Broadcast(p.ToBytes(), p.Type);

    private void Broadcast(byte[] bytes, string what)
    {
        foreach (var addr in _broadcasts)
            SendTo(bytes, new IPEndPoint(addr, _port), what);
    }

    private void SendTo(Packet p, IPEndPoint to) => SendTo(p.ToBytes(), to, p.Type);

    private void SendTo(byte[] bytes, IPEndPoint to, string what)
    {
        try
        {
            _private.SendTo(bytes, to);
            Log("SENT", to.ToString(), $"{what} {Encoding.UTF8.GetString(bytes)}");
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            Log("ERROR", to.ToString(), $"send {what} failed: {e.Message}");
        }
    }

    private void ReceiveLoop(Socket socket)
    {
        byte[] buffer = new byte[BufferSize];
        string which = socket == _general ? "general" : "private";
        while (_running)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try
            {
                n = socket.ReceiveFrom(buffer, ref from);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.MessageSize)
            {
                Log("DROP", from.ToString() ?? "?", $"{which}: datagram bigger than {BufferSize} bytes");
                continue;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                if (_running) Log("ERROR", "-", $"{which} receive: {e.Message}");
                if (!_running) return;
                continue;
            }

            try
            {
                Handle(buffer, n, (IPEndPoint)from, which);
            }
            catch (Exception e)   // a bad datagram must never stop the chat
            {
                Log("DROP", from.ToString() ?? "?", $"{which}: {e.GetType().Name} {e.Message}");
            }
        }
    }

    // ---------- protocol ----------

    private void Handle(byte[] data, int n, IPEndPoint from, string which)
    {
        var p = Packet.Parse(data, n, out string error);
        if (p == null)
        {
            Log("DROP", from.ToString() ?? "?", $"{which}: {error}: {Preview(data, n)}");
            return;
        }
        if (p.Id == _id && p.Type != "msg") return;   // our own join/ping/bye coming back; our own msg is shown once

        Log("RECV", from.ToString(), $"{which} {p}");
        switch (p.Type)
        {
            case "join": OnJoin(p, from); break;
            case "here": AddOrRefresh(p, from, announce: !IsJoining()); break;
            case "ping": AddOrRefresh(p, from, announce: true); break;
            case "taken":
                if (p["to"] == _id)
                {
                    Leave($"*** the name {_name} is already used in this chat, choose another one");
                }
                break;
            case "bye":
                Remove(p.Id, "left the chat");
                break;
            case "msg":
                OnGeneral(p);
                break;
            case "pm":
                OnPrivate(p, from);
                break;
        }
    }

    private void OnJoin(Packet p, IPEndPoint from)
    {
        bool conflict;
        lock (_lock)
        {
            // Same name as ours, or as another peer that is online -> the newcomer must choose another name.
            bool sameAsMine = p.Name.Equals(_name, StringComparison.OrdinalIgnoreCase);
            bool sameAsOther = _peers.Values.Any(x => x.Id != p.Id && x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            conflict = sameAsMine || sameAsOther;

            // Two peers join with the same name at the same moment: the smaller id keeps the name.
            if (sameAsMine && _joining && string.CompareOrdinal(_id, p.Id) > 0)
            {
                Leave($"*** {p.Name} is joining with the same name at the same moment, and wins. Choose another name.");
            }
        }
        if (conflict)
        {
            var t = Packet.Create("taken", _id, _name);
            t["to"] = p.Id;
            SendTo(t, from);
            return;
        }
        AddOrRefresh(p, from, announce: !IsJoining());
        SendTo(Packet.Create("here", _id, _name), from);
    }

    private void AddOrRefresh(Packet p, IPEndPoint from, bool announce)
    {
        bool added = false;
        lock (_lock)
        {
            if (_peers.TryGetValue(p.Id, out var peer))
            {
                peer.LastSeen = DateTime.UtcNow;   // the endpoint stays the first one we saw
                return;
            }
            if (p.Name.Equals(_name, StringComparison.OrdinalIgnoreCase) ||
                _peers.Values.Any(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
                return;   // name conflict, ignore
            _peers[p.Id] = new Peer { Id = p.Id, Name = p.Name, Endpoint = from, LastSeen = DateTime.UtcNow };
            added = true;
        }
        if (added && announce) _ui.Print($"*** {p.Name} joined ({from})");
    }

    private void Remove(string id, string why)
    {
        Peer? peer;
        lock (_lock)
        {
            if (!_peers.Remove(id, out peer)) return;
        }
        _ui.Print($"*** {peer.Name} {why}");
    }

    private void OnGeneral(Packet p)
    {
        lock (_lock)
        {
            // The same datagram can arrive several times (one copy per network interface).
            if (!_seen.Add(p["mid"]!)) return;
            _seenOrder.Enqueue(p["mid"]!);
            if (_seenOrder.Count > 2000) _seen.Remove(_seenOrder.Dequeue());
            if (_peers.TryGetValue(p.Id, out var peer)) peer.LastSeen = DateTime.UtcNow;
        }
        string who = p.Id == _id ? $"{p.Name} (me)" : p.Name;
        _ui.Print($"[{DateTime.Now:HH:mm:ss}] {who}: {p["text"]}");
    }

    private void OnPrivate(Packet p, IPEndPoint from)
    {
        string? plain = _crypto.Decrypt(p["nonce"]!, p["data"]!);
        if (plain == null)
        {
            Log("DROP", from.ToString(), "private message: authentication failed (other passphrase or changed on the way)");
            return;
        }
        Dictionary<string, string>? inner;
        try { inner = JsonSerializer.Deserialize<Dictionary<string, string>>(plain); }
        catch (JsonException) { inner = null; }
        if (inner == null || !inner.TryGetValue("to", out var to) || !inner.TryGetValue("text", out var text) ||
            !inner.TryGetValue("from", out var sender) || to != _name || sender != p.Name || text.Length > Packet.MaxText)
        {
            Log("DROP", from.ToString(), "private message: bad content or not for me");
            return;
        }
        Log("PM", from.ToString(), $"decrypted from {sender}: {text}");
        _ui.Print($"[{DateTime.Now:HH:mm:ss}] (private) {sender} -> me: {text}");
    }

    // ---------- keyboard ----------

    private bool Command(string line)
    {
        if (line.Length == 0) return true;
        if (line == "/quit") return false;
        if (line == "/users") { _ui.Print(UsersLine()); return true; }
        if (line == "/help")
        {
            _ui.Print("text = general channel | /msg <name> <text> = private | /users | /quit | /test junk | /test big");
            return true;
        }
        if (line.StartsWith("/test ")) { Test(line[6..].Trim()); return true; }
        if (line.StartsWith("/msg ")) { PrivateMessage(line[5..]); return true; }
        if (line.StartsWith('/')) { _ui.Print("unknown command, see /help"); return true; }

        if (line.Length > Packet.MaxText)
        {
            _ui.Print($"too long: {line.Length} characters, at most {Packet.MaxText}");
            return true;
        }
        var p = Packet.Create("msg", _id, _name);
        p["mid"] = Guid.NewGuid().ToString("N");
        p["text"] = line;
        Broadcast(p);   // shown when it comes back, like on every other peer
        return true;
    }

    private void PrivateMessage(string rest)
    {
        int space = rest.IndexOf(' ');
        if (space <= 0) { _ui.Print("usage: /msg <name> <text>"); return; }
        string to = rest[..space], text = rest[(space + 1)..].Trim();
        if (text.Length == 0 || text.Length > Packet.MaxText) { _ui.Print($"the text must have 1-{Packet.MaxText} characters"); return; }

        Peer? peer;
        lock (_lock) peer = _peers.Values.FirstOrDefault(x => x.Name.Equals(to, StringComparison.OrdinalIgnoreCase));
        if (peer == null) { _ui.Print($"*** no user '{to}' is online (see /users)"); return; }

        string inner = JsonSerializer.Serialize(new Dictionary<string, string> { ["from"] = _name, ["to"] = peer.Name, ["text"] = text });
        var (nonce, data) = _crypto.Encrypt(inner);
        var p = Packet.Create("pm", _id, _name);
        p["nonce"] = nonce;
        p["data"] = data;
        SendTo(p, peer.Endpoint);   // unicast: only this peer gets it
        _ui.Print($"[{DateTime.Now:HH:mm:ss}] (private) me -> {peer.Name}: {text}");
    }

    private void Test(string what)
    {
        if (what == "junk")
        {
            Broadcast(Encoding.UTF8.GetBytes("this is not json {{{"), "junk");
            Broadcast(Encoding.UTF8.GetBytes("{\"app\":\"lanchat-mz\",\"v\":\"1\",\"type\":\"msg\",\"id\":\"x\",\"name\":\"bad name!\",\"mid\":\"1\",\"text\":\"hi\"}"), "junk");
            _ui.Print("sent 2 invalid datagrams; every peer drops them and writes it in its log");
        }
        else if (what == "big")
        {
            var p = Packet.Create("msg", _id, _name);
            p["mid"] = Guid.NewGuid().ToString("N");
            p["text"] = new string('a', 6000);
            Broadcast(p);
            _ui.Print("sent a 6 KB datagram; every peer drops it (buffer is 4096 bytes)");
        }
        else _ui.Print("tests: /test junk, /test big");
    }

    // ---------- presence ----------

    private void Housekeeping()
    {
        while (_running)
        {
            Thread.Sleep(PingEveryMs);
            if (!_running) return;
            Broadcast(Packet.Create("ping", _id, _name));

            List<string> gone;
            lock (_lock)
                gone = _peers.Values.Where(x => (DateTime.UtcNow - x.LastSeen).TotalMilliseconds > GoneAfterMs)
                                    .Select(x => x.Id).ToList();
            foreach (var id in gone) Remove(id, "is gone (no sign of life for 15 s)");
        }
    }

    private bool IsJoining() { lock (_lock) return _joining; }

    // Both receive threads can find a name conflict at the same moment: only the first one prints and exits.
    private int _leaving;
    private void Leave(string why)
    {
        if (Interlocked.Exchange(ref _leaving, 1) == 1) { Thread.Sleep(Timeout.Infinite); return; }
        _ui.Print(why);
        _running = false;
        Environment.Exit(3);
    }

    private string UsersLine()
    {
        lock (_lock)
        {
            if (_peers.Count == 0) return "online: only you";
            return "online: " + string.Join(", ", _peers.Values.OrderBy(x => x.Name).Select(x => $"{x.Name} ({x.Endpoint})"));
        }
    }

    // ---------- log ----------

    private void Log(string kind, string endpoint, string text)
    {
        lock (_logLock)
        {
            try { _log.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} | {kind,-5} | {endpoint,-21} | {text}"); }
            catch (ObjectDisposedException) { }
        }
    }

    private static string Preview(byte[] data, int n)
    {
        string s = Encoding.UTF8.GetString(data, 0, Math.Min(n, 120));
        return new string(s.Select(c => char.IsControl(c) ? '.' : c).ToArray()) + (n > 120 ? "..." : "");
    }
}
