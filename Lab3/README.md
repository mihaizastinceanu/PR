# Lab 3 – LAN chat on UDP, without a server (C# / .NET 8)

Every running copy is a **peer**: it sends and receives. The general channel is one broadcast datagram, a private
message is one unicast datagram to one peer, the peers find each other without a server, and private messages are
encrypted with a key derived from a passphrase that all members know.

Only the socket API is used: `System.Net.Sockets.Socket` with `SocketType.Dgram` (`Bind`, `SendTo`, `ReceiveFrom`,
`SetSocketOption`, `Close`). No `UdpClient`, no chat / messaging / discovery library. Helpers: `System.Text.Json`,
`Rfc2898DeriveBytes.Pbkdf2`, `AesGcm`.

## Build and run

```
dotnet build Lab3/Lab3.csproj -c Release
Lab3\bin\Release\net8.0\Lab3.exe <name> <port> <passphrase>
```

Example – three terminals (same computer or different computers on the same network):

```
Lab3 Ana 5000 secret
Lab3 Ion 5000 secret
Lab3 Eve 5000 other      # wrong passphrase: sees the general channel, cannot read private messages
```

Commands:

| command | what it does |
|---|---|
| `text` | message for everybody (general channel) |
| `/msg <name> <text>` | private message, encrypted |
| `/users` | who is online |
| `/quit` | leave (the others are told at once) |
| `/test junk`, `/test big` | send invalid / oversized datagrams (defense demo) |

Each peer writes a log `chat-<name>-<port>.log` in the current folder: every datagram sent, received and dropped
(private messages appear there encrypted, plus one `PM` line with the decrypted text).

Two computers: same Wi-Fi / hotspot, allow `Lab3.exe` in Windows Firewall for **private** networks (UDP in), same port
and passphrase. Some public / university Wi-Fi networks block broadcast between clients – a phone hotspot works.

## Protocol

One datagram = one flat JSON object, all values strings, UTF-8. Every datagram has `app` (`lanchat-mz`), `v` (`1`),
`type`, `id` (random per run – identifies the peer, not the name) and `name` (1–20 of `A-Z a-z 0-9 _ . -`).

| type | sent | extra fields | reaction |
|---|---|---|---|
| `join` | broadcast, twice in the first second | – | "who is online?" – the others add the sender and answer `here` (or `taken`) |
| `here` | unicast to the joiner | – | "I am online"; the source endpoint is my private endpoint |
| `taken` | unicast to the joiner | `to` | the name is used – the joiner prints an error and exits |
| `ping` | broadcast every 5 s | – | "still here"; refreshes (or adds) the peer |
| `bye` | broadcast on `/quit` | – | the peer is removed at once |
| `msg` | broadcast | `mid`, `text` | general message, shown once (same `mid` = duplicate) |
| `pm` | unicast to the receiver | `nonce`, `data` | private: `data` = Base64(AES-GCM ciphertext ‖ 16-byte tag), plaintext = `{"from","to","text"}` |

```
{"app":"lanchat-mz","v":"1","type":"msg","id":"6c1f…","name":"Ana","mid":"9e04…","text":"hello everyone"}
{"app":"lanchat-mz","v":"1","type":"pm","id":"6c1f…","name":"Ana","nonce":"q8w1…","data":"Xk3P…"}
```

A datagram that is not valid JSON, misses a field, has another `app`/`v`, a bad name, a text over 500 characters or is
bigger than the 4096-byte buffer is **dropped and logged**; the chat keeps running.

### Sockets and threads

```
         general socket  0.0.0.0:<port>   SO_REUSEADDR + broadcast   <- receives the general channel (join, ping, bye, msg)
 peer
         private socket  0.0.0.0:<random>                           -> sends EVERY datagram
                                                                    <- receives the unicast ones (here, taken, pm)
```

Because everything is sent from the private socket, the source endpoint of a `join`/`here`/`ping` is already the
private endpoint of the sender, and that is where private messages go.

Threads: main (keyboard), one receiver per socket, housekeeping (ping every 5 s, remove peers silent for 15 s).
The peer table and the set of shown message ids are protected by one lock; console output by another.

## Files

