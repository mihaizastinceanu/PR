# Laboratory Work 4 – Message Broker over HTTP and gRPC

## AIM OF THE WORK

### Purpose of the work

The purpose of this laboratory work is to build a message broker: a program that sits between the programs that
send messages (publishers) and the programs that receive them (subscribers). Publishers send messages to a topic,
such as `news` or `grades`. The broker gives every message an id and the time, keeps it, and delivers it to every
subscriber of that topic. Publishers and subscribers only know the address of the broker, never each other. The same
broker is offered over two kinds of interface: a REST API with JSON over HTTP, and gRPC.

### Problem statement

- **Part 1 (grades 5–7)** – the broker speaks HTTP: publish with `POST`, subscribe with an answer that stays open,
  and a list of topics. Built on `HttpListener`, without a web framework.
- **Part 2 (grades 8–10)** – the same broker speaks gRPC: a contract in `broker.proto`, a unary call to publish and a
  server stream for every subscriber.
- **Task 1** – publish and deliver: ids that are never repeated, the same order for every subscriber, many clients
  at the same time, and subscribers that disappear.
- **Task 2** – restarts: no accepted message is lost when the broker stops, and the ids continue after a restart.
- **Task 3** – strangers: only publishers with a valid token may publish, and only to their own topics.

Source code: https://github.com/mihaizastinceanu/PR, folder `Lab4`.

## 1 DESIGN OF THE SOLUTION

### 1.1 Hardware and software

*Table 1.1 - Test machine*

| Item | Value |
|---|---|
| CPU | Intel Core i7-10870H @ 2.20 GHz, 8 physical cores / 16 logical processors |
| RAM | 16 GB (15.8 GB usable) |
| OS | Windows 11 Enterprise LTSC 2024, 10.0.26100, x64 |
| Language / runtime | C# 12, .NET SDK 8.0.428, target net8.0, Release build |
| Libraries | `System.Text.Json` (built in); Part 2: `Grpc.AspNetCore` 2.67, `Grpc.Net.Client` 2.67, `Google.Protobuf` 3.29, `Grpc.Tools` 2.68 |
| Network | broker and clients on one computer (localhost) |

### 1.2 Structure

Both brokers use the same core library, `BrokerCore`. Only the way the programs talk is different.

*Table 1.2 - Projects and files*

| Path | What it is |
|---|---|
| `BrokerCore/Broker.cs` | publish, subscribe, list of topics, the queue and the delivery task |
| `BrokerCore/Model.cs` | `Message`, `Topic` (messages, subscribers and a lock), `Subscriber` (mailbox), validation |
| `BrokerCore/Storage.cs` | Task 2: one file per topic, `data/<topic>.json`, written through a temporary file |
| `BrokerCore/Tokens.cs` | Task 3: `tokens.json` – token, publisher name, allowed topics |
| `BrokerCore/Log.cs` | the log on the screen and in `broker.log`, the IP addresses of the computer |
| `Http/HttpBroker` | Part 1 broker: `Program.cs` (HttpListener loop), `HttpApi.cs` (the requests) |
| `Http/HttpPubSub` | Part 1 client: `publish`, `subscribe`, `topics` (HttpClient) |
| `Grpc/broker.proto` | Part 2 contract, shared by the broker and the client |
| `Grpc/GrpcBroker` | Part 2 broker: `Program.cs` (Kestrel, HTTP/2), `BrokerService.cs` (the three calls) |
| `Grpc/GrpcPubSub` | Part 2 client: `publish`, `subscribe`, `topics` (Grpc.Net.Client) |
| `allow_lan.ps1` | run once as administrator so other computers can connect to the broker |

### 1.3 The path of a message

```
publisher --POST / Publish--> lock(topic): id + time, save to disk, enqueue
                                                   |
                                             queue (Channel)
                                                   |
                                             delivery task
                                          /                \
                          mailbox of subscriber 1   mailbox of subscriber 2
                                   |                        |
                       open HTTP answer / gRPC stream of each subscriber
```

