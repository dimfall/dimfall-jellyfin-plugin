using System.Security.Cryptography;
using System.Text;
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

// One event waiting to be sent. For marks which Dimfall it was made for.
public sealed record Queued(string Id, string UserId, string Json, string For = "");

// The state and the queue in the plugin's data folder. Every file is written whole under another
// name and then renamed, so a crash leaves the old file or the new one. Events are written by a
// background writer, a batch to a file, one event to a line. A folder we cannot use never stops
// Jellyfin: we then keep everything in memory and say so.
public sealed class Store : IDisposable
{
    public const int MaxEvents = 10_000;

    // How long the writer gathers events, and how long it waits after a failed write.
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(5);

    // _disk is taken before _lock, never the other way round. Adding an event and reading need only
    // _lock, so Jellyfin's event handlers never wait for the disk.
    private readonly object _disk = new();
    private readonly object _lock = new();
    private readonly TimeProvider _clock;
    private readonly Action<Exception>? _report;
    private readonly Action<Stream, byte[]> _writeBytes;
    private readonly string _stateFile;
    private readonly string _queueDir;

    // Every event that waits, oldest ID first.
    private readonly SortedDictionary<string, Queued> _queue = new(StringComparer.Ordinal);

    // Which events each file on disk holds, so that removing some rewrites only that file.
    private readonly Dictionary<string, HashSet<string>> _files = [];

    // The same the other way round: the file an event is in.
    private readonly Dictionary<string, string> _fileOf = [];

    // Events that are in memory only, waiting for the writer.
    private readonly HashSet<string> _unwritten = [];

    // The file name a failed batch keeps for its next try, per Dimfall.
    private readonly Dictionary<string, string> _retryFile = [];

    private readonly ITimer _writer;
    private State _state = new();
    private bool _stateUnsaved;

    // The last save of the state failed. A save that is only under way is not trouble.
    private bool _stateFailed;
    private bool _failing;
    private bool _reported;
    private bool _closed;

