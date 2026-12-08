# Laboratory Work 2 – Coffee Shop Server on TCP Sockets

## AIM OF THE WORK

### Purpose of the work

The purpose of this laboratory work is to build a server directly on TCP sockets and to see the problems that come
with it: cutting a byte stream into messages, serving many clients at the same time, protecting the data they share,
and staying alive when clients fail. The server is a coffee shop. Clients ask for the menu and order products, a fixed
number of workers prepare the orders, a provider brings new stock, and every client is told when its order is ready.

### Problem statement

- **Task 1 (grade 5)** – one client: menu, orders, refusals and errors; the server answers at once and says later that
  the order is ready.
- **Task 2 (grade 6)** – many clients at the same time, a fixed number of workers (one per logical processor), a queue
  of orders, and a stock that two clients can never sell twice.
- **Task 3 (grade 7)** – a provider that delivers new stock and is alerted without asking when a product runs low.
- **Task 4 (grade 8)** – failures: a closed client, a killed process, a lost network, invalid input and a server that
  disappears.

Only the `System.Net.Sockets.Socket` class is used (`Bind`, `Listen`, `Accept`, `Connect`, `Send`, `Receive`). No
`TcpListener`, `TcpClient`, `NetworkStream` or library for HTTP, RPC or messaging is used.

Source code: https://github.com/mihaizastinceanu/PR, folder `Lab2`. Its `README.md` explains how to build and run it.

## 1 DESIGN OF THE SOLUTION

### 1.1 Hardware and software

*Table 1.1 - Test machine*

| Item | Value |
|---|---|
| CPU | Intel Core i7-10870H @ 2.20 GHz, 8 physical cores / 16 logical processors |
| RAM | 16 GB (15.8 GB usable) |
| OS | Windows 11 Enterprise LTSC 2024, 10.0.26100, x64 |
| Language / runtime | C# 12, .NET SDK 8.0.428, target net8.0, Release build |
| Workers created by the server | 16 (one per logical processor) |
| Network | server and clients on one computer, loopback 127.0.0.1, port 5050 |

### 1.2 The shop

The shop sells three products: coffee (4 s), tea (3 s) and croissant (2 s). At start every product gets a random
stock between 10 and 50 (or a fixed amount with `--stock N`). The preparation time of an order is the sum over its
items, so `croissant 2 tea 1` takes 2·2 + 3 = 7 s. Preparation is simulated by waiting.

One executable starts in the role given on the command line:

```
Lab2 server   [port] [--stock N] [--workers N]
Lab2 client   [host] [port]
Lab2 provider [host] [port]
Lab2 demo     [host] [port] [clients] [order]
```

*Table 1.2 - Source files*

| File | What it does |
|---|---|
| `Program.cs` | reads the command line and starts one role |
| `Server.cs` | listening socket: `Bind`, `Listen`, `Accept`, one thread per connection |
| `Session.cs` | the server side of one connection: reads lines and runs the commands |
| `Connection.cs` | line framing on top of `Receive`, the outbox and its writer thread, keep-alive, close |
| `Shop.cs` | stock, order queue, workers, provider, alerts, cancelling |
| `Order.cs` | `Product`, `Order`, `OrderState` |
| `ConsoleClient.cs` | interactive client / provider (keyboard, receive and heartbeat threads) |
| `Demo.cs` | many clients that order at the same moment |
| `Log.cs` | one log line: time, endpoint, text |

### 1.3 The protocol

The protocol is plain text: one message per line, ended by `\n`, at most 256 bytes. A delimiter was chosen because
the messages are short text and the server can also be tested by hand with telnet. Commands are not case sensitive.

*Table 1.3 - Messages sent to the server*

| Message | Meaning |
|---|---|
| `HELLO client` / `HELLO provider` | who this connection is (default: client) |
| `MENU` | products, stock and preparation times |
| `ORDER coffee 1 tea 2` | place one order |
| `DELIVER coffee 20` | add stock (provider only) |
| `PING` | heartbeat, sent every second by the console client |
| `HELP`, `QUIT` | list of commands / leave |

*Table 1.4 - Messages sent by the server*

| Message | Meaning |
|---|---|
| `WELCOME ...` | the connection is ready |
| `OK role=client` / `OK role=provider` | the role was accepted |
| `MENU coffee=23 (4s), tea=10 (3s), croissant=41 (2s)` | the menu |
| `ACCEPTED order=7 time=11s` | the products were taken, preparation follows |
| `REFUSED coffee: asked 5, left 3` | not enough stock |
| `READY order=7` | the order is prepared |
| `DELIVERED coffee +20 = 43` | the delivery was added |
| `ALERT tea is low: 4 left` | a product fell below 5 (provider only) |
| `ERROR ...` | invalid input |
| `PONG`, `BYE` | heartbeat answer / goodbye |

