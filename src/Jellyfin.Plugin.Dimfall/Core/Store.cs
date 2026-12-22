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

    // Where the last pairing went, kept after disconnecting.
    public string? LastUrl { get; init; }

    public double ClockSkewSeconds { get; init; }

    public string? Problem { get; init; }
}

public sealed record Queued(string Id, string UserId, DateTimeOffset At, string Json);

// The state and the queue in the plugin's data folder. Every file is written whole under another
// name and then renamed, so a crash leaves the old file or the new one. Events are written by a
// background writer, a batch to a file, one event to a line. A folder we cannot use never stops
// Jellyfin: we then keep everything in memory and say so.
public sealed class Store : IDisposable
{
    public const int MaxEvents = 10_000;

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    // How long the writer gathers events, and how long it waits after a failed write.
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Again = TimeSpan.FromSeconds(5);

    // _disk is taken before _lock, never the other way round. Adding an event and reading need only
    // _lock, so Jellyfin's event handlers never wait for the disk.
    private readonly object _disk = new();
    private readonly object _lock = new();
    private readonly TimeProvider _clock;
    private readonly Action<Exception>? _report;
    private readonly string _stateFile;
    private readonly string _queueDir;
    private readonly SortedDictionary<string, Queued> _queue = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _files = [];
    private readonly Dictionary<string, string> _fileOf = [];
    private readonly HashSet<string> _unwritten = [];
    private readonly Timer _writer;
    private State _state = new();
    private bool _failing;
    private bool _reported;
    private bool _closed;

