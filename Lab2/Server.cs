using System.Net;
using System.Net.Sockets;

namespace Lab2;

public static class Server
{
    public static void Run(int port, Shop shop)
    {
        // The listening socket: it only accepts, it never carries data.
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, port));
        listener.Listen(backlog: 100);

        Log.Write("server", $"listening on 0.0.0.0:{port}, {shop.Workers} workers");
        Log.Write("server", shop.Menu());

        while (true)
        {
            Socket socket = listener.Accept();     // a NEW connected socket for each client
            var session = new Session(socket, shop);
            new Thread(session.Run) { IsBackground = true, Name = "session " + session.Remote }.Start();
        }
    }
}