### 1.4 Threads and shared data

The server uses one thread per connection (it reads and executes commands), one writer thread per connection (it
sends the outbox), and a fixed pool of workers. The path of one order is:

```
client --ORDER--> session thread --lock: check + take stock--> queue --> worker
                       |                                                  |
                       +--ACCEPTED--> outbox --> writer thread --> client <-- READY
```

Nobody writes on a socket directly. Every message goes into the outbox of the connection (a `BlockingCollection`),
and the single writer thread of that connection sends the messages in order. So two threads never write on the same
socket at the same time, and a slow client cannot block a worker.

## 2 TASK 1 – ONE CLIENT

### 2.1 Implementation

`Connection.ReadLine` rebuilds the messages from the byte stream. It takes the bytes one by one from a 1 KB receive
buffer and collects them until `\n`. When the buffer is empty it calls `Receive` again.

```
public ReadStatus ReadLine(out string line)
{
    line = "";
    bool tooLong = false;
    while (true)
    {
        if (_pos == _count)
        {
            _count = _socket.Receive(_buffer);   // blocks; 0 = other side closed
            _pos = 0;
            if (_count == 0) return ReadStatus.Closed;
        }
        byte b = _buffer[_pos++];
        if (b == (byte)'\n')
        {
            if (tooLong) { _line.Clear(); return ReadStatus.TooLong; }
            ...
            return Decode(bytes, out line) ? ReadStatus.Line : ReadStatus.Invalid;
        }
        if (_line.Count >= MaxLineBytes) tooLong = true;   // skip up to '\n'
        else _line.Add(b);
    }
}
```

*Listing 2.1 - Cutting the byte stream into lines (Connection.cs)*

An order is checked in two steps. `Shop.TryParse` checks the words: the product must exist and the quantity must be
a whole number from 1 to 10 000. `Shop.PlaceOrder` then compares the quantities with the stock, inside the lock.

### 2.2 Results

```
connected to 127.0.0.1:5050 as client, type help
WELCOME to the coffee shop. HELLO client|provider, MENU, ORDER <product> <qty> ..., HELP
OK role=client
MENU coffee=20 (4s), tea=20 (3s), croissant=20 (2s)
ACCEPTED order=1 time=7s
READY order=1
REFUSED coffee: asked 9999, left 20
ERROR unknown product 'pizza', we have coffee, tea, croissant
ERROR quantity of coffee must be a whole number from 1 to 10000
ERROR only the provider can deliver (send HELLO provider first)
sent 'ME' + 'NU\nMENU\n' -> expect two MENU answers
MENU coffee=20 (4s), tea=19 (3s), croissant=18 (2s)
MENU coffee=20 (4s), tea=19 (3s), croissant=18 (2s)
```

*Listing 2.2 - The client window: menu, an order of 7 s, refusals, errors and the split test*

```
11:35:59.324 | 127.0.0.1:62332 | client: order croissant 2 te...
11:35:59.331 | 127.0.0.1:62332 | order #1 accepted: croissant 2 tea 1, 7s
11:35:59.331 | worker 9        | preparing order #1 (7s)
11:36:06.337 | worker 9        | order #1 ready
11:36:07.250 | 127.0.0.1:62332 | order refused: coffee: asked 9999, left 20
11:36:07.600 | 127.0.0.1:62332 | invalid input: unknown product 'pizza', ...
11:36:08.917 | 127.0.0.1:62332 | client: MENU
11:36:08.917 | 127.0.0.1:62332 | client: MENU
```

*Listing 2.3 - The server log of the same session, with the endpoint of the client*

The order was accepted at 11:35:59.331 and was ready at 11:36:06.337, exactly 7 s later. `test split` sends `ME`,
waits 300 ms, then sends `NU\nMENU\n` in one piece. The server answered two menus, so a message split in two pieces
and two messages in one piece are both handled.

### 2.3 Answers to the questions

**1. How does your code cut the received bytes into messages? What if a message comes in two pieces, or two messages
in one receive?** `ReadLine` collects bytes until `\n`. If a message arrives in two pieces, the first piece stays in
`_line` and the method calls `Receive` again for the rest. If one `Receive` brings two messages, the method returns
the first one and the rest stays in the buffer (`_pos` remembers where it stopped), so the next call returns the second
message without reading the socket. A line longer than 256 bytes is skipped up to its `\n` and answered with ERROR.