    public Store(string folder, TimeProvider clock, Action<Exception>? report = null)
    {
        Folder = folder;
        _clock = clock;
        _report = report;
        _stateFile = Path.Combine(folder, "state.json");
        _queueDir = Path.Combine(folder, "queue");
        _writer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            Directory.CreateDirectory(_queueDir);
            var probe = Path.Combine(_queueDir, "probe.tmp");
            Write(probe, string.Empty);
            File.Delete(probe);
            Load();
        }
        catch (Exception e) when (IsDiskTrouble(e))
        {
            // Nothing on disk is touched from here on, so what is there stays as it is.
            Unusable = true;
            _state = new State();
            _queue.Clear();
            _files.Clear();
            _fileOf.Clear();
            Report(e);
        }
    }

    public string Folder { get; }

    // The folder could not be used at the start: nothing is kept over a restart.
    public bool Unusable { get; }

    // A file could not be written or removed, the last time we tried.
    public bool Failing => Unusable || _failing;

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
        lock (_disk)
        {
            var before = State;
            var next = change(before);
            if (next != before)
            {
                lock (_lock)
                {
                    _state = next;
                }

                Disk(() => Write(_stateFile, JsonSerializer.Serialize(next, Wire.Json)));
            }

            return next;
        }
    }

    // In the queue at once, on disk within a second.
    public void Add(string json)
    {
        var queued = Parse(json) ?? throw new ArgumentException("Not an event", nameof(json));
        bool closed;
        lock (_lock)
        {
            _queue[queued.Id] = queued;
            if (Unusable)
            {
                return;
            }

            _unwritten.Add(queued.Id);
            closed = _closed;
            if (!closed && _unwritten.Count == 1)
            {
                _writer.Change(Gather, Timeout.InfiniteTimeSpan);
            }
        }

        if (closed)
        {
            Flush();
        }
    }

    // Writes what waits to be written, and drops what is too old or too much.
    public void Flush()
    {
        lock (_disk)
        {
            Trim();
            List<Queued> batch;
            lock (_lock)
            {
                batch = [.. _unwritten.Order(StringComparer.Ordinal).Select(id => _queue[id])];
            }

            if (batch.Count == 0)
            {
                return;
            }

            var file = Path.Combine(_queueDir, Guid.CreateVersion7() + ".json");
            var written = Disk(() => Write(file, Lines(batch)));
            lock (_lock)
            {
                if (written)
                {
                    _files[file] = [.. batch.Select(q => q.Id)];
                    batch.ForEach(q => _fileOf[q.Id] = file);
                    _unwritten.ExceptWith(batch.Select(q => q.Id));
                }

                if (_unwritten.Count > 0 && !_closed)
                {
                    _writer.Change(written ? Gather : Again, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    // The oldest events first.
    public IReadOnlyList<Queued> Take(int count)
    {
        lock (_disk)
        {
            Trim();
            lock (_lock)
            {
                return [.. _queue.Values.Take(count)];
            }
        }
    }

    public void Remove(IEnumerable<string> ids)
    {
        lock (_disk)
        {
            var changed = new HashSet<string>();
            lock (_lock)
            {
                foreach (var id in ids.ToList())
                {
                    _queue.Remove(id);
                    _unwritten.Remove(id);
                    if (_fileOf.Remove(id, out var file))
                    {
                        _files[file].Remove(id);
                        changed.Add(file);
                    }
                }
            }

            foreach (var file in changed)
            {
                List<Queued> left;
                lock (_lock)
                {
                    left = [.. _files[file].Order(StringComparer.Ordinal).Select(id => _queue[id])];
                    if (left.Count == 0)
                    {
                        _files.Remove(file);
                    }
                }

                Disk(() =>
                {
                    if (left.Count == 0)
                    {
                        File.Delete(file);
                    }
                    else
                    {
                        Write(file, Lines(left));
                    }
                });
            }
        }
    }

    public void Clear()
    {
        lock (_disk)
        {
            List<string> all;
            lock (_lock)
            {
                all = [.. _queue.Keys];
            }

            Remove(all);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
        }

        _writer.Dispose();
        Flush();
    }

    private static string Lines(IEnumerable<Queued> events) => string.Join('\n', events.Select(q => q.Json));

    private static bool IsDiskTrouble(Exception e) => e is IOException or UnauthorizedAccessException;

    private bool Disk(Action action)
    {
        if (Unusable)
        {
            return false;
        }

        try
        {
            action();
            _failing = false;
            return true;
        }
        catch (Exception e) when (IsDiskTrouble(e))
        {
            _failing = true;
            Report(e);
            return false;
        }
    }

    // Once: a full disk would otherwise fill the log as well.
    private void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _report?.Invoke(e);
        }
    }

    private void Trim()
    {
        List<string> drop;
        lock (_lock)
        {
            var oldest = _clock.GetUtcNow() - MaxAge;
            drop = [.. _queue.Values.Where(q => q.At < oldest).Select(q => q.Id)];
            // UUIDv7 sorts by time, so the first ones are the oldest.
            var tooMany = _queue.Count - drop.Count - MaxEvents;
            if (tooMany > 0)
            {
                drop.AddRange(_queue.Keys.Except(drop).Take(tooMany).ToList());
            }
        }

        if (drop.Count > 0)
        {
            Remove(drop);
        }
    }

    private void Load()
    {
        if (File.Exists(_stateFile))
        {
            var text = File.ReadAllText(_stateFile);
            try
            {
                _state = JsonSerializer.Deserialize<State>(text, Wire.Json) ?? new State();
            }
            catch (JsonException)
            {
                // Damaged: start unpaired.
            }
        }

        foreach (var file in Directory.EnumerateFiles(_queueDir))
        {
            var events = file.EndsWith(".json", StringComparison.Ordinal)
                ? File.ReadAllText(file).Split('\n').Select(Parse).OfType<Queued>().ToList()
                : [];
            if (events.Count == 0)
            {
                // Half written or damaged.
                File.Delete(file);
                continue;
            }

            _files[file] = [.. events.Select(q => q.Id)];
            foreach (var queued in events)
            {
                _queue[queued.Id] = queued;
                _fileOf[queued.Id] = file;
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