`Broker.Publish` takes the lock of the topic, gives the message the next id and the current time (UTC), saves the
topic to disk, puts the message into the queue (`Channel<Message>`) and returns. The publisher gets its answer at
once, without waiting for any subscriber. The delivery task reads the queue in order and drops every message into the
mailbox of every subscriber of the topic. Every open HTTP answer or gRPC stream has its own loop that sends its
mailbox, so a slow or dead subscriber only slows down itself. This is the same idea as the outbox of Lab 2.

```
public Message Publish(string topicName, string sender, string body)
{
    var topic = _topics.GetOrAdd(topicName, n => new Topic(n));
    lock (topic.Lock)
    {
        // the id is taken inside the lock: two publishers never get the same id
        var msg = new Message(topic.LastId + 1, topicName, sender, body,
                              DateTime.UtcNow);
        topic.Messages.Add(msg);
        _storage.Save(topic);         // saved BEFORE the publisher gets 202
        _queue.Writer.TryWrite(msg);  // inside the lock: the queue is in id order
        return msg;
    }
}
```

*Listing 1.1 - Broker.Publish (the rollback on a disk error is not shown)*

```
private async Task DeliverLoop()
{
    await foreach (var msg in _queue.Reader.ReadAllAsync())
    {
        var topic = _topics[msg.Topic];
        lock (topic.Lock)
        {
            foreach (var sub in topic.Subscribers)
            {
                if (msg.Id <= sub.LastQueued) continue;  // already sent by a replay
                sub.Mailbox.Writer.TryWrite(msg);
                sub.LastQueued = msg.Id;
            }
        }
    }
}
```

*Listing 1.2 - The delivery task*

## 2 PART 1 – THE HTTP BROKER

### 2.1 The API

*Table 2.1 - Requests*

| Request | What it does | Answer |
|---|---|---|
| `POST /topics/{topic}/messages` | publishes `{"sender":"teacher","body":"..."}` | `202 Accepted` and the message |
| `GET /topics/{topic}/stream[?after=N]` | subscribes: new messages as they arrive | `200 OK`, an answer that stays open |
| `GET /topics` | the topics, their sizes and subscribers | `200 OK` |

```
POST answer: {"id":17,"topic":"news","sender":"teacher","body":"hello",
              "time":"2026-12-08T09:41:07.512Z"}
GET /topics: [{"topic":"news","size":10,"subscribers":2}]
```

*Listing 2.1 - Example answers*

The stream has `Content-Type: application/x-ndjson` (one JSON message per line) and `Transfer-Encoding: chunked`,
because the answer has no end and so no `Content-Length`. The first line is empty: it makes `HttpListener` send the
headers at once. While no message comes, an empty line is sent every 15 s; it keeps the connection alive and finds
subscribers that are gone. The header `X-Last-Id` gives the last id at the moment of subscribing, and `?after=N` first
sends the stored messages with an id bigger than N.

Every request runs on its own task (`Task.Run`), so many clients are served at the same time. Every error is answered
with a status code and a JSON body `{"error": "..."}`, and is written to the log.

*Table 2.2 - Error codes*

| Code | When |
|---|---|
| 400 Bad Request | bad JSON, missing or empty sender or body, body over 4000 characters, bad topic name, bad `after` |
| 401 Unauthorized + `WWW-Authenticate: Bearer` | no token, or an unknown token |
| 403 Forbidden | a valid token, but a topic it may not publish to, or a sender that is not the owner of the token |
| 404 Not Found | an unknown address |
| 405 Method Not Allowed + `Allow` | a wrong method |
| 413 Content Too Large | a request over 64 KB |
| 415 Unsupported Media Type | a publish without `Content-Type: application/json` |
| 500 Internal Server Error | a bug or a disk error; logged, the broker keeps running |

### 2.2 The client

One program has three modes. The publisher asks for its token and then publishes every typed line. The subscriber
prints every message and, when the broker disappears, tries again every 2 s with `?after=<last id shown>`.

```
HttpPubSub publish   http://localhost:8080 news teacher [token]
HttpPubSub subscribe http://localhost:8080 news
HttpPubSub topics    http://localhost:8080
```

## 3 PART 2 – THE GRPC BROKER

### 3.1 The contract