**2. Why does the server answer at once and say later that the order is ready?** Preparation takes seconds. If the
server answered only at the end, the client would not know for all that time whether the order was accepted, what
its number is, or whether the server is still alive. The session thread would also be blocked and could not read the
next command. `ACCEPTED` comes at once, the work is done by a worker, and `READY` is a second message.

## 3 TASK 2 – MANY CLIENTS

### 3.1 Implementation

The server creates one worker per logical processor (16 on this laptop). The workers take orders from a
`BlockingCollection<Order>`; an order waits in the queue while all workers are busy. The check of the stock and the
subtraction happen inside one lock:

```
lock (_lock)
{
    var missing = items.Where(i => i.Value > i.Key.Stock) ...;
    if (missing.Count > 0) { client.Send("REFUSED " + why); ... }
    else
    {
        foreach (var (product, q) in items)
        {
            bool wasOk = product.Stock >= LowStock;
            product.Stock -= q;
            if (wasOk && product.Stock < LowStock) Alert(product);
        }
        var order = new Order(_nextOrder++, client, items);
        _active.Add(order);
        client.Send($"ACCEPTED order={order.Number} time={order.Seconds}s");
        _queue.Add(order);   // after ACCEPTED: READY can never overtake it
    }
}
```

*Listing 3.1 - Shop.PlaceOrder: check and take in the same lock*

To show more clients than workers, the `demo` role opens N connections, holds them at a `Barrier` until all are
connected, and then all of them order at the same moment. The clock starts when the barrier opens.

### 3.2 Results

```
Lab2 server 5050 --stock 100
Lab2 demo 127.0.0.1 5050 20 croissant 1

20 clients will order 'croissant 1' at the same moment
...
summary:
   16 x READY    after   2.0 s
    4 x READY    after   4.0 s
```

*Listing 3.2 - 20 clients, 16 workers: 16 orders are ready after 2 s, the other 4 waited in the queue*

```
Lab2 server 5050 --stock 1
Lab2 demo 127.0.0.1 5050 20 croissant 1

summary:
    1 x READY    after   2.0 s
   19 x REFUSED  after   0.0 s
```

*Listing 3.3 - 20 clients for the last croissant: exactly one gets it*

### 3.3 Answers to the questions

**1. Which data is shared between threads, and how is it protected?**

*Table 3.1 - Shared data and its protection*

| Shared data | Protection |
|---|---|
| stock, list of active orders, order states, provider, next order number | one `lock (_lock)` in `Shop` |
| the order queue | `BlockingCollection<Order>`, thread-safe |
| the outbox of each connection | `BlockingCollection<byte[]>`, one writer thread per connection |
| "was this connection closed" | `Interlocked.Exchange` |
| the cancel signal of an order | `ManualResetEventSlim` |
| the console of the client | `lock (_console)` |

**2. Two clients order the last croissant at the same moment. What could go wrong without protection?**

```
stock = 1
Thread A reads stock: 1, enough
Thread B reads stock: 1, enough
Thread A writes stock = 0, sends ACCEPTED to client A
Thread B writes stock = 0, sends ACCEPTED to client B
Two croissants were sold, but only one existed.
```

In `PlaceOrder` the check and the subtraction are inside the same lock, so B reads the stock only after A has taken
it, and B gets REFUSED. Listing 3.3 shows it with 20 clients.

**3. A worker tells a client READY while that client's thread is reading. What must you take care of?** Reading and
writing at the same time is fine, because TCP is full duplex. The danger is two threads writing at the same time,
because the bytes of their messages could mix. So the worker never touches the socket: it puts `READY` into the
outbox, and the single writer thread of the connection sends it.

**4. Why one worker per CPU core? What would happen with twice as many?** One thread per core is the right size for
work that uses the CPU, because more threads would only take turns on the same cores. Here the workers only wait, so
twice as many workers would prepare twice as many orders at once and the queue would be shorter, at the cost of more
threads and memory. If the preparation were real CPU work, the extra workers would bring almost no gain.

## 4 TASK 3 – THE PROVIDER

### 4.1 Implementation

The first message of the provider is `HELLO provider`. `Shop.TrySetProvider` remembers that session; only one
provider can be connected, and a role cannot be changed later. `DELIVER` from any other session is refused. When an
order takes a product below 5 pieces, `Alert` puts `ALERT` into the outbox of the provider. If no provider is
connected, `TrySetProvider` sends all current alerts as soon as a provider connects.

### 4.2 Results

```
provider:  OK role=provider
provider:  DELIVERED coffee +30 = 50
client:    order tea 16          -> ACCEPTED order=2 time=48s
provider:  ALERT tea is low: 3 left
```

