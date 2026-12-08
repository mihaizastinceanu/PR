using System.Diagnostics;
using System.Net.Sockets;

namespace Lab2;

// Task 2 demo: many clients connect, wait at a Barrier, then ALL order at the same moment.
// With W workers and N > W clients, W orders are ready after one preparation time,
// the others wait in the queue and are ready one preparation time later.
public static class Demo
{
    public static void Run(string host, int port, int clients, string order)
    {
        Console.WriteLine($"{clients} clients will order '{order}' at the same moment");
        var clock = new Stopwatch();
        var barrier = new Barrier(clients, _ => clock.Start());   // the clock starts when all are connected
        var results = new string[clients];
        var threads = new List<Thread>();

        for (int i = 0; i < clients; i++)
        {
            int n = i;
            var t = new Thread(() =>
            {
                try
                {
                    var s = new Socket(SocketType.Stream, ProtocolType.Tcp);
                    s.Connect(host, port);
                    var conn = new Connection(s);
                    conn.Send("HELLO client");
                    WaitFor(conn, "OK");
                    barrier.SignalAndWait();
                    conn.Send("ORDER " + order);
                    string answer = WaitFor(conn, "ACCEPTED", "REFUSED", "ERROR");
                    if (answer.StartsWith("ACCEPTED")) answer = WaitFor(conn, "READY");
                    results[n] = $"{answer.Split(' ')[0],-8} after {clock.Elapsed.TotalSeconds,5:0.0} s";
                    conn.Send("QUIT");
                    conn.CloseAfterSending();
                }
                catch (Exception e)
                {
                    results[n] = "failed: " + e.Message;
                }
            });
            t.Start();
            threads.Add(t);
        }
        threads.ForEach(t => t.Join());

        for (int i = 0; i < clients; i++)
            Console.WriteLine($"client {i + 1,3}: {results[i]}");
        Console.WriteLine("summary:");
        foreach (var g in results.GroupBy(r => r).OrderBy(g => g.Key))
            Console.WriteLine($"  {g.Count(),3} x {g.Key}");
    }

    private static string WaitFor(Connection conn, params string[] prefixes)
    {
        while (true)
        {
            if (conn.ReadLine(out string line) == ReadStatus.Closed) throw new IOException("server closed");
            if (prefixes.Any(p => line.StartsWith(p))) return line;
        }
    }
}
