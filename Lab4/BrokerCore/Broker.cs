using System.Collections.Concurrent;
using System.Threading.Channels;

namespace BrokerCore;

// Task 1: publish -> id + time + save -> queue -> delivery task -> mailbox of every subscriber.
// Producers: the requests (Publish). Consumer: the delivery task.
public sealed class Broker
{
    private readonly ConcurrentDictionary<string, Topic> _topics = new();
    private readonly Channel<Message> _queue = Channel.CreateUnbounded<Message>(new() { SingleReader = true });
    private readonly Storage _storage;

    public string DataFolder => _storage.Folder;

    public Broker(string dataFolder)
    {
        _storage = new Storage(dataFolder);
        // Task 2: after a restart the topics and their ids continue from the disk.
        foreach (var (name, messages) in _storage.LoadAll())
        {
            var t = new Topic(name);
            t.Messages.AddRange(messages);
            _topics[name] = t;
            Log.Info($"loaded topic '{name}': {messages.Count} messages, last id {t.LastId}");
        }
    }

    public void Start() => _ = Task.Run(DeliverLoop);

    // Returns at once; the message is delivered later by the delivery task.
    public Message Publish(string topicName, string sender, string body)
    {
        var topic = _topics.GetOrAdd(topicName, n => new Topic(n));
        lock (topic.Lock)
        {
            // The id is taken inside the lock: two publishers can never get the same id.
            var msg = new Message(topic.LastId + 1, topicName, sender, body, DateTime.UtcNow);
            topic.Messages.Add(msg);
            try
            {
                _storage.Save(topic);   // saved BEFORE the publisher gets 202: an accepted message is never lost
            }
            catch
            {
                topic.Messages.RemoveAt(topic.Messages.Count - 1);
                throw;
            }
            _queue.Writer.TryWrite(msg);   // inside the lock too, so the queue has the ids in order
            return msg;
        }
    }

    // after == null: only new messages. after = N: first the stored messages with id > N, then the new ones.
    public Subscriber Subscribe(string topicName, string client, long? after, out long lastId)
    {
        var topic = _topics.GetOrAdd(topicName, n => new Topic(n));
        var sub = new Subscriber(topicName, client);
        lock (topic.Lock)
        {
            lastId = topic.LastId;
            if (after is long a)
                foreach (var m in topic.Messages.Where(m => m.Id > a))
                    sub.Mailbox.Writer.TryWrite(m);
            sub.LastQueued = lastId;   // messages up to lastId are either replayed or older than the subscription
            topic.Subscribers.Add(sub);
        }
        return sub;
    }

    public void Unsubscribe(Subscriber sub)
    {
        if (_topics.TryGetValue(sub.Topic, out var topic))
            lock (topic.Lock) topic.Subscribers.Remove(sub);
        sub.Mailbox.Writer.TryComplete();
    }

    public List<TopicInfo> ListTopics() =>
        _topics.Values.OrderBy(t => t.Name)
               .Select(t => { lock (t.Lock) return new TopicInfo(t.Name, t.Messages.Count, t.Subscribers.Count); })
               .ToList();

    // The delivery task: takes the messages in order and drops each in the mailbox of every subscriber of its topic.
    private async Task DeliverLoop()
    {
        await foreach (var msg in _queue.Reader.ReadAllAsync())
        {
            var topic = _topics[msg.Topic];
            lock (topic.Lock)
            {
                foreach (var sub in topic.Subscribers)
                {
                    if (msg.Id <= sub.LastQueued) continue;   // already sent to it by a replay (?after=)
                    sub.Mailbox.Writer.TryWrite(msg);
                    sub.LastQueued = msg.Id;
                }
            }
        }
    }
}