*Listing 4.1 - The provider delivers and receives an alert without asking*

```
11:36:11.549 | 127.0.0.1:57806 | delivery: coffee +30 = 50
11:36:12.612 | 127.0.0.1:57807 | client: order tea 16
11:36:12.613 | shop            | ALERT tea is low: 3 left
11:36:12.613 | 127.0.0.1:57807 | order #2 accepted: tea 16, 48s
```

*Listing 4.2 - Server log of the delivery and the alert*

```
client (no provider online):  order croissant 2  -> croissant=4 left
server log: ALERT croissant is low: 4 left (no provider online, will be sent
            when it connects)
provider connects later:      OK role=provider
                              ALERT croissant is low: 4 left
```

*Listing 4.3 - A provider that connects later still receives the alert*

### 4.3 Answers to the questions

**1. How does your server know which connection is the provider?** By the first message `HELLO provider`. The
`Shop` keeps that session in `_provider`; a second provider gets `ERROR a provider is already connected`. There is
no password, so the server trusts the HELLO.

**2. A delivery and an order change the stock at the same moment. Show that no change is lost.** Both change the
stock inside the same lock, so one runs completely before the other starts. With stock 10, an order of 3 and a
delivery of 20 always end at 27, in either order. Without the lock both could read 10, and the last write would leave
7 or 30.

**3. Which thread sends the alert to the provider, and when?** The session thread of the client whose order took the
stock below 5 notices it in `PlaceOrder`, at that moment, and puts `ALERT` into the provider's outbox. The provider's
writer thread then sends it. If no provider is connected, the provider's own session thread sends the current alerts
in `TrySetProvider` when it connects.

## 5 TASK 4 – WHEN THINGS GO WRONG

### 5.1 Implementation

When a session ends for any reason, its `finally` block calls `Shop.ClientGone`. Under the lock it marks the orders of
that client `Cancelled`, puts the products back into the stock and calls `CancelSignal.Set()`. The worker waits with
`order.CancelSignal.Wait(preparationTime)`, so it wakes up at once and takes the next order. An order that is still in
the queue is skipped when a worker takes it.

```
private void WorkerLoop(int id)
{
    foreach (var order in _queue.GetConsumingEnumerable())
    {
        lock (_lock)
        {
            if (order.State == OrderState.Cancelled) continue;
            order.State = OrderState.Preparing;
        }
        bool cancelled = order.CancelSignal.Wait(TimeSpan.FromSeconds(order.Seconds));
        lock (_lock)
        {
            if (cancelled || order.State == OrderState.Cancelled) continue;
            order.State = OrderState.Ready;
            _active.Remove(order);
            order.Owner.Send($"READY order={order.Number}");
        }
    }
}
```

*Listing 5.1 - A worker stops at once when its order is cancelled (Shop.cs, log lines removed)*

A lost network sends nothing, not even a FIN. The console client sends `PING` every second. After the first PING the
server sets `ReceiveTimeout = 5000`, so 5 s of silence end the session. For clients that never send PING (telnet)
TCP keep-alive is on (10 s idle, then 3 probes 2 s apart).

The console client reads the keyboard key by key on the main thread and receives on a second thread. A lock protects
the console: when a message arrives, the half-typed line is cleared, the message is printed, and the typed text is
written back.

### 5.2 Results

```
11:36:12.613 | 127.0.0.1:57807 | order #2 accepted: tea 16, 48s
11:36:13.637 | 127.0.0.1:57807 | client: QUIT
11:36:13.637 | 127.0.0.1:57807 | orders cancelled, products back in stock: #2 (tea 16)
11:36:13.637 | worker 2        | order #2 stopped, client gone
```

*Listing 5.2 - A client leaves while its order is prepared*

```
11:36:57.922 | 127.0.0.1:51797 | order #2 accepted: coffee 5, 20s
11:37:00.749 | worker 11       | order #2 stopped, client gone
11:37:00.750 | 127.0.0.1:51797 | orders cancelled, products back in stock: #2 (coffee 5)
11:37:00.750 | 127.0.0.1:51797 | client left: connection broken: ConnectionReset
another client: MENU coffee=6 (4s), tea=6 (3s), croissant=4 (2s)
```

*Listing 5.3 - The client process is killed (taskkill /F): the coffee is back in the stock*

```
client:  ACCEPTED order=5 time=6s
client:  PING stopped. The server should drop us in about 5 s.
server:  11:36:22.767 | worker 13       | order #5 stopped, client gone
server:  11:36:22.767 | 127.0.0.1:57810 | orders cancelled, products back ...
server:  11:36:22.767 | 127.0.0.1:57810 | client left: no heartbeat for 5 s,
         network lost
client:  *** the server closed the connection, bye
```

