// Lab 4, Part 2: the message broker over gRPC.
using System.Text;
using BrokerCore;
using GrpcBroker;
using Microsoft.AspNetCore.Server.Kestrel.Core;

int port = 50051;
if (args.Length > 1 || (args.Length == 1 && !int.TryParse(args[0], out port)))
{
    Console.WriteLine("Usage: GrpcBroker [port]   (default 50051). Run it from the folder where data/ and tokens.json should live.");
    return 1;
}
Console.OutputEncoding = Encoding.UTF8;

var broker = new Broker("data");
var tokens = Tokens.Load("tokens.json");

var builder = WebApplication.CreateBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);   // our own log is enough
// gRPC needs HTTP/2; plain text (no TLS), on every network card.
builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port, o => o.Protocols = HttpProtocols.Http2));
builder.Services.AddGrpc();
builder.Services.AddSingleton(broker);
builder.Services.AddSingleton(tokens);

var app = builder.Build();
app.MapGrpcService<BrokerService>();

Log.Info($"messages in {broker.DataFolder}, tokens in {tokens.File} ({tokens.Count} publishers)");
Log.Info($"gRPC broker on http://<any IP>:{port}; this computer's IPs: {Log.Addresses()}");
broker.Start();
await app.RunAsync();
return 0;
