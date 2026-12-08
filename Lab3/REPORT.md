# Laboratory Work 3 – LAN Chat on UDP Sockets

## AIM OF THE WORK

### Purpose of the work

The purpose of this laboratory work is to build a chat for the local network directly on UDP sockets, without a
server. Every running copy of the program is a peer that both sends and receives. A message for the general channel
reaches everybody with one broadcast datagram, a private message is one datagram sent to one peer only, the peers find
each other without any server, and the private messages are encrypted with a key derived from a passphrase known by
all members of the chat.

### Problem statement

- **Task 1** – the general channel: every typed line is one broadcast datagram, shown once by every peer, the author
  included.
- **Task 2** – who is online: a peer announces itself, the others answer, names are unique, a keep-alive every 5 s, a
  goodbye on `/quit`, and a 15 s timeout for peers that disappear.
- **Task 3** – private messages: one datagram sent only to the endpoint of the receiver, and an error for a name that
  is not online.
- **Task 4** – secure private messages: a key derived from the passphrase with PBKDF2 and AES-256-GCM with a random
  nonce for every message.

Only the socket API is used: `System.Net.Sockets.Socket` with `SocketType.Dgram` (`Bind`, `SendTo`, `ReceiveFrom`,
`SetSocketOption`, `Close`). No `UdpClient` and no library for chat, messaging or service discovery. The helpers used
are `System.Text.Json` and the standard cryptographic classes `Rfc2898DeriveBytes` and `AesGcm`.

Source code: https://github.com/mihaizastinceanu/PR, folder `Lab3`.

## 1 DESIGN OF THE SOLUTION

### 1.1 Hardware and software

*Table 1.1 - Test machine*

| Item | Value |
|---|---|
| CPU | Intel Core i7-10870H @ 2.20 GHz, 8 physical cores / 16 logical processors |
| RAM | 16 GB (15.8 GB usable) |
| OS | Windows 11 Enterprise LTSC 2024, 10.0.26100, x64 |
| Language / runtime | C# 12, .NET SDK 8.0.428, target net8.0, Release build |
| Network | several peers on one computer; 2 active IPv4 interfaces (Wi-Fi and a virtual adapter), so 2 broadcast addresses |

### 1.2 Usage and commands

```
Lab3 <name> <port> <passphrase>
Lab3 Ana 5000 secret
```

All peers of one chat use the same port and the same passphrase. The commands are: a plain line of text (general
channel), `/msg <name> <text>` (private message), `/users`, `/quit`, and for the defense `/test junk` and `/test big`
(invalid and oversized datagrams). Every peer writes a log `chat-<name>-<port>.log` with every datagram sent,
received and dropped.

*Table 1.2 - Source files*

| File | What it does |
|---|---|
| `Program.cs` | checks the arguments and starts the peer |
| `ChatPeer.cs` | the two sockets, receive loops, protocol, presence, commands, log |
| `Packet.cs` | a datagram as a flat JSON object, and its validation |
| `Crypto.cs` | PBKDF2 key, AES-256-GCM encryption and decryption |
| `ConsoleUi.cs` | prints incoming messages above the line being typed |

### 1.3 The protocol

Every message is exactly one UDP datagram that holds one flat JSON object with string values, in UTF-8. Every
datagram has the fields `app` (`lanchat-mz`), `v` (`1`), `type`, `id` (a random value chosen at start; it identifies
the peer, not the name) and `name` (1–20 characters from `A-Z a-z 0-9 _ . -`).

*Table 1.3 - Types of datagrams*

| Type | Sent | Extra fields | Reaction |
|---|---|---|---|
| `join` | broadcast, twice in the first second | – | "who is online?" – the others add the sender and answer `here` or `taken` |
| `here` | unicast to the joiner | – | "I am online"; its source endpoint is my private endpoint |
| `taken` | unicast to the joiner | `to` | the name is used: the joiner prints an error and exits |
| `ping` | broadcast every 5 s | – | "still here": refreshes or adds the peer |
| `bye` | broadcast on `/quit` | – | the peer is removed at once |
| `msg` | broadcast | `mid`, `text` | a line of the general channel, shown once |
| `pm` | unicast to the receiver | `nonce`, `data` | private message, `data` = Base64(ciphertext + 16-byte tag) |

A datagram that is not valid JSON, misses a field, has another `app` or `v`, a bad name, a text longer than 500
characters, or is bigger than the 4096-byte receive buffer is dropped and written to the log. The chat never stops
because of it.

