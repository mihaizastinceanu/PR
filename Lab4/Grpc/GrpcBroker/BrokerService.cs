using BrokerCore;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Lab4.Contract;
using Message = Lab4.Contract.Message;

namespace GrpcBroker;

// The 3 calls of broker.proto, on top of the same BrokerCore as the HTTP broker.
public sealed class BrokerService : Lab4.Contract.Broker.BrokerBase
{
    private readonly BrokerCore.Broker _broker;
    private readonly Tokens _tokens;

    public BrokerService(BrokerCore.Broker broker, Tokens tokens)
    {
        _broker = broker;
        _tokens = tokens;
    }

    public override Task<PublishReply> Publish(PublishRequest request, ServerCallContext context)
    {
        string client = context.Peer;
        string topic = request.Topic;

        var publisher = _tokens.FromHeader(context.RequestHeaders.GetValue("authorization"));
        if (publisher == null)
            throw Fail(client, "Publish", topic, StatusCode.Unauthenticated, "a valid token is needed: authorization: Bearer <token>");

        string? problem = Rules.CheckPublish(topic, request.Sender, request.Body);
        if (problem != null)
            throw Fail(client, "Publish", topic, StatusCode.InvalidArgument, problem);
        if (!publisher.MayPublishTo(topic))
            throw Fail(client, "Publish", topic, StatusCode.PermissionDenied, $"{publisher.Name} may not publish to {topic}");
        if (request.Sender != publisher.Name)
            throw Fail(client, "Publish", topic, StatusCode.PermissionDenied, $"this token belongs to {publisher.Name}, not to {request.Sender}");

        var msg = _broker.Publish(topic, request.Sender, request.Body);
        Log.Request(client, "Publish", topic, "#" + msg.Id, $"OK (token of {publisher.Name})");
        return Task.FromResult(new PublishReply { Id = msg.Id, Time = Timestamp.FromDateTime(msg.Time) });
    }

    public override async Task Subscribe(SubscribeRequest request, IServerStreamWriter<Message> stream, ServerCallContext context)
    {
        string client = context.Peer;
        string topic = request.Topic;
        if (!Rules.IsTopic(topic))
            throw Fail(client, "Subscribe", topic, StatusCode.InvalidArgument, "bad topic name (1-40 of a-z 0-9 - _)");
        if (request.HasAfter && request.After < 0)
            throw Fail(client, "Subscribe", topic, StatusCode.InvalidArgument, "after must be 0 or more");

        var sub = _broker.Subscribe(topic, client, request.HasAfter ? request.After : null, out long lastId);
        await context.WriteResponseHeadersAsync(new Metadata { { "last-id", lastId.ToString() } });
        Log.Request(client, "Subscribe", topic, "-", $"OK, subscribed (last id {lastId}{(request.HasAfter ? $", replay after {request.After}" : "")})");

        try
        {
            // Ends when the subscriber cancels its call or disconnects (context.CancellationToken).
            await foreach (var m in sub.Mailbox.Reader.ReadAllAsync(context.CancellationToken))
            {
                await stream.WriteAsync(new Message
                {
                    Id = m.Id, Topic = m.Topic, Sender = m.Sender, Body = m.Body, Time = Timestamp.FromDateTime(m.Time),
                });
                Log.Request(client, "deliver", topic, "#" + m.Id, "ok");
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidOperationException)
        {
            Log.Request(client, "deliver", topic, "-", "subscriber gone, removed");
        }
        finally
        {
            _broker.Unsubscribe(sub);
        }
    }

    public override Task<ListTopicsReply> ListTopics(ListTopicsRequest request, ServerCallContext context)
    {
        var reply = new ListTopicsReply();
        foreach (var t in _broker.ListTopics())
            reply.Topics.Add(new Lab4.Contract.TopicInfo { Topic = t.Topic, Size = t.Size, Subscribers = t.Subscribers });
        Log.Request(context.Peer, "ListTopics", "-", "-", "OK");
        return Task.FromResult(reply);
    }

    private static RpcException Fail(string client, string call, string topic, StatusCode code, string why)
    {
        Log.Request(client, call, topic, "-", $"{code}: {why}");
        return new RpcException(new Status(code, why));
    }
}
