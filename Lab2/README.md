# Lab 2 – Coffee shop server on TCP sockets (C# / .NET 8)

A coffee shop server built directly on `System.Net.Sockets.Socket`. Clients ask for the menu and order products,
workers prepare the orders, a provider brings new stock, and the server keeps working when a client fails.
No `TcpListener`, `TcpClient`, `NetworkStream` or messaging library is used.

Products: **coffee (4 s), tea (3 s), croissant (2 s)**. At start each product gets a random stock of 10–50.
The preparation time of an order is the sum over its items: `croissant 2 tea 1` = 2·2 + 3 = 7 s (simulated by waiting).

## Build and run

```
dotnet build Lab2/Lab2.csproj -c Release
```

`Lab2` below means `Lab2\bin\Release\net8.0\Lab2.exe`. Open one terminal per program:

```
Lab2 server 5050                         # random stock 10-50, workers = logical processors
Lab2 server 5050 --stock 1 --workers 4   # fixed stock / worker count (for the demos)
Lab2 client   127.0.0.1 5050
Lab2 provider 127.0.0.1 5050
Lab2 demo     127.0.0.1 5050 40 croissant 1    # 40 clients order at the same moment
```

In Rider: open `PR.sln`, pick `Lab2` and set the program arguments (e.g. `server 5050`).
From another computer: use the server's IP from `ipconfig` and allow `Lab2.exe` in Windows Firewall (private network).
The server can also be tested with `telnet 127.0.0.1 5050`.

Client / provider commands:

```
menu
order coffee 1 tea 2 croissant 3
deliver coffee 20            (provider only)
quit
test split    one message in two pieces, then two messages in one piece
test long     a 400 byte message
test junk     invalid bytes
test silent   stop the heartbeat (looks like a lost network)
```

## Protocol

Plain text, **one message per line, ended by `\n`, max 256 bytes** (delimiter framing). Commands are not case sensitive.

| client → server | meaning |
|---|---|
| `HELLO client` / `HELLO provider` | who this connection is (default: client) |
| `MENU` | products, stock and times |
| `ORDER coffee 1 tea 2` | place one order |
| `DELIVER coffee 20` | add stock (provider only) |
| `PING` | heartbeat (the console client sends it every second) |
| `HELP`, `QUIT` | help / leave |

| server → client | meaning |
|---|---|
| `WELCOME ...` | connection ready |
| `OK role=client` / `OK role=provider` | role accepted |
| `MENU coffee=23 (4s), tea=10 (3s), croissant=41 (2s)` | menu |
| `ACCEPTED order=7 time=11s` | products taken, preparation starts later |
| `REFUSED coffee: asked 5, left 3` | not enough stock |
| `READY order=7` | order prepared |
| `DELIVERED coffee +20 = 43` | delivery added |
| `ALERT tea is low: 4 left` | a product fell below 5 (to the provider only) |
| `ERROR ...` | invalid input |
| `PONG`, `BYE` | heartbeat answer / goodbye |

## Files

| file | what it does |
|---|---|
| `Program.cs` | command line, starts one role |
| `Server.cs` | listening socket: `Bind`, `Listen`, `Accept`, one thread per connection |
| `Session.cs` | server side of one connection: reads lines and runs the commands |
| `Connection.cs` | line framing on top of `Receive`, outbox + one writer thread, keep-alive, close |
| `Shop.cs` | stock, order queue, workers, provider, alerts, cancelling |
| `Order.cs` | `Product`, `Order`, `OrderState` |
| `ConsoleClient.cs` | interactive client / provider (keyboard + receive + heartbeat threads) |
| `Demo.cs` | many clients ordering at the same moment |
| `Log.cs` | log line: time, endpoint, text |

How one order flows:

```
client --ORDER--> session thread --lock: check + take stock--> queue --> worker (waits N s) --> READY
                        |                                                                       |
                        +--ACCEPTED--> outbox of the client --> writer thread --> socket <-------+
```

## What to show at the defense

**Task 1.** `menu`, `order croissant 2 tea 1` (ACCEPTED at once, READY after 7 s), `order coffee 9999` (REFUSED),
`order pizza 1` and `order coffee -1` (ERROR), `test split` (two MENU answers).

**Task 2.** `Lab2 server 5050 --stock 100 --workers 4` and `Lab2 demo 127.0.0.1 5050 10 croissant 1`:

```
summary:
    4 x READY    after   2.0 s
    4 x READY    after   4.0 s
    2 x READY    after   6.0 s
```

Last croissant: `Lab2 server 5050 --stock 1 --workers 4`, then the same demo:

```
summary:
    1 x READY    after   2.0 s
    9 x REFUSED  after   0.0 s
```

**Task 3.** Client: `deliver coffee 5` → ERROR. Provider: `deliver coffee 20` → stock grows. Client orders almost all
tea → provider gets `ALERT` without asking. Close the provider, make another product low, start the provider again →
it gets the alert right after `OK role=provider`.

**Task 4.** Order `coffee 5`, then close the client window (or kill it in Task Manager): the server logs
`orders cancelled, products back in stock` and `menu` in another client shows the products back.
`test silent` → after ~5 s the server logs `no heartbeat for 5 s, network lost`. `test long` / `test junk` → ERROR,
the shop keeps working. Close the server → clients print `the server closed the connection` and exit.

## Answers – Task 1

**1. How does the code cut the bytes into messages?** `Connection.ReadLine` takes bytes one at a time from a 1 KB
receive buffer and appends them to `_line` until `\n`. If the buffer is empty it calls `Receive` again, so a message
that came in two pieces is simply completed by the next `Receive`. If one `Receive` brought two messages, the method
returns the first one and the rest stays in the buffer (`_pos`), so the next call returns the second message without
reading the socket. A line longer than 256 bytes is skipped up to its `\n` and answered with ERROR.