```
{"app":"lanchat-mz","v":"1","type":"msg","id":"9a935dbe...","name":"Ion",
 "mid":"8f1533df...","text":"hi Ana, Ion here"}
{"app":"lanchat-mz","v":"1","type":"pm","id":"4f6312c5...","name":"Ana",
 "nonce":"KzzC9lT9NipyNbrG","data":"uBuQf53yWscOnze+wBFle7j51IfYYGCJ..."}
```

*Listing 1.1 - A general message and a private message as they were logged*

### 1.4 Sockets and threads

Every peer has two sockets:

- **general** – bound to `0.0.0.0:<port>` with `SO_REUSEADDR` and broadcast enabled. All peers of one computer can
  bind the same port, and every one of them receives the broadcasts (join, ping, bye, msg).
- **private** – bound to `0.0.0.0:0`, a port chosen by the system. It sends every datagram of the peer and receives
  the unicast ones (here, taken, pm). Because everything is sent from it, the source endpoint of a `join`, `here` or
  `ping` is already the private endpoint of the sender, and that is where private messages are sent.

```
_general = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
_general.SetSocketOption(SocketOptionLevel.Socket,
                         SocketOptionName.ReuseAddress, true);
_general.EnableBroadcast = true;
_general.Bind(new IPEndPoint(IPAddress.Any, _port));

_private = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
_private.EnableBroadcast = true;
_private.Bind(new IPEndPoint(IPAddress.Any, 0));
```

*Listing 1.2 - The two sockets of a peer (ChatPeer.OpenSockets)*

The general channel is sent to the directed broadcast address (address OR NOT mask) of every IPv4 interface that is
up, or to 255.255.255.255 if there is none. A peer has four threads: the main thread reads the keyboard, one thread
blocks in `ReceiveFrom` on each socket, and a housekeeping thread sends `ping` every 5 s and removes silent peers. The
table of peers and the set of shown message ids are protected by one lock; the console and the log have their own
locks.

## 2 TASK 1 – THE GENERAL CHANNEL

### 2.1 Implementation

A typed line becomes a `msg` datagram with a new message id `mid` and is broadcast. The author does not print it when
typing: it prints it when the datagram comes back from the network, like every other peer. Because the datagram is
sent to the broadcast address of every interface, a peer can receive several copies; the ids already shown are kept
in a set, so each message is shown once.

```
private void OnGeneral(Packet p)
{
    lock (_lock)
    {
        // one copy per network interface can arrive
        if (!_seen.Add(p["mid"]!)) return;
        _seenOrder.Enqueue(p["mid"]!);
        if (_seenOrder.Count > 2000) _seen.Remove(_seenOrder.Dequeue());
        ...
    }
    string who = p.Id == _id ? $"{p.Name} (me)" : p.Name;
    _ui.Print($"[{DateTime.Now:HH:mm:ss}] {who}: {p["text"]}");
}
```

*Listing 2.1 - Showing a message of the general channel once*

### 2.2 Results

Three peers ran on one computer: Ana and Ion with the passphrase `secret`, and Eve with the passphrase `other`.

```
Ana:  [11:37:33] Ion: hi Ana, Ion here
      [11:37:34] Ana (me): hello everyone
Ion:  [11:37:33] Ion (me): hi Ana, Ion here
      [11:37:34] Ana: hello everyone
Eve:  [11:37:33] Ion: hi Ana, Ion here
      [11:37:34] Ana: hello everyone
```

*Listing 2.2 - Every peer, the author included, shows every message once*

```
Ana:  too long: 600 characters, at most 500
      sent 2 invalid datagrams; every peer drops them and writes it in its log
      sent a 6 KB datagram; every peer drops it (buffer is 4096 bytes)
Ion's log:
11:37:38.585 | DROP | 172.18.7.189:57472 | general: not a flat JSON object of
             strings: this is not json {{{
11:37:38.585 | DROP | 172.18.7.189:57472 | general: bad name: {"app":"lanchat-mz",
             "v":"1","type":"msg","id":"x","name":"bad name!",...}
11:37:39.109 | DROP | 172.18.7.189:57472 | general: datagram bigger than 4096 bytes
```

*Listing 2.3 - A message over 500 characters, invalid and oversized datagrams*

### 2.3 Answers to the questions

**1. Why is the socket bound to all the addresses of the computer (0.0.0.0), and not to its IP address or to
127.0.0.1?** Broadcast datagrams are addressed to the broadcast address (for example 192.168.1.255), not to the IP of
the computer. A socket bound to one IP may not receive them (on Linux it does not), and a socket bound to 127.0.0.1
receives only loopback traffic, nothing from other computers. `0.0.0.0` receives on every interface, so the program
works on any network without knowing its own IP.