```
service Broker {
  rpc Publish (PublishRequest) returns (PublishReply);         // unary
  rpc Subscribe (SubscribeRequest) returns (stream Message);   // server streaming
  rpc ListTopics (ListTopicsRequest) returns (ListTopicsReply);
}
message Message {
  int64 id = 1;  string topic = 2;  string sender = 3;  string body = 4;
  google.protobuf.Timestamp time = 5;
}
message PublishRequest { string topic = 1; string sender = 2; string body = 3; }
message PublishReply { int64 id = 1; google.protobuf.Timestamp time = 2; }
message SubscribeRequest { string topic = 1; optional int64 after = 2; }
```

*Listing 3.1 - broker.proto (shortened)*

`Grpc.Tools` generates the C# classes from this file at every build: the base class `Broker.BrokerBase` for the
broker and `Broker.BrokerClient` for the client. The broker runs on Kestrel with HTTP/2 without TLS. Metadata takes
the place of the HTTP headers: the token goes in `authorization: Bearer <token>`, and the broker answers a subscribe
with `last-id`.

```
public override async Task Subscribe(SubscribeRequest request,
    IServerStreamWriter<Message> stream, ServerCallContext context)
{
    ...
    var sub = _broker.Subscribe(topic, client,
                                request.HasAfter ? request.After : null, out long lastId);
    await context.WriteResponseHeadersAsync(
        new Metadata { { "last-id", lastId.ToString() } });
    try
    {
        // ends when the subscriber cancels or disconnects
        await foreach (var m in sub.Mailbox.Reader.ReadAllAsync(context.CancellationToken))
            await stream.WriteAsync(new Message { Id = m.Id, Topic = m.Topic, ... });
    }
    finally { _broker.Unsubscribe(sub); }
}
```

*Listing 3.2 - The Subscribe call (BrokerService.cs, shortened)*

*Table 3.1 - gRPC status codes*

| Status | When |
|---|---|
| `Unauthenticated` | no token, or an unknown token |
| `PermissionDenied` | a topic the token may not publish to, or a sender that is not the owner of the token |
| `InvalidArgument` | a bad topic name, an empty sender or body, a bad `after` |
| `Unavailable` | (client side) the broker is not running; the subscriber tries again every 2 s |
| `DeadlineExceeded` | (client side) no answer within the 10 s limit of publish and list |

## 4 TASK 1 – PUBLISH AND DELIVER

### 4.1 Implementation

- **Producers and consumer:** the requests are the producers, the queue is a `Channel<Message>`, the delivery task
  is the consumer. Each subscriber has its own mailbox, also a `Channel`, with one consumer: its stream loop.
- **Shared data:** `ConcurrentDictionary` for the topics, `lock (topic.Lock)` for the messages and subscribers of a
  topic, `Channel` for the queues.
- **Never the same id:** the id is computed inside the lock of the topic, so two publishers cannot read the same
  `LastId`. The message enters the queue inside the same lock, so the queue holds the messages in id order and every
  subscriber receives them in the same order.
- **A subscriber that is gone:** writing to it fails (HTTP) or its call is cancelled (gRPC). The broker logs it,
  removes it, and the others keep receiving.

### 4.2 Results

Two subscribers of `news` were started, then two publishers (`teacher` and `student`) published five messages each,
at the same time.

```
11:11:47.245 | [::1]:49858 | GET /topics/news/stream    | news | -  | 200 OK, subscribed (last id 0)
11:11:47.245 | [::1]:49859 | GET /topics/news/stream    | news | -  | 200 OK, subscribed (last id 0)
11:11:48.866 | [::1]:49860 | POST /topics/news/messages | news | #1 | 202 Accepted (token of teacher)
11:11:48.868 | [::1]:49861 | POST /topics/news/messages | news | #2 | 202 Accepted (token of student)
11:11:48.869 | [::1]:49859 | deliver                    | news | #1 | ok
11:11:48.869 | [::1]:49858 | deliver                    | news | #1 | ok
11:11:48.870 | [::1]:49859 | deliver                    | news | #2 | ok
11:11:48.870 | [::1]:49858 | deliver                    | news | #2 | ok
...
11:11:51.695 | [::1]:49859 | deliver                    | news | -  | failed: subscriber gone, removed
```

*Listing 4.1 - HTTP broker log: two publishers, two subscribers, one subscriber killed*

