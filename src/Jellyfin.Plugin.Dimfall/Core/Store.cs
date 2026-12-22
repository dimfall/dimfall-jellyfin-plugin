using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.Dimfall.Core;

// What the plugin remembers about Dimfall. Kept out of the plugin configuration, which Jellyfin
// shows to every admin.
public sealed record State
{
    public string? Url { get; init; }

    public string? Key { get; init; }

    public string? Name { get; init; }

    public IReadOnlyList<string> Users { get; init; } = [];

    // Dimfall answered 401: the key is dead.
    public bool Revoked { get; init; }

    // Dimfall wants a newer plugin.
    public bool TooOld { get; init; }

    public DateTimeOffset? LastSentAt { get; init; }

    public double ClockSkewSeconds { get; init; }

    public string? Problem { get; init; }
}

public sealed record Queued(string Id, string UserId, DateTimeOffset At, string Json);

// The state and the queue in the plugin's data folder. Every file is written whole under another
// name and then renamed, so a crash leaves the old file or the new one.
public sealed class Store
{
    public const int MaxEvents = 10_000;

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly object _lock = new();
    private readonly TimeProvider _clock;
    private readonly string _stateFile;
    private readonly string _queueDir;
    private readonly SortedDictionary<string, Queued> _queue = new(StringComparer.Ordinal);
    private State _state = new();

    public Store(string folder, TimeProvider clock)
    {
        _clock = clock;
        _stateFile = Path.Combine(folder, "state.json");
        _queueDir = Path.Combine(folder, "queue");
        Directory.CreateDirectory(_queueDir);
        Load();
    }

    public State State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _queue.Count;
            }
        }
    }

    public State Update(Func<State, State> change)
    {
        lock (_lock)
        {
            var next = change(_state);
            if (next != _state)
            {
                Write(_stateFile, JsonSerializer.Serialize(next, Wire.Json));
                _state = next;
            }

            return next;
        }
    }

    public void Add(string json)
    {
        lock (_lock)
        {
            var queued = Parse(json) ?? throw new ArgumentException("Not an event", nameof(json));
            Write(FileOf(queued.Id), json);
            _queue[queued.Id] = queued;
            Trim();
        }
    }

    // The oldest events first.
    public IReadOnlyList<Queued> Take(int count)
    {
        lock (_lock)
        {
            Trim();
            return [.. _queue.Values.Take(count)];
        }
    }

    public void Remove(IEnumerable<string> ids)
    {
        lock (_lock)
        {
            foreach (var id in ids)
            {
                if (_queue.Remove(id))
                {
                    File.Delete(FileOf(id));
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            Remove([.. _queue.Keys]);
        }
    }

    private string FileOf(string id) => Path.Combine(_queueDir, id + ".json");

    private void Trim()
    {
        var oldest = _clock.GetUtcNow() - MaxAge;
        var drop = _queue.Values.Where(q => q.At < oldest).Select(q => q.Id).ToList();
        Remove(drop);
        // UUIDv7 sorts by time, so the first ones are the oldest.
        Remove(_queue.Keys.Take(Math.Max(0, _queue.Count - MaxEvents)).ToList());
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_stateFile))
            {
                _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_stateFile), Wire.Json) ?? new State();
            }
        }
        catch (JsonException)
        {
            // Unreadable: start unpaired.
        }

        foreach (var file in Directory.EnumerateFiles(_queueDir))
        {
            var queued = file.EndsWith(".json", StringComparison.Ordinal) ? Parse(File.ReadAllText(file)) : null;
            if (queued is null)
            {
                // Half written or damaged.
                File.Delete(file);
            }
            else
            {
                _queue[queued.Id] = queued;
            }
        }

        Trim();
    }

    private static Queued? Parse(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            var id = (string?)node?["id"];
            var user = (string?)node?["userId"];
            return Guid.TryParse(id, out _) && user is not null && node?["at"] is { } at
                ? new Queued(id!, user, at.GetValue<DateTimeOffset>(), json)
                : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static void Write(string path, string content)
    {
        var temp = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temp, options))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }
}