**2. How can several peers on the same computer bind the same port? Which of them receive a message of the general
channel?** The general socket sets `SO_REUSEADDR` before `Bind`, so several sockets can bind `0.0.0.0:<port>`. A
broadcast datagram is delivered to every socket bound to that port, so all peers receive the general channel. A
unicast datagram would reach only one of them; that is why private messages use a second socket with its own port.

**3. Your own message comes back to you. How does your chat recognise it?** Every datagram carries the random `id` of
its peer. For `join`, `ping` and `bye` a datagram with my own id is ignored. My own `msg` is shown when it comes back,
marked `(me)`, so the author sees exactly what the others see; copies that arrive through other interfaces have the
same `mid` and are skipped.

**4. Why at most 500 characters? What would happen to a message of 100 000 characters?** 500 characters with the
JSON fields stay below about 1 400 bytes, so one datagram fits in one Ethernet frame and is not fragmented. A UDP
datagram can carry at most 65 507 bytes, so 100 000 characters cannot be sent in one datagram at all (`SendTo` fails
with `MessageSize`). A large but legal datagram would be split into many IP fragments, and the loss of one fragment
loses all of it. The receive buffer has 4096 bytes, and a bigger datagram is dropped and logged (Listing 2.3).

## 3 TASK 2 – WHO IS ONLINE

### 3.1 Implementation

At start a peer broadcasts `join` twice, half a second apart, and waits one second. Every peer that receives a `join`
adds the sender and answers `here` with a unicast datagram, or `taken` if the name is already used by itself or by
another peer online. The housekeeping thread broadcasts `ping` every 5 s and removes every peer that sent nothing for
15 s. On `/quit` the peer broadcasts `bye` and the others remove it at once.

If two peers join with the same name at the same moment, both are still in their join window. The rule is the same on
both sides: the peer with the smaller id keeps the name and answers `taken`, the other one prints an error and exits.

```
if (sameAsMine && _joining && string.CompareOrdinal(_id, p.Id) > 0)
{
    _ui.Print($"*** {p.Name} is joining with the same name at the same "
              + "moment, and wins. Choose another name.");
    _running = false;
    Environment.Exit(3);
}
if (conflict)   // same name as mine, or as another peer online
{
    var t = Packet.Create("taken", _id, _name);
    t["to"] = p.Id;
    SendTo(t, from);
    return;
}
AddOrRefresh(p, from, announce: !IsJoining());
SendTo(Packet.Create("here", _id, _name), from);
```

*Listing 3.1 - The reaction to a join (ChatPeer.OnJoin)*

### 3.2 Results

```
Ana:  joined the chat on port 5000 as Ana. online: Ion (172.18.7.189:57473)
      *** Eve joined (172.18.7.189:57474)
Ion:  joined the chat on port 5000 as Ion. online: Ana (172.18.7.189:57472),
      Eve (172.18.7.189:57474)
Eve:  joined the chat on port 5000 as Eve. online: Ana (172.18.7.189:57472),
      Ion (172.18.7.189:57473)
second "Ana":
      *** the name Ana is already used in this chat, choose another one
```

*Listing 3.2 - Peers find each other; a second Ana is refused*

```
Max (1): joined the chat on port 5096 as Max. online: only you
Max (2): *** Max is joining with the same name at the same moment, and wins.
         Choose another name.
```

*Listing 3.3 - Two peers start with the same name at the same moment*

```
Ana:  *** Ion left the chat                        (Ion typed /quit)
      *** Eve is gone (no sign of life for 15 s)   (Eve killed at 11:37:44,
                                                    last ping at 11:37:42)
      online: only you
```

*Listing 3.4 - A peer that leaves politely and a peer that is killed*

### 3.3 Answers to the questions

**1. How does a new peer learn who is already online, and how long does it take?** It broadcasts `join`, and every
peer answers `here` with a unicast datagram. After the join window of 1 s the newcomer knows everybody (Listing 3.2).
If a `here` is lost, the peer still appears with its next `ping`, at most 5 s later.

**2. The process of a peer is killed. How and when do the others notice? Why can they not notice it at once, as a TCP
server notices a closed connection?** A killed peer sends no `bye`. The others see that its pings stop, and after 15 s
of silence the housekeeping thread removes it; because the check runs every 5 s, it is noticed 15–20 s after the
last datagram. UDP has no connection: no FIN and no RST is sent, the operating system tells nobody, and silence looks
the same as "nothing to say". Only a timeout can decide.

**3. Two peers start with the same name at the same moment. What happens?** Both are in their join window and each
receives the `join` of the other. Both apply the same rule: the smaller id keeps the name and answers `taken`, the
bigger id prints an error and exits. Exactly one of them stays (Listing 3.3).