```
subscribed to [news] (last id 0), waiting for messages, Ctrl+C to stop
[news] teacher: teacher msg 1   (#1, 11:11:48)
[news] student: student msg 1   (#2, 11:11:48)
[news] teacher: teacher msg 2   (#3, 11:11:48)
[news] student: student msg 2   (#4, 11:11:48)
...
[news] student: student msg 5   (#10, 11:11:48)

ids received by subscriber 1: 1 2 3 4 5 6 7 8 9 10
the outputs of subscriber 1 and subscriber 2 are identical
```

*Listing 4.2 - Subscriber window: ids 1–10, no repeats, the same order in both subscribers*

```
11:42:35.897 | ipv6:[::1]:64842 | Subscribe | news | -  | OK, subscribed (last id 0)
11:42:37.928 | ipv6:[::1]:64845 | Publish   | news | #1 | OK (token of teacher)
11:42:37.937 | ipv6:[::1]:64842 | deliver   | news | #1 | ok
11:42:37.937 | ipv6:[::1]:64843 | deliver   | news | #1 | ok
...
11:42:40.535 | ipv6:[::1]:64843 | deliver   | news | -  | subscriber gone, removed
$ GrpcPubSub topics http://localhost:50061
1 topics
  news                10 messages    2 subscribers
```

*Listing 4.3 - The same test over gRPC*

## 5 TASK 2 – RESTARTS

### 5.1 Implementation

`Storage.Save` writes the whole topic to `data/<topic>.json.tmp`, flushes it to the disk, and then replaces the old
file with `File.Move(temp, path, overwrite: true)`. A rename is one atomic step, so a broker killed at any moment leaves
either the old file or the new one, never half of one. The message is saved before the broker answers 202, so a
message that was accepted is never lost. At start `Storage.LoadAll` reads all files, and since the next id is
`LastId + 1`, the ids continue.

```
using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
{
    JsonSerializer.Serialize(fs, topic.Messages, Json);
    fs.Flush(flushToDisk: true);
}
File.Move(temp, path, overwrite: true);
```

*Listing 5.1 - Storage.Save: temporary file, flush, atomic rename*

Subscribers reconnect by themselves with `after`, so they also receive the messages that were accepted but not yet
delivered when the broker stopped. The publisher does not repeat a failed `POST` by itself, because `POST` is not
idempotent and a repeated request could publish the message twice.

### 5.2 Results

```
broker killed, publisher:  not sent, broker unreachable: No connection could be made
                           because the target machine actively refused it.
subscriber:  broker unreachable: ... An existing connection was forcibly closed ...
             trying again in 2 s ...
broker restarted:  11:11:58.543 | loaded topic 'news': 12 messages, last id 12
subscriber:  subscribed to [news] (last id 12), waiting for messages
publisher:   accepted: #13 at 11:12:02
subscriber:  [news] teacher: after restart   (#13, 11:12:02)
```

*Listing 5.2 - The broker is killed and started again (HTTP); the gRPC broker gave the same result*

```
[
  {
    "id": 1,
    "topic": "news",
    "sender": "teacher",
    "body": "teacher msg 1",
    "time": "2026-12-08T09:11:48.8438808Z"
  },
  ...
]
```

*Listing 5.3 - data/news.json*

## 6 TASK 3 – STRANGERS

### 6.1 Implementation

`tokens.json` holds, for every token, the name of the publisher and its topics (`*` means every topic). The broker
creates it with random 128-bit tokens the first time it starts, and the file is in `.gitignore`, so tokens never go
into git.

*Table 6.1 - Publishers created at the first start*

| Publisher | May publish to |
|---|---|
| `teacher` | `grades`, `news` |
| `student` | `news` |
| `admin` | every topic (`*`) |

The token is read from the header `Authorization: Bearer <token>` (Part 1) or from the metadata `authorization`
(Part 2) and compared in constant time. No token or an unknown token gives 401 / `Unauthenticated`; a topic the token
may not use, or a sender name that is not the owner of the token, gives 403 / `PermissionDenied`. Subscribing needs no
token: only publishing is protected.

### 6.2 Results