| file | what it does |
|---|---|
| `Program.cs` | arguments |
| `ChatPeer.cs` | sockets, receive loops, protocol, presence, commands, log |
| `Packet.cs` | JSON datagram, validation |
| `Crypto.cs` | PBKDF2 key, AES-256-GCM encrypt / decrypt |
| `ConsoleUi.cs` | prints incoming messages above the line being typed |

## What to show at the defense

1. Start Ana, Ion, Eve (Eve with another passphrase). Each sees the others in its first line; later ones show `*** X joined`.
2. Ana types `hello` → all three see `Ana: hello` once (Ana sees `Ana (me): hello`).
3. Ana: `/msg Ion secret` → only Ion sees it. Eve's log: `DROP … authentication failed` only if it was sent to her;
   with Wireshark the `pm` datagram shows only Base64.
4. Ana: `/msg Ghost hi` → `no user 'Ghost' is online`.
5. Start a second `Lab3 Ana 5000 secret` → `the name Ana is already used`, it exits.
6. Ion `/quit` → others: `Ion left the chat` at once. Kill Eve in Task Manager → after ≤ 15–20 s: `Eve is gone`.
7. `/test junk`, `/test big`, a 600-character line → dropped / refused, logged, chat keeps working.

## Answers – Task 1 (general channel)

**1. Why bind to 0.0.0.0 and not to the IP or 127.0.0.1?** Broadcast datagrams are addressed to the broadcast address
(e.g. 192.168.1.255), not to my IP. A socket bound to a specific IP may not receive them (on Linux it does not), and
one bound to 127.0.0.1 only gets loopback traffic, nothing from other computers. 0.0.0.0 receives on every interface,
so it gets broadcasts and unicasts from all networks, and the program works on any network without knowing its IP.

**2. Several peers on the same computer on the same port?** The general socket sets `SO_REUSEADDR` before `Bind`,
so several sockets can bind `0.0.0.0:<port>`. A broadcast (or multicast) datagram is delivered to **every** socket bound
to that port, so all peers on the computer get the general channel. A unicast datagram would go to only one of them –
that is why private messages use a second socket with its own port.

**3. Your own message comes back – how is it recognised?** Every datagram carries the random `id` of its peer.
For `join`/`ping`/`bye` a datagram with my id is ignored. My own `msg` is *not* printed when I type it: it is printed
when it comes back from the network, like on every other peer, so the author sees exactly what the others see.
Because the message is sent to the broadcast address of every interface, a peer can receive several copies;
the message id `mid` is kept in a set, so each message is shown once.

**4. Why at most 500 characters? What about 100 000?** 500 characters stay (with JSON) under about 1 400 bytes even
with some multi-byte characters, so a datagram fits in one Ethernet frame and is not fragmented. A UDP datagram can
hold at most 65 507 bytes, so 100 000 characters cannot even be sent in one datagram (`SendTo` fails with
`MessageSize`); a big but legal one would be fragmented into many IP packets, and losing one fragment loses all of it.
The receiver's buffer is 4096 bytes: a bigger datagram is dropped and logged.

## Answers – Task 2 (who is online)

**1. How does a new peer learn who is online, how long?** It broadcasts `join` (twice, 0.5 s apart). Every peer
answers with a unicast `here`, so after the 1 s join window the newcomer knows everybody. If a `here` is lost, the
peer still appears with its next `ping`, at most 5 s later.

**2. A peer is killed – when do the others notice? Why not at once like TCP?** A killed peer sends no `bye`.
The others see that its `ping`s stop; after 15 s without any datagram the housekeeping thread removes it
(shown within 15–20 s). UDP has no connection: there is no FIN or RST, the operating system does not tell anybody,
and silence looks the same as "nothing to say" – only a timeout can decide.

**3. Two peers start with the same name at the same moment?** Both are still in their join window. When a joining peer
receives a `join` with its own name, the peer with the **smaller id** keeps the name and answers `taken`; the other one
(bigger id) prints an error and exits. Both apply the same rule, so exactly one survives. A peer that joins later with
a used name always gets `taken`.

## Answers – Task 3 (private messages)

**1. Several peers share the port – how does a private message reach the right one?** It is not sent to the shared
port. Each peer has its own private socket with a port chosen by the system; `join`/`here`/`ping` are sent from that
socket, so the others learn the exact endpoint (IP + private port) and send the `pm` there. Only that one socket owns it.

