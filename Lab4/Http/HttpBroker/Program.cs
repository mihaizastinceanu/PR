// Lab 4, Part 1: message broker with a REST API (JSON over HTTP), on HttpListener.
using System.Net;
using System.Text;
using BrokerCore;
using HttpBroker;

int port = 8080;
if (args.Length > 1 || (args.Length == 1 && !int.TryParse(args[0], out port)))
{
    Console.WriteLine("Usage: HttpBroker [port]   (default 8080). Run it from the folder where data/ and tokens.json should live.");
    return 1;
}
Console.OutputEncoding = Encoding.UTF8;

var broker = new Broker("data");
var tokens = Tokens.Load("tokens.json");
var listener = StartListener(port);
Log.Info($"messages in {broker.DataFolder}, tokens in {tokens.File} ({tokens.Count} publishers)");
Log.Info($"this computer's IPs: {Log.Addresses()}");
broker.Start();

var api = new HttpApi(broker, tokens);
while (true)
{
    var context = await listener.GetContextAsync();
    _ = Task.Run(() => api.HandleAsync(context));   // every request on its own task: many clients at once
}

// "+" = every network card (other computers can connect). Windows allows it only to an admin or after allow_lan.ps1.
static HttpListener StartListener(int port)
{
    var listener = new HttpListener();
    listener.Prefixes.Add($"http://+:{port}/");
    try
    {
        listener.Start();
        Log.Info($"HTTP broker on http://<any IP>:{port}/");
        return listener;
    }
    catch (HttpListenerException)
    {
        listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Log.Info($"HTTP broker on http://localhost:{port}/ only (run allow_lan.ps1 once, as admin, for other computers)");
        return listener;
    }
}
