# Lab 4 – Message broker: HTTP (Part 1) and gRPC (Part 2) (C# / .NET 8)

Publishers send messages to a **topic** (`news`, `grades`, …). The **broker** gives each message an id (1, 2, 3 …
per topic) and the time, saves it, puts it in a queue, and a delivery task hands it to every **subscriber** of that
topic. Publishers and subscribers only know the broker's address, never each other.

* **Part 1 (grades 5–7):** REST API with JSON over HTTP, on `HttpListener` (no web framework).
* **Part 2 (grades 8–10):** the same broker over gRPC: contract in `broker.proto`, a server stream per subscriber.

Both brokers use the same core (`BrokerCore`); only the transport differs.

```
 publisher ──POST / Publish──►┌─────────────────── broker ───────────────────┐
                              │ lock(topic): id + time, save to disk, enqueue │
 publisher ──POST / Publish──►│                    │                          │
                              │              queue (Channel)                  │
                              │                    ▼                          │
                              │   delivery task ──► mailbox of each subscriber│
                              └───────────┬─────────────────┬────────────────┘
                                          ▼                 ▼
                                     subscriber        subscriber   (open HTTP answer / gRPC stream)
```

## Folders

| path | what |
|---|---|
| `BrokerCore/Broker.cs` | publish, subscribe, list, the queue and the delivery task |
| `BrokerCore/Model.cs` | `Message`, `Topic` (messages + subscribers + lock), `Subscriber` (mailbox), validation rules |
| `BrokerCore/Storage.cs` | Task 2: `data/<topic>.json`, written through a temporary file + atomic rename |
| `BrokerCore/Tokens.cs` | Task 3: `tokens.json` – token → publisher name → allowed topics |
| `BrokerCore/Log.cs` | log on screen + `broker.log`, this computer's IPs |
| `Http/HttpBroker` | Part 1 broker: `Program.cs` (HttpListener loop), `HttpApi.cs` (the requests) |
| `Http/HttpPubSub` | Part 1 client: `publish`, `subscribe`, `topics` (HttpClient) |
| `Grpc/broker.proto` | Part 2 contract, shared by broker and client |
| `Grpc/GrpcBroker` | Part 2 broker: `Program.cs` (Kestrel, HTTP/2), `BrokerService.cs` (the 3 calls) |
| `Grpc/GrpcPubSub` | Part 2 client: `publish`, `subscribe`, `topics` (Grpc.Net.Client) |
| `allow_lan.ps1` | once, as admin, on the broker's laptop: URL ACL + firewall for other computers |

## Build

```
dotnet build PR.sln -c Release
```

NuGet packages (Part 2 only): `Grpc.AspNetCore` (broker), `Grpc.Net.Client` + `Google.Protobuf` + `Grpc.Tools`
(client). `Grpc.Tools` generates the C# classes from `broker.proto` at every build. JSON uses the built-in
`System.Text.Json`.

## Run – Part 1 (HTTP, port 8080)

Start the broker **from the folder where its data should live** (it keeps `data/`, `tokens.json`, `broker.log` in the
current folder):

```
# terminal 1 – broker
cd Lab4\Http\HttpBroker
bin\Release\net8.0\HttpBroker.exe 8080

# terminal 2, 3 – subscribers   (HttpPubSub = Lab4\Http\HttpPubSub\bin\Release\net8.0\HttpPubSub.exe)
HttpPubSub subscribe http://localhost:8080 news
HttpPubSub subscribe http://localhost:8080 grades

# terminal 4 – publisher: asks for the token, then every typed line is published
HttpPubSub publish http://localhost:8080 news teacher
HttpPubSub topics  http://localhost:8080
```

At the first start the broker creates `tokens.json` with random tokens (not in git):

| publisher | may publish to |
|---|---|
| `teacher` | `grades`, `news` |
| `student` | `news` |
| `admin` | every topic (`*`) |

With curl:

```
curl http://localhost:8080/topics
curl -N http://localhost:8080/topics/news/stream
curl -i -X POST http://localhost:8080/topics/news/messages -H "Authorization: Bearer <token>" \
     -H "Content-Type: application/json" -d "{\"sender\":\"teacher\",\"body\":\"hello\"}"
```

## Run – Part 2 (gRPC, port 50051)

```
cd Lab4\Grpc\GrpcBroker
bin\Release\net8.0\GrpcBroker.exe 50051

GrpcPubSub subscribe http://localhost:50051 news
GrpcPubSub publish   http://localhost:50051 news teacher
GrpcPubSub topics    http://localhost:50051
```

## Two laptops

1. Same Wi-Fi or phone hotspot.
2. On the broker's laptop, once: `powershell -ExecutionPolicy Bypass -File Lab4\allow_lan.ps1` (asks for admin).
   Without it the HTTP broker says `on http://localhost:8080/ only`.
3. Start the broker; it prints `this computer's IPs: Wi-Fi 192.168.x.y, …`. Use the Wi-Fi one.
4. On the other laptop: `http://192.168.x.y:8080` (or `:50051`) instead of `localhost`.

Demo for Task 1: two subscribers of `news` (one per laptop) and two publishers on `news` at the same time
(`teacher` and `student`). Every message gets a different id and both subscribers show all of them in the same order.

## Part 1 – the HTTP API

| request | what it does | answer |
|---|---|---|
| `POST /topics/{topic}/messages` | publish `{"sender":"teacher","body":"…"}` | `202 Accepted` + the message |
| `GET /topics/{topic}/stream[?after=N]` | subscribe: new messages as they arrive | `200 OK`, answer stays open |
| `GET /topics` | topics with size and subscriber count | `200 OK` |

```
POST answer: {"id":17,"topic":"news","sender":"teacher","body":"hello","time":"2026-12-08T09:41:07.512Z"}
GET /topics: [{"topic":"news","size":17,"subscribers":2}]
```

**The stream:** `Content-Type: application/x-ndjson` (one JSON message per line), `Transfer-Encoding: chunked`
(the answer has no end, so no `Content-Length`). The first line is empty – it pushes the headers out at once. While no
message comes, an empty line is sent every 15 s: it keeps proxies / NAT from closing the connection and finds dead
subscribers. Clients skip empty lines.

**Reconnect without losses:** header `X-Last-Id` = last id at subscribe time; `?after=N` first sends the stored
messages with id > N. The subscriber reconnects every 2 s with `?after=<last id shown>`.

**Errors** (each is logged, the broker keeps running):

| code | when |
|---|---|
| 400 Bad Request | bad JSON, missing/empty sender or body, body > 4000 chars, bad topic name (1–40 of `a-z 0-9 - _`), bad `after` |
| 401 Unauthorized + `WWW-Authenticate: Bearer` | no token / unknown token |
| 403 Forbidden | good token but not allowed for this topic, or `sender` is not the token's owner |
| 404 Not Found / 405 Method Not Allowed + `Allow` | unknown address / wrong method |
| 413 Content Too Large | request over 64 KB |
| 415 Unsupported Media Type | publish without `Content-Type: application/json` |
| 500 Internal Server Error | bug or disk error – logged, broker keeps running |

## Part 2 – the gRPC contract

`broker.proto`: `Publish` (unary), `Subscribe` (server streaming: one request, a stream that stays open), `ListTopics`
(unary). Messages: `PublishRequest {topic, sender, body}`, `PublishReply {id, time}`, `SubscribeRequest {topic,
optional after}`, `Message {id, topic, sender, body, time}`, `ListTopicsReply {repeated TopicInfo}`. Metadata replaces
headers: the token goes in `authorization: Bearer <token>`, the broker answers a subscribe with `last-id`.

| status | when |
|---|---|
| `Unauthenticated` | no token / unknown token |
| `PermissionDenied` | topic not allowed, or sender is not the token's owner |
| `InvalidArgument` | bad topic name, empty sender/body, bad `after` |
| `Unavailable` | (client side) broker not running – subscriber retries every 2 s |
| `DeadlineExceeded` | (client side) no answer within 10 s (publish / list) |