**2. Why answer at once and say READY later?** Preparation takes seconds. With an immediate `ACCEPTED order=N` the
client knows the order exists, its number and that the server is alive; the session thread is free to read the next
command; and the slow part happens on a worker. `READY` is a second message that comes when the work is done.

## Answers – Task 2

**1. Shared data and protection.**

| shared data | protection |
|---|---|
| stock, list of active orders, order states, provider, next order number | one `lock (_lock)` in `Shop` |
| order queue | `BlockingCollection<Order>` (thread-safe) |
| outbox of each connection | `BlockingCollection<byte[]>`, one writer thread per connection |
| "is this connection closed" | `Interlocked.Exchange` |
| cancel signal of an order | `ManualResetEventSlim` |
| console of the client | `lock (_console)` |

**2. Two clients want the last croissant.** Without a lock: A reads stock 1, B reads stock 1, both see "enough",
both write 0 and both get ACCEPTED – two croissants sold, one existed. In `PlaceOrder` the check and the subtraction
are inside the same lock, so B reads the stock only after A has taken it and gets REFUSED (see the demo above).

**3. A worker sends READY while the session thread reads.** Reading and writing at the same time is fine, TCP is
full duplex. The problem is two threads *writing* together (bytes of two messages could mix). So nobody writes on the
socket directly: the worker puts READY into the outbox and the single writer thread of that connection sends it.
A slow client also cannot block a worker this way.

**4. Why one worker per core?** It is the right number for CPU work: more threads than cores only take turns.
Here the work is waiting, so twice as many workers would prepare twice as many orders at once (shorter queue) for the
cost of more threads and memory. With real CPU work extra workers would give almost nothing.

## Answers – Task 3

**1. How does the server know the provider?** Its first message is `HELLO provider`. `Shop.TrySetProvider` stores that
session; only one provider can be connected and a role cannot be changed later. `DELIVER` from any other session is
refused. (No password – the server trusts the HELLO.)

**2. Delivery and order at the same time.** Both change the stock inside the same lock, so one finishes before the
other starts. Stock 10, order 3, delivery 20 → always 27. Without the lock both could read 10 and the last write
would leave 7 or 30 (a lost update).

**3. Who sends the alert and when?** The session thread of the client whose order took the stock below 5 notices it in
`PlaceOrder` (under the lock) and puts `ALERT` into the provider's outbox; the provider's writer thread sends it.
If no provider is online, nothing is lost: `TrySetProvider` sends every current low-stock alert as soon as a provider
connects.

## Answers – Task 4

**1. How does the server notice a client is gone?**
* Window closed / `quit`: `Receive` returns 0 – noticed at once.
* Process killed: the OS closes the socket, `Receive` returns 0 or throws `ConnectionReset` – at once.
* Network lost (cable, Wi-Fi): nothing arrives, not even FIN – **not** at once. Our client sends `PING` every second;
  after the first PING the server sets `ReceiveTimeout = 5 s`, so 5 s of silence → `TimedOut` → client gone.
  For clients that never PING (telnet) TCP keep-alive is on (10 s idle + 3 probes × 2 s).

**2. Client gone while its order is prepared.** `Session.Run` ends in `finally` → `Shop.ClientGone`. Under the lock it
marks the client's orders `Cancelled`, puts the products back into the stock and calls `CancelSignal.Set()`.
The worker waits with `CancelSignal.Wait(prepTime)`, so it wakes up immediately and takes the next order.
An order still in the queue is skipped when a worker takes it.

**3. Why must the client read the keyboard and the socket at the same time?** Both calls block. With one thread,
`READY` would only appear after the user presses Enter. The console client has one thread for `Receive`, one for
`PING` and the main thread for the keyboard. A console lock lets the receive thread print a message above the line
being typed and then redraw that line.

## Control questions

1. **Listening socket vs accepted sockets?** The listening socket only accepts new connections, it never carries data.
   Each `Accept` returns a new connected socket for one client. Five clients + provider = 1 listening + 6 connected sockets.
2. **Why is one send not one receive?** TCP is a byte stream: it keeps order but not message borders – one send can
   arrive in pieces, several sends can arrive together. Our protocol ends each message with `\n` and `ReadLine` rebuilds them.
3. **Receive returns 0 / connection reset?** 0 = the other side closed normally (FIN), no more data will come.
   `ConnectionReset` = the connection was broken abruptly (RST), e.g. the process crashed. In both cases the session
   closes the socket and cancels the client's orders.
4. **Producer-consumer?** Orders: producers are the session threads, the queue is `_queue`, consumers are the workers.
   Outgoing messages: producers are sessions and workers, the queue is each connection's outbox, the consumer is its writer thread.
5. **Cost of a thread waiting for a client, 1000 clients?** A blocked thread uses no CPU but holds a stack (~1 MB reserved)
   and kernel resources. We use 2 threads per connection, so 1000 clients ≈ 2000 threads – it works, but wastes memory and
   scheduling. The scalable way is async I/O (`ReceiveAsync` / `await`), which holds no thread while waiting.
6. **A race without locks (step by step).** Stock 10. Order thread reads 10. Delivery thread reads 10. Delivery writes
   10 + 20 = 30. Order writes 10 − 3 = 7. Final 7 instead of 27 – the delivery is lost. With the lock the read and the
   write of each operation happen together.
7. **What identifies a TCP connection?** The 4-tuple (client IP, client port, server IP, server port). Five clients on
   one machine have the same IP and server port but the OS gives each a different client (ephemeral) port.

## Limits

* Two threads per connection (session + writer); fine for a lab, async I/O would be needed for thousands of clients.
* No authentication of the provider and no TLS.
