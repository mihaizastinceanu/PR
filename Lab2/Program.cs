// Lab 2 - coffee shop over TCP, written on the Socket class only.
// One executable, the first argument picks the role.
using Lab2;

if (args.Length == 0)
{
    PrintUsage();
    return 1;
}

try
{
    switch (args[0].ToLowerInvariant())
    {
        case "server":
        {
            int port = args.Length > 1 ? int.Parse(args[1]) : 5050;
            int? stock = null;
            int workers = Environment.ProcessorCount;
            for (int i = 2; i + 1 < args.Length; i += 2)
            {
                if (args[i] == "--stock") stock = int.Parse(args[i + 1]);
                else if (args[i] == "--workers") workers = int.Parse(args[i + 1]);
            }
            Server.Run(port, new Shop(stock, workers));
            return 0;
        }
        case "client":
        case "provider":
        {
            string host = args.Length > 1 ? args[1] : "127.0.0.1";
            int port = args.Length > 2 ? int.Parse(args[2]) : 5050;
            ConsoleClient.Run(args[0].ToLowerInvariant(), host, port);
            return 0;
        }
        case "demo":
        {
            string host = args.Length > 1 ? args[1] : "127.0.0.1";
            int port = args.Length > 2 ? int.Parse(args[2]) : 5050;
            int clients = args.Length > 3 ? int.Parse(args[3]) : Environment.ProcessorCount + 4;
            string order = args.Length > 4 ? string.Join(' ', args[4..]) : "croissant 1";
            Demo.Run(host, port, clients, order);
            return 0;
        }
        default:
            PrintUsage();
            return 1;
    }
}
catch (System.Net.Sockets.SocketException e)
{
    Console.WriteLine($"Network error: {e.SocketErrorCode} ({e.Message})");
    return 2;
}

static void PrintUsage()
{
    Console.WriteLine("""
        Usage:
          Lab2 server   [port] [--stock N] [--workers N]
          Lab2 client   [host] [port]
          Lab2 provider [host] [port]
          Lab2 demo     [host] [port] [clients] [order, e.g. croissant 1]
        Defaults: host 127.0.0.1, port 5050, random stock 10-50, workers = logical processors.
        """);
}