## How each task is done

**Task 1 – publish and deliver.**
* `Broker.Publish` locks the topic, gives the next id and the time (UTC), saves, writes the message into the queue
  (`Channel<Message>`) and returns at once: the publisher gets 202 without waiting for any subscriber.
* `Broker.DeliverLoop` is the delivery task: it reads the queue in order and drops each message into the **mailbox**
  (`Channel`) of every subscriber of the topic. Each open HTTP answer / gRPC stream has its own loop that sends its
  mailbox. A slow or dead subscriber only blocks itself (the outbox idea from Lab 2).
* Producer–consumer: the requests are the producers, the delivery task is the consumer.
* Many clients at once: each HTTP request runs on its own task (`Task.Run`), Kestrel does the same for gRPC.
  Shared data: `ConcurrentDictionary` for topics, `lock (topic.Lock)` for a topic's messages and subscribers,
  `Channel` for the queues.
* **Never the same id:** the id is computed inside the topic lock, so two publishers can't read the same `LastId`.
  The message enters the queue inside the same lock, so the queue is in id order – all subscribers see the same order.
* **A subscriber that is gone:** writing to it fails (HTTP) or its call is cancelled (gRPC); the broker logs it,
  removes it, and the others keep getting messages.

**Task 2 – restarts.**
* `Storage.Save` writes the whole topic to `data/<topic>.json.tmp`, flushes it to disk, then `File.Move(tmp, path,
  overwrite)`. The rename is atomic: a broker killed at any moment leaves the old or the new file, never half of one.
* The message is saved **before** the broker answers 202 – an accepted message is never lost.
* At start `Storage.LoadAll` reads every file; the next id is `LastId + 1`, so ids continue.
* Subscribers reconnect by themselves with `after`, so they also get messages accepted but not yet delivered when the
  broker died. A publisher does **not** resend automatically: POST is not idempotent, a resend could publish twice.

**Task 3 – strangers.**
* `tokens.json`: for each token the publisher's name and its topics. Read from `Authorization: Bearer <token>`
  (Part 1) or metadata `authorization` (Part 2). Tokens are compared in constant time.
* No / unknown token → 401 + `WWW-Authenticate: Bearer` / `Unauthenticated`. Topic not allowed → 403 /
  `PermissionDenied`. A token can only publish under its own name.
* `tokens.json` is in `.gitignore` – tokens never go into git. Each broker generates its own at the first start.
* Subscribing needs no token; only publishing is protected.

## Log

One line per request and per delivery: time | client | what | topic | message id | result. Screen + `broker.log`:

```
11:09:26.624 | [::1]:56840            | GET /topics/news/stream      | news       | -     | 200 OK, subscribed (last id 0)
11:09:26.627 | [::1]:56842            | POST /topics/news/messages   | news       | #5    | 202 Accepted (token of teacher)
11:09:26.627 | [::1]:56840            | deliver                      | news       | #5    | ok
11:11:51.695 | [::1]:49859            | deliver                      | news       | -     | failed: subscriber gone, removed
11:12:30.120 | [::1]:52132            | POST /topics/grades/messages | grades     | -     | 403 Forbidden: student may not publish to grades
```

## Tested (localhost)

* 2 subscribers of `news`, `teacher` and `student` publishing 5 messages each at the same time → ids 1…10, no duplicates,
  both subscribers identical, same order (HTTP and gRPC).
* All error codes of the tables above.
* Killed subscriber → logged and removed; the other one keeps receiving.
* Broker killed and restarted → `loaded topic 'news': 12 messages, last id 12`; the running subscriber reconnects by
  itself and the next message gets id 13.

## Limits

* Each publish rewrites the whole topic file – fine for thousands of messages; a real broker appends to a log.
* Mailboxes are unbounded: a subscriber that never reads but stays connected makes its mailbox grow.
* HTTP / HTTP/2 without TLS: tokens travel in clear text; a real deployment uses HTTPS.
* A politely closed HTTP subscriber is noticed at the second write after it left (the first lands in the TCP buffer).
