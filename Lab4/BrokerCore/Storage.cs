using System.Text.Json;

namespace BrokerCore;

// Task 2: one file per topic, data/<topic>.json.
// Written to <topic>.json.tmp, flushed to the disk, then renamed over the old file.
// A rename is atomic, so a broker killed at any moment leaves the old file or the new one, never half of one.
public sealed class Storage
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Folder { get; }

    public Storage(string folder)
    {
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Folder);
    }

    public void Save(Topic topic)   // called under topic.Lock
    {
        string path = Path.Combine(Folder, topic.Name + ".json");
        string temp = path + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, topic.Messages, Json);
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    public IEnumerable<(string topic, List<Message> messages)> LoadAll()
    {
        foreach (string file in Directory.GetFiles(Folder, "*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!Rules.IsTopic(name)) continue;
            List<Message>? messages;
            try
            {
                messages = JsonSerializer.Deserialize<List<Message>>(File.ReadAllText(file));
            }
            catch (JsonException e)
            {
                Log.Info($"cannot read {file}: {e.Message}; topic skipped");
                continue;
            }
            yield return (name, messages ?? new List<Message>());
        }
        // A .tmp left by a crash is an unfinished write: the .json next to it is the valid version.
        foreach (string tmp in Directory.GetFiles(Folder, "*.json.tmp"))
            File.Delete(tmp);
    }
}
