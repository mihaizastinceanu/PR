// Lab 3 - chat for the local network on UDP sockets, without a server.
// Every running copy is a peer: it sends and receives.
using System.Text.RegularExpressions;
using Lab3;

if (args.Length != 3 || !int.TryParse(args[1], out int port) || port < 1 || port > 65535)
{
    Console.WriteLine("Usage: Lab3 <name> <port> <passphrase>");
    Console.WriteLine("  All peers of one chat use the same port and the same passphrase.");
    Console.WriteLine("  Example: Lab3 Ana 5000 secret");
    return 1;
}
if (!Regex.IsMatch(args[0], Packet.NamePattern))
{
    Console.WriteLine("The name must have 1-20 characters from A-Z a-z 0-9 _ . -");
    return 1;
}

return new ChatPeer(args[0], port, args[2]).Run();