## 4 TASK 3 – PRIVATE MESSAGES

### 4.1 Implementation

`/msg <name> <text>` looks the name up in the table of peers. If it is not there, the user gets an error. Otherwise
the message is encrypted (Task 4) and sent with `SendTo` from the private socket to the private endpoint of that peer
only. The receiver checks that the decrypted message is for its own name and from the sender of the datagram.

### 4.2 Results

```
Ana:  [11:37:35] (private) me -> Ion: see you at 5
      *** no user 'Ghost' is online (see /users)
      online: Eve (172.18.7.189:57474), Ion (172.18.7.189:57473)
Ion:  [11:37:35] (private) Ana -> me: see you at 5
Eve:  (nothing)
```

*Listing 4.1 - A private message reaches only Ion; an unknown name gives an error*

### 4.3 Answers to the questions

**1. Several peers on one computer share the port of the chat. How does a private message reach the right one?** It
is not sent to the shared port. Every peer has its own private socket with a port chosen by the system, and the
others learn that endpoint from the source of its `join`, `here` and `ping`. The `pm` is sent to that endpoint, which
belongs to one socket only.

**2. Why is a private message not sent to everybody, with the name of its receiver inside?** Everybody would receive
it: anybody with a modified program or Wireshark could read it, it would waste the bandwidth and the processing of
every peer, and the privacy would depend on the other programs being honest and ignoring it.

**3. What happens to a private message sent to a peer that left a second ago?** If it left with `/quit`, it was
removed at once and the sender gets "no user ... is online". If it was killed, it stays in the table for up to 15–20 s;
the datagram is sent and simply lost (at most Windows receives an ICMP "port unreachable", which the program ignores).
The sender is not told, because UDP gives no delivery report.

**4. UDP can lose a private message. How could the sender know that it arrived, and what would it do when it did
not?** With an acknowledgement: the receiver answers `ack` with the message id, and the sender keeps the message and
sends it again if no `ack` comes within about one second. After three tries it tells the user that the message was
not delivered. The receiver remembers the ids it has seen, so a message sent twice is shown once.

## 5 TASK 4 – SECURE PRIVATE MESSAGES

### 5.1 Implementation

The key is derived once at start: PBKDF2-HMAC-SHA256 of the passphrase with a fixed salt and 200 000 iterations,
32 bytes. Every private message gets a new random 12-byte nonce from the cryptographic random generator. The inner
JSON `{"from","to","text"}` is encrypted with AES-256-GCM; the 16-byte authentication tag is appended to the
ciphertext, and the additional authenticated data is the constant `lanchat-mz pm`.

```
_key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), Salt,
                                 Iterations, HashAlgorithmName.SHA256, 32);

public (string nonce, string data) Encrypt(string plain)
{
    byte[] nonce = RandomNumberGenerator.GetBytes(12);
    byte[] pt = Encoding.UTF8.GetBytes(plain);
    byte[] ct = new byte[pt.Length];
    byte[] tag = new byte[TagSize];
    using var aes = new AesGcm(_key, TagSize);
    aes.Encrypt(nonce, pt, ct, tag, Aad);
    return (Convert.ToBase64String(nonce),
            Convert.ToBase64String(ct.Concat(tag).ToArray()));
}
```

*Listing 5.1 - Key derivation and encryption (Crypto.cs)*

If decryption fails (another passphrase, or a datagram changed on the way), `AesGcm.Decrypt` throws, and the datagram
is dropped and logged.

### 5.2 Results

```
Ana's log (on the wire, encrypted):
SENT | 172.18.7.189:57473 | pm {"app":"lanchat-mz","v":"1","type":"pm",
     "id":"4f6312c5...","name":"Ana","nonce":"KzzC9lT9NipyNbrG",
     "data":"uBuQf53yWscOnze+wBFle7j51IfYYGCJuT4H126CmEmWPNBbLrdeGX9I..."}
Ion's log:
11:37:35.918 | PM   | 172.18.7.189:57472 | decrypted from Ana: see you at 5
Eve's log (Ana sent "/msg Eve can you read this", Eve has another passphrase):
11:37:40.141 | DROP | 172.18.7.189:57472 | private message: authentication
             failed (other passphrase or changed on the way)
```

*Listing 5.2 - The private message is encrypted on the wire; a wrong key cannot read it*

### 5.3 Answers to the questions

**1. Why is the key derived with a key-derivation function, and not taken from the bytes of the passphrase?** AES-256
needs exactly 32 bytes that look random, while a passphrase has another length and little entropy. PBKDF2 turns it
into a proper key, and its 200 000 iterations make every guess of an attacker 200 000 times more expensive, which
slows down dictionary and brute-force attacks. The salt is fixed because all peers must compute the same key without
talking to each other.