*Listing 5.4 - Lost network simulated with test silent: noticed after 5 s*

```
client:  test long  -> ERROR message too long (max 256 bytes)
client:  test junk  -> ERROR invalid bytes, send UTF-8 text lines
client:  (server process killed)
         *** connection lost, bye
```

*Listing 5.5 - Invalid input, and a server that disappears*

### 5.3 Answers to the questions

**1. How does your server notice that a client has disappeared? What is noticed at once, and what is not?**

- Closed window or `quit`: `Receive` returns 0. Noticed at once.
- Killed process: the operating system closes the socket, `Receive` returns 0 or throws `ConnectionReset`. Noticed at
  once (Listing 5.3).
- Lost network: nothing arrives, so it is not noticed at once. It is noticed by the heartbeat timeout after 5 s
  (Listing 5.4), or by TCP keep-alive for clients without PING.

**2. A client disappears while a worker prepares its order. How does the worker stop, and how do the products get
back?** `ClientGone` marks the order `Cancelled`, adds its products back to the stock and calls
`CancelSignal.Set()`. The worker is waiting in `CancelSignal.Wait(time)`, so it wakes up at once, sees the cancelled
order and takes the next one.

**3. Why must the client receive and read the keyboard at the same time? How does yours do it?** Both calls block.
With one thread, `READY` would stay unseen until the user presses Enter. The console client has a receive thread, a
heartbeat thread and the main keyboard thread, and a console lock that redraws the line being typed.

## 6 CONTROL QUESTIONS

**1. What is the difference between the listening socket and the sockets returned by accept? How many sockets does
the server have with five clients and the provider?** The listening socket only accepts new connections and never
carries data. Each `Accept` returns a new connected socket for one client. Five clients and the provider: 1 listening
socket and 6 connected sockets.

**2. Why is one send not one receive in TCP? How does your protocol deal with it?** TCP is a stream of bytes: it keeps
every byte in order, but not the borders between messages. One send can arrive in pieces, and several sends can
arrive together. Every message ends with `\n`, and `ReadLine` rebuilds the messages.

**3. What does it mean when receive returns 0? And when it fails because the connection was reset?** 0 means that the
other side closed the connection normally (FIN) and will send nothing more. A reset (`ConnectionReset`, RST) means the
connection was broken suddenly, for example because the process was killed. In both cases the session closes the
socket and cancels the orders of the client.

**4. Where is there a producer-consumer pattern?** Orders: the producers are the session threads, the queue is
`_queue`, the consumers are the workers. Outgoing messages: the producers are sessions and workers, the queue is the
outbox of each connection, and the consumer is its writer thread.

**5. What does it cost when a thread waits for a client? What would change with 1000 clients?** A waiting thread uses
no CPU, but it holds its stack (about 1 MB reserved) and kernel resources. This server uses two threads per connection,
so 1000 clients need about 2000 threads: it still works, but wastes memory and scheduling time. The better design for
many clients is asynchronous I/O (`ReceiveAsync` with `await`), which holds no thread while it waits.

**6. Explain step by step a race condition that could happen without the locks.** Stock 10. The order thread reads
10. The delivery thread reads 10. The delivery writes 10 + 20 = 30. The order writes 10 − 3 = 7. The stock is 7 but
should be 27: the delivery was lost. With the lock, the read and the write of each operation happen together.

**7. What identifies one TCP connection? How can five clients on one machine use the same server port?** Four values:
client IP, client port, server IP and server port. The five clients have the same IP and connect to the same server
port, but the operating system gives each one a different client (ephemeral) port, so the five connections are
different.

## CONCLUSIONS

In this laboratory work I built a coffee shop server on the bare `Socket` class, with a console client, a provider and
a demo that starts many clients at once. All four tasks work: the server cuts the byte stream into lines, answers at
once and reports readiness later, serves many clients with a fixed pool of 16 workers and a queue, never sells a
product twice, alerts the provider even when it connects late, and cancels the orders of clients that leave, are
killed or lose the network.

The most important lessons were that TCP gives a stream and not messages, so a framing rule is needed; that a check
and an update of shared data must happen under the same lock; and that only one thread may write on a socket, which
the outbox with a writer thread solves. I also saw that a lost network cannot be noticed immediately, only by a
timeout, because no packet arrives to tell the server. The limit of the design is two threads per connection, which
would not scale to thousands of clients; asynchronous I/O would be the next step.