    // Removes the data folder when the plugin is uninstalled: the keys first, then the rest, with a
    // second try. False when something is left. delete removes a folder; tests use it to fail.
    public static bool Erase(string folder, Action<string>? delete = null)
    {
        delete ??= path => Directory.Delete(path, recursive: true);
        Try(() => File.Delete(Path.Combine(folder, "state.json")));
        for (var attempt = 0; attempt < 2 && Directory.Exists(folder); attempt++)
        {
            Try(() => delete(folder));
        }

        return !Directory.Exists(folder);

        static void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // What is left shows in the result.
            }
        }
    }

    // Loads what is on disk. The last argument writes a file's bytes; tests use it to fail.
    public Store(string folder, TimeProvider clock, Action<Exception>? report = null, Action<Stream, byte[]>? writeBytes = null)
    {
        Folder = folder;
        _clock = clock;
        _report = report;
        _writeBytes = writeBytes ?? ((stream, bytes) => stream.Write(bytes));
        _stateFile = Path.Combine(folder, "state.json");
        _queueDir = Path.Combine(folder, "queue");
        _writer = clock.CreateTimer(_ => WriteInBackground(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        try
        {
            Directory.CreateDirectory(_queueDir);
            var probe = Path.Combine(_queueDir, "probe.tmp");
            Write(probe, string.Empty);
            File.Delete(probe);
            Load();
        }
        catch (Exception e)
        {
            // Whatever went wrong, Jellyfin has to start. Nothing on disk is touched from here on,
            // so what is there stays as it is.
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

    // Something on disk is not as it should be: the last write failed, or the state is not saved.
    public bool Failing => Unusable || _failing || _stateFailed;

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

    // Changes the state at once and saves it. A save that fails is tried again by the writer.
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

                _stateUnsaved = true;
                if (!SaveState())
                {
                    Schedule(RetryAfterFailure);
                }
            }

            return next;
        }
    }

    // Puts an event in the queue at once; the writer has it on disk within a second. It is marked
    // for the Dimfall that is paired now. After Dispose it is written straight away.
    public void Add(string json)
    {
        var parsed = Parse(json) ?? throw new ArgumentException("Not an event", nameof(json));
        bool closed;
        lock (_lock)
        {
            _queue[parsed.Id] = parsed with { For = Tag(_state.Url) };
            if (Unusable)
            {
                return;
            }

            _unwritten.Add(parsed.Id);
            closed = _closed;
            if (_unwritten.Count == 1)
            {
                Schedule(Gather);
            }
        }

        if (closed)
        {
            Flush();
        }
    }

    // Writes what still waits for the disk, and drops what is too old or too much.
    public void Flush()
    {
        lock (_disk)
        {
            Trim();
            var saved = SaveState();
            List<Queued> waiting;
            lock (_lock)
            {
                waiting = [.. _unwritten.Order(StringComparer.Ordinal).Select(id => _queue[id])];
            }

            foreach (var batch in waiting.GroupBy(q => q.For))
            {
                saved &= WriteBatch(batch.Key, [.. batch]);
            }

            lock (_lock)
            {
                if (_unwritten.Count > 0 || _stateUnsaved)
                {
                    Schedule(saved ? Gather : RetryAfterFailure);
                }
            }
        }
    }

    // The first events in the order of their IDs, which is the order they were made in (two of the
    // same millisecond in no set order). Events made for another Dimfall are dropped here.
    public IReadOnlyList<Queued> Take(int count)
    {
        lock (_disk)
        {
            Trim();
            List<string> others;
            lock (_lock)
            {
                var current = Tag(_state.Url);
                others = [.. _queue.Values.Where(q => q.For != current).Select(q => q.Id)];
            }

            Remove(others);
            lock (_lock)
            {
                return [.. _queue.Values.Take(count)];
            }
        }
    }

    // Takes events out of the queue and rewrites or deletes the files that held them.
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

                TryDisk(() =>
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

    // Stops the writer and writes what still waits.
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
        WriteInBackground();
    }

    // The URL as a short name that fits in a file name.
    private static string Tag(string? url) =>
        url is null ? "none" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..12];

    private static string Lines(IEnumerable<Queued> events) => string.Join('\n', events.Select(q => q.Json));

    // One line of a queue file, or null when it is damaged.
    private static Queued? Parse(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            var id = (string?)node?["id"];
            var user = (string?)node?["userId"];
            return Guid.TryParse(id, out _) && user is not null && node?["at"] is { } at
                && at.GetValue<DateTimeOffset>() != default
                ? new Queued(id!, user, json)
                : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            // ArgumentException: the same property twice.
            return null;
        }
    }

    // The writer's turn. Nothing may escape: on a timer's thread it would end Jellyfin.
    private void WriteInBackground()
    {
        try
        {
            Flush();
        }
        catch (Exception e)
        {
            Report(e);
            Schedule(RetryAfterFailure);
        }
    }

    private void Schedule(TimeSpan wait)
    {
        if (!_closed && !Unusable)
        {
            _writer.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }

    private bool SaveState()
    {
        if (_stateUnsaved && TryDisk(() => Write(_stateFile, JsonSerializer.Serialize(State, Wire.Json))))
        {
            _stateUnsaved = false;
            _stateFailed = false;
        }

        _stateFailed = _stateUnsaved;
        return !_stateUnsaved;
    }

    private bool WriteBatch(string tag, List<Queued> batch)
    {
        if (!_retryFile.TryGetValue(tag, out var file))
        {
            file = Path.Combine(_queueDir, $"{tag}.{Guid.CreateVersion7()}.json");
        }

        if (!TryDisk(() => Write(file, Lines(batch))))
        {
            _retryFile[tag] = file;
            return false;
        }

        _retryFile.Remove(tag);
        lock (_lock)
        {
            _files[file] = [.. batch.Select(q => q.Id)];
            batch.ForEach(q => _fileOf[q.Id] = file);
            _unwritten.ExceptWith(batch.Select(q => q.Id));
        }

        return true;
    }

    // Runs one disk operation and says whether it worked.
    private bool TryDisk(Action action)
    {
        if (Unusable)
        {
            return false;
        }

        try
        {
            action();
            _failing = false;
            _reported = false;
            return true;
        }
        catch (Exception e)
        {
            _failing = true;
            Report(e);
            return false;
        }
    }

    // Once until something works again: a full disk would otherwise fill the log as well.
    private void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _report?.Invoke(e);
        }
    }

    // Drops the oldest above the maximum. How old is too old is Dimfall's to say: our clock may be wrong.
    private void Trim()
    {
        List<string> drop;
        lock (_lock)
        {
            drop = [.. _queue.Keys.Take(Math.Max(0, _queue.Count - MaxEvents))];
        }

        if (drop.Count > 0)
        {
            Remove(drop);
        }
    }

    // Reads the state and the queue, and clears away what is half written or for another Dimfall.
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

        var current = Tag(_state.Url);
        foreach (var file in Directory.EnumerateFiles(_queueDir))
        {
            var name = Path.GetFileName(file).Split('.');
            var tag = name.Length == 3 ? name[0] : "none";
            var events = name[^1] == "json" && tag == current
                ? File.ReadAllText(file).Split('\n').Select(Parse).OfType<Queued>().ToList()
                : [];
            if (events.Count == 0)
            {
                File.Delete(file);
                continue;
            }

            _files[file] = [.. events.Select(q => q.Id)];
            foreach (var queued in events)
            {
                _queue[queued.Id] = queued with { For = tag };
                _fileOf[queued.Id] = file;
            }
        }

        Trim();
    }

    // Writes under another name and renames. The temporary file does not outlive a failure.
    private void Write(string path, string content)
    {
        var temp = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (var stream = new FileStream(temp, options))
            {
                _writeBytes(stream, Encoding.UTF8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Cleared away at the next start.
            }

            throw;
        }
    }
}