**2. Which algorithm encrypts your messages? Why must its nonce never be used twice with the same key, and where do
yours come from?** AES-256-GCM. GCM works in counter mode: with the same key and nonce the same keystream is produced,
so the XOR of two ciphertexts gives the XOR of the two plaintexts, and the authentication key can be recovered, which
allows forged messages. Every message gets 12 new bytes from `RandomNumberGenerator`; with 96 random bits a repeat is
practically impossible.

**3. Every member of the chat knows the passphrase. Who can read a private message between Ana and Ion? What would be
needed so that only the two of them can?** Every member who captures the datagram can decrypt it, because all use the
same key. To let only Ana and Ion read it, every pair needs its own key: for example each peer has a key pair, and two
peers agree on a shared key with Diffie-Hellman (ECDH), with public keys that are checked so that nobody can sit in the
middle.

**4. Can somebody who does not know the passphrase change an encrypted message without the receiver noticing? What
protects against it?** No. GCM adds a 16-byte authentication tag computed with the key over the ciphertext and the
additional data. A single changed bit makes the check fail, and the peer drops the datagram (Listing 5.2). Without the
key a valid tag cannot be computed.

## 6 CONTROL QUESTIONS

**1. Which promises of TCP does UDP not make? Which of them did your chat rebuild, and which did it do without?** UDP
has no connection, no delivery guarantee, no retransmission, no ordering, no removal of duplicates and no flow or
congestion control. The chat rebuilt the knowledge of who is present (join, here, ping, timeout) instead of a
connection, the removal of duplicates (`mid`), and the integrity of private messages (GCM). It does without delivery
guarantees and ordering: a lost chat line is acceptable.

**2. Why is one sendto always one recvfrom with UDP, while one send is not one receive with TCP? Why did your chat
need no delimiter and no length prefix?** UDP keeps the borders of messages: a datagram is delivered whole or not at
all. TCP is a byte stream without borders. So one datagram is one message and no framing is needed.

**3. How big can a UDP datagram be? Why should it stay below about 1 400 bytes on a real network?** At most 65 507
bytes of data over IPv4 (65 535 minus 20 bytes of IP header and 8 bytes of UDP header). The Ethernet MTU is 1 500
bytes, and tunnels and VPNs take some of it; bigger datagrams are fragmented, the loss of any fragment loses the whole
datagram, and some networks drop fragments.

**4. What is the difference between broadcast and multicast? Which one does your chat use for the general channel,
and what would change with the other one?** A broadcast goes to every host of the subnet, which must all process it,
and is not routed. A multicast goes only to the hosts that joined a group (224.0.0.0/4, through IGMP), and can be
routed. The chat uses the directed broadcast of every interface. With multicast every peer would join a group such as
239.1.2.3 with `AddMembership` and send to the group address, and computers outside the chat would not be disturbed.

**5. How many sockets does your chat use? To which address and port is each of them bound, and why?** Two per peer.
The general socket is bound to `0.0.0.0:<port>` with `SO_REUSEADDR`: it receives the broadcasts and is shared by all
peers of the computer. The private socket is bound to `0.0.0.0:0`: its port is unique, it sends everything and
receives the unicast datagrams.

**6. What does the checksum in the UDP header protect against? Why is it not enough against somebody who changes your
datagrams on purpose?** It protects against accidental damage, such as flipped bits, and covers a pseudo-header with
the IP addresses. It uses no secret, so whoever changes a datagram on purpose simply computes the new checksum.
Against deliberate changes a keyed check is needed, such as the GCM tag.

## CONCLUSIONS

In this laboratory work I built a chat for the local network on bare UDP sockets, without any server. All four tasks
work: a line of the general channel is one broadcast and is shown once by every peer; peers find each other with
join and here, keep their presence with ping, leave with bye, and disappear after 15 s of silence; names are unique,
even when two peers start at the same moment; a private message is one unicast datagram to the private endpoint of
its receiver; and private messages are encrypted and authenticated with AES-256-GCM and a key derived with PBKDF2.

I learned that UDP keeps message borders but gives no connection, no delivery report and no order, so everything a
chat needs about presence has to be built with messages and timeouts. The trick of two sockets per peer, one shared
for broadcasts and one unique for unicasts, solves the problem of several peers on one computer. Finally, I saw that
encryption alone is not enough: the authentication tag of GCM is what lets a receiver reject a changed or foreign
message, and a passphrase shared by everybody protects the chat from outsiders, but not the members from each other.