```
401 no token:        {"error":"a valid token is needed: Authorization: Bearer <token>"}
403 student->grades: {"error":"student may not publish to grades"}
403 impersonate:     {"error":"this token belongs to student, not to teacher"}
400 bad json:        {"error":"the body is not a JSON object"}
400 no body field:   {"error":"body must have 1-4000 characters"}
415 text/plain:      {"error":"send Content-Type: application/json"}
400 bad topic:       {"error":"bad topic name (1-40 of a-z 0-9 - _)"}
404:                 {"error":"no such address; use /topics, ..."}
405 DELETE /topics:  HTTP/1.1 405 Method Not Allowed, Allow: GET
413 70 KB body:      {"error":"request bigger than 65536 bytes"}
400 ?after=abc:      {"error":"after must be a message id (0 or more)"}
```

*Listing 6.1 - Error answers of the HTTP broker (tested with curl)*

```
GrpcPubSub publish ... news teacher wrongtoken
  Unauthenticated: a valid token is needed: authorization: Bearer <token>
GrpcPubSub publish ... grades student <student token>
  PermissionDenied: student may not publish to grades
GrpcPubSub publish ... news teacher <student token>
  PermissionDenied: this token belongs to student, not to teacher
GrpcPubSub publish ... BAD teacher <teacher token>
  InvalidArgument: bad topic name (1-40 of a-z 0-9 - _)
```

*Listing 6.2 - Error answers of the gRPC broker*

## 7 TWO COMPUTERS

To use the broker from another laptop, both laptops are connected to the same Wi-Fi or phone hotspot. On the broker's
laptop `allow_lan.ps1` is run once as administrator: it allows `HttpListener` to listen on every network card
(`netsh http add urlacl url=http://+:8080/`) and opens the ports 8080 and 50051 in the firewall. When the broker starts
it prints the IP addresses of the computer; the other laptop then uses `http://<that IP>:8080` or `:50051` instead of
`localhost`. Without the script the HTTP broker falls back to `localhost` only and says so.

```
11:11:44.953 | HTTP broker on http://localhost:8090/ only (run allow_lan.ps1 once,
               as admin, for other computers)
11:11:44.978 | this computer's IPs: Wi-Fi 172.18.7.189, vEthernet (Default Switch)
               172.24.0.1
```

*Listing 7.1 - The broker prints where it listens and the addresses to use*

## 8 COMPARISON OF HTTP AND GRPC

*Table 8.1 - The two interfaces of the same broker*

| | Part 1: HTTP + JSON | Part 2: gRPC |
|---|---|---|
| Contract | described in the README, checked by hand in the code | `broker.proto`, classes generated at build time |
| Data format | JSON text, readable with curl and a browser | Protocol Buffers, binary and smaller |
| Transport | HTTP/1.1, one request per connection at a time | HTTP/2, many calls on one connection |
| Subscribe | an answer that never ends, chunked NDJSON | a server stream, a native kind of call |
| Errors | HTTP status codes and a JSON body | gRPC status codes and a detail text |
| Token | `Authorization` header | `authorization` metadata |
| Testing by hand | easy (curl) | needs a gRPC client |

## CONCLUSIONS

In this laboratory work I built a message broker with one core and two interfaces. Publishers send messages to
topics, the broker numbers them, saves them and delivers them through a queue and a delivery task to the mailbox of
every subscriber, and every subscriber receives the messages in the same order. Part 1 offers this as a REST API on
`HttpListener`, with an answer that stays open for every subscriber; Part 2 offers the same with gRPC, a contract in
`broker.proto` and a server stream for every subscriber.

All three tasks work over both interfaces: ids are never repeated, even with two publishers at the same moment; a
subscriber that disappears is removed without disturbing the others; messages survive a restart thanks to the atomic
write of the topic file, and subscribers reconnect by themselves without losing messages; and only publishers with a
valid token can publish, only to their own topics and only under their own name.

I learned that a broker decouples the programs completely, that the order of messages is easiest to guarantee by
numbering and enqueuing them under one lock, and that saving before answering is what makes "accepted" mean "will not
be lost". gRPC made the contract explicit and the streaming natural, while HTTP with JSON was easier to test by hand.
The limits of this broker are that every publish rewrites the whole topic file, that mailboxes have no size limit, and
that tokens travel in clear text, because neither broker uses TLS.
