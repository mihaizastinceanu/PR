using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace BrokerCore;

// One line per request and per delivery: time | client | what | topic | message id | result.
// Written on the screen and appended to broker.log.
public static class Log
{
    private static readonly object Gate = new();
    private const string FileName = "broker.log";

    public static void Request(string client, string what, string topic, string id, string result) =>
        Write($"{client,-22} | {what,-28} | {topic,-10} | {id,-5} | {result}");

    public static void Info(string text) => Write(text);

    private static void Write(string text)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} | {text}";
        lock (Gate)
        {
            Console.WriteLine(line);
            try { File.AppendAllText(FileName, line + Environment.NewLine); } catch (IOException) { }
        }
    }

    // The IPv4 addresses of this computer, to tell the other laptop where to connect.
    public static string Addresses()
    {
        var list = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => $"{n.Name} {a.Address}"));
        return string.Join(", ", list);
    }
}