**2. Why not broadcast it with the receiver's name inside?** Everybody would receive it: anyone (or a modified program,
or Wireshark) could read it, it wastes the bandwidth and CPU of every peer, and privacy would depend on the others
being honest and ignoring it.

**3. A private message to a peer that left a second ago?** If it left with `/quit`, it is already removed from the table:
`no user … is online`. If it was killed, it is still in the table for up to 15 s; the datagram is sent and simply lost
(at most Windows gets an ICMP "port unreachable", which we ignore). The sender is not told – UDP gives no delivery report.

**4. How could the sender know it arrived?** With an acknowledgement: the receiver answers `ack` with the message id;
the sender keeps the message and resends it if no `ack` comes within, say, 1 s; after 3 tries it reports
"not delivered". The receiver remembers the ids it has seen, so a resent message is not shown twice.

## Answers – Task 4 (secure private messages)

**1. Why a key-derivation function and not the bytes of the passphrase?** AES-256 needs exactly 32 random-looking bytes;
a passphrase has a different length and little entropy. PBKDF2-HMAC-SHA256 with 200 000 iterations turns it into a
proper 32-byte key, and makes every guess of an attacker 200 000 times more expensive (brute force / dictionary).
The salt is fixed because all peers must compute the same key without talking to each other.

**2. Which algorithm, why a unique nonce, where from?** AES-256-GCM. GCM is a stream cipher (counter mode): with the
same key and nonce the keystream repeats, so XOR of two ciphertexts = XOR of the two plaintexts, and the
authentication key leaks so messages can be forged. Every message gets 12 bytes from `RandomNumberGenerator`
(cryptographic RNG); with 96 random bits a repeat is practically impossible.

**3. Who can read a private message between Ana and Ion?** Everybody who knows the passphrase (all chat members) and
captures the datagram can decrypt it, because all use the same key. To let only Ana and Ion read it, each pair needs its
own key: e.g. every peer has a key pair and they agree on a shared key with Diffie-Hellman (ECDH), ideally with
authenticated public keys so nobody can sit in the middle.

**4. Can somebody without the passphrase change a message unnoticed?** No. GCM adds a 16-byte authentication tag
computed with the key over the ciphertext and the AAD. Any changed bit makes `Decrypt` throw; the peer drops the
datagram and logs `authentication failed`. Without the key a valid tag cannot be made.

## Control questions

1. **What does UDP not promise (vs TCP)?** No connection, no delivery guarantee, no retransmission, no ordering,
   no duplicate removal, no flow / congestion control. The chat rebuilt: detection of who is present (join/here/ping/
   timeout) instead of a connection, duplicate removal (`mid`), and integrity / authenticity of private messages (GCM).
   It does without delivery guarantee and ordering – a lost chat line is acceptable.
2. **Why is one `SendTo` always one `ReceiveFrom`?** UDP keeps message boundaries: each datagram is delivered whole or
   not at all. So no delimiter or length prefix is needed – one datagram is one message.
3. **How big can a datagram be? Why below ~1 400 bytes?** Max 65 507 bytes of data over IPv4 (65 535 − 20 IP − 8 UDP).
   Ethernet MTU is 1 500 bytes, minus headers (and VPN/tunnel overhead); larger datagrams are fragmented and the loss of
   any fragment loses the whole datagram, some networks drop fragments altogether.
4. **Broadcast vs multicast?** Broadcast goes to every host on the subnet, which must all process it, and does not cross
   routers. Multicast goes only to hosts that joined a group (`224.0.0.0/4`, IGMP), and can be routed. The chat uses
   **directed broadcast** of every interface. With multicast each peer would join a group (e.g. `239.1.2.3`) with
   `AddMembership`, send to the group address, and non-members would not be disturbed.
5. **How many sockets?** Two per peer: general `0.0.0.0:<port>` with `SO_REUSEADDR` (receives broadcasts, shared by
   all peers on the computer) and private `0.0.0.0:0` (system-chosen port, unique, used to send everything and receive
   unicasts – here, taken, pm).
6. **What does the UDP checksum protect?** Accidental damage: flipped bits, wrong delivery (it covers a pseudo-header
   with the IPs). It uses no secret, so whoever changes a datagram on purpose just recomputes it. Against deliberate
   changes a keyed check is needed – the GCM tag.
