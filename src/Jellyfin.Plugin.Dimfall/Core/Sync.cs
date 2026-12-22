using System.Text;

namespace Jellyfin.Plugin.Dimfall.Core;

// Our version, and how to ask Jellyfin for its own.
public sealed record PluginInfo(string Version, Func<string> ServerVersion);

// Calls Dimfall with what is waiting, and decides what each answer means.
public sealed class Sync(Store store, DimfallClient client, Tracker tracker, PluginInfo info, TimeProvider clock) : IDisposable
{
    public const int BatchSize = 100;
    public const int BatchBytes = 256 * 1024;

    public static readonly TimeSpan StatusEvery = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);

    // However long Dimfall asks us to wait, we look again after an hour.
    public static readonly TimeSpan LongestRetryAfter = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _signal = new(0, 1);

    // Guards the fields below, which the sending loop and a pairing on a web request both change.
    private readonly object _gate = new();

    // Counts the pairings, so that a call started before the last one cannot change anything.
    private int _pairing;

    // Times are monotonic timestamps: a wall clock that is set back must not stretch a pause.
    private long? _statusAt;
    private long _pausedAt;
    private TimeSpan _pause;
    private int _failures;
    private int _batch = BatchSize;
    private volatile bool _statusWanted = true;

    // How long to wait after this many failures in a row: 5 s, doubling up to 5 minutes, or longer
    // when Dimfall asks for it.
    public static TimeSpan Pause(int failures, TimeSpan? retryAfter)
    {
        var pause = TimeSpan.FromSeconds(Math.Min(
            LongestPause.TotalSeconds,
            FirstPause.TotalSeconds * Math.Pow(2, Math.Min(failures, 16) - 1)));
        var asked = retryAfter > LongestRetryAfter ? LongestRetryAfter : retryAfter;
        return asked > pause ? asked.Value : pause;
    }

    // Something new: an event to send, or (status) a playback that started.
    public void Wake(bool status = false)
    {
        // Only ever set here: writing false could undo what another thread just asked.
        if (status)
        {
            _statusWanted = true;
        }

        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already awake.
        }
    }

    // A new pairing starts with a clean slate.
    public void Reset()
    {
        lock (_gate)
        {
            _pairing++;
            _failures = 0;
            _pause = TimeSpan.Zero;
            _statusAt = null;
            _batch = BatchSize;
        }

        Wake(status: true);
    }

    public async Task WaitAsync(TimeSpan longest, CancellationToken token) =>
        await _signal.WaitAsync(longest, token).ConfigureAwait(false);

    // One round: a status call when one is due, then the queue in batches until it is empty or a
    // call fails. Returns how long to sleep unless something wakes us.
    public async Task<TimeSpan> RunAsync(CancellationToken token)
    {
        // Read before the state: a pairing that happens in between makes this round count for nothing.
        var pairing = Volatile.Read(ref _pairing);
        var state = store.State;
        if (state.Url is not { } url || state.Key is not { } key || state.Revoked)
        {
            return StatusEvery;
        }

        if (PauseLeft() is var left && left > TimeSpan.Zero)
        {
            return left;
        }

        var due = _statusWanted || SinceStatus() is not { } since || since >= StatusEvery;
        if (due && !await StatusAsync(pairing, url, key, token).ConfigureAwait(false))
        {
            return Next();
        }

        while (store.State is { Revoked: false, TooOld: false } current && current.Key == key)
        {
            var waiting = store.Take(_batch);
            // Someone unlinked since the event was made.
            var gone = waiting.Where(q => !current.Users.Contains(q.UserId)).Select(q => q.Id).ToList();
            if (gone.Count > 0)
            {
                store.Remove(gone);
                continue;
            }

            if (waiting.Count == 0 || !await SendAsync(pairing, url, key, FitInOneCall(waiting), token).ConfigureAwait(false))
            {
                break;
            }
        }

        return Next();
    }

    public void Dispose() => _signal.Dispose();

    // As many as stay under the size limit of one call, and always at least one.
    private static List<Queued> FitInOneCall(IReadOnlyList<Queued> events)
    {
        var fits = new List<Queued>();
        var bytes = "{\"events\":[]}".Length;
        foreach (var queued in events)
        {
            // One more for the comma.
            bytes += Encoding.UTF8.GetByteCount(queued.Json) + 1;
            if (fits.Count > 0 && bytes > BatchBytes)
            {
                break;
            }

            fits.Add(queued);
        }

        return fits;
    }

    // How long ago the last status call was made, or null when there was none for this pairing.
    private TimeSpan? SinceStatus()
    {
        lock (_gate)
        {
            return _statusAt is { } at ? clock.GetElapsedTime(at) : null;
        }
    }

    // How much of a pause after a failure is still to be waited.
    private TimeSpan PauseLeft()
    {
        lock (_gate)
        {
            return _pause > TimeSpan.Zero ? _pause - clock.GetElapsedTime(_pausedAt) : TimeSpan.Zero;
        }
    }

    // The end of the pause, else when the next status call is due; at least a second.
    private TimeSpan Next()
    {
        var next = PauseLeft();
        if (next <= TimeSpan.Zero)
        {
            next = SinceStatus() is { } since ? StatusEvery - since : TimeSpan.Zero;
        }

        return next > TimeSpan.FromSeconds(1) ? next : TimeSpan.FromSeconds(1);
    }

    // Changes the state, unless the pairing changed since the call was made.
    private void Change(string key, Func<State, State> change) =>
        store.Update(s => s.Key == key ? change(s) : s);

    // Tells Dimfall how things are and takes its list of linked people. False ends the round: the
    // call failed, or it was about an earlier pairing. A 426 counts as a status call made, so the
    // next one waits its five minutes and does not follow at once.
    private async Task<bool> StatusAsync(int pairing, string url, string key, CancellationToken token)
    {
        _statusWanted = false;
        var users = store.State.Users;
        var playing = tracker.NowPlaying().Where(p => users.Contains(p.UserId)).ToList();
        var started = clock.GetTimestamp();
        var request = new StatusRequest(clock.GetUtcNow(), info.ServerVersion(), info.Version, store.Count, playing);
        var answer = await client.StatusAsync(url, key, request, token).ConfigureAwait(false);
        lock (_gate)
        {
            if (pairing != _pairing)
            {
                return false;
            }

            if (answer.Body is not { } body)
            {
                if (answer.Status == 426)
                {
                    _statusAt = started;
                }
                else
                {
                    _statusWanted = true;
                }

                Failed(key, answer.Status, answer.Code, answer.RetryAfter);
                return false;
            }

            _failures = 0;
            _statusAt = started;
            Change(key, s => s with
            {
                Users = body.Users is null ? s.Users : [.. body.Users.OfType<string>().Select(Wire.Id)],
                TooOld = Older(info.Version, body.MinPluginVersion),
                ClockSkewSeconds = body.ServerTime is { } time ? Math.Round((time - clock.GetUtcNow()).TotalSeconds) : 0,
                Problem = null,
            });
            return true;
        }
    }

    // Sends one batch. True means go on with the queue: the events are dealt with, or (413) the
    // next batch is smaller. A single event that is still too large is dropped. False ends the round.
    private async Task<bool> SendAsync(int pairing, string url, string key, List<Queued> events, CancellationToken token)
    {
        var answer = await client.EventsAsync(url, key, events.Select(q => q.Json), token).ConfigureAwait(false);
        lock (_gate)
        {
            if (pairing != _pairing)
            {
                return false;
            }

            if (answer.Status == 413)
            {
                if (events.Count == 1)
                {
                    store.Remove([events[0].Id]);
                }
                else
                {
                    _batch = events.Count / 2;
                }

                return true;
            }

            // Accepted and refused alike are done with.
            var done = answer.Body?.Results?
                .Where(r => r is { Status: "accepted" or "refused" })
                .Select(r => r.Id)
                .Intersect(events.Select(q => q.Id))
                .ToList() ?? [];
            if (done.Count == 0)
            {
                Failed(key, answer.Status, answer.Code, answer.RetryAfter);
                return false;
            }

            var accepted = answer.Body!.Results!.Any(r => r?.Status == "accepted");
            store.Remove(done);
            _failures = 0;
            _batch = BatchSize;
            Change(key, s => s with { LastSentAt = accepted ? clock.GetUtcNow() : s.LastSentAt, Problem = null });
            return true;
        }
    }

    // What a call that did not work means: a dead key, a plugin too old, or try again later.
    private void Failed(string key, int status, string? code, TimeSpan? retryAfter)
    {
        if (status == 401)
        {
            Change(key, s => s with { Revoked = true, Problem = null });
        }
        else if (status == 426)
        {
            Change(key, s => s with { TooOld = true, Problem = null });
        }
        else
        {
            _pausedAt = clock.GetTimestamp();
            _pause = Pause(++_failures, retryAfter);
            Change(key, s => s with { Problem = Messages.Trouble(status, code) });
        }
    }

    private static bool Older(string version, string? minimum) =>
        System.Version.TryParse(minimum, out var min) && System.Version.TryParse(version, out var own) && own < min;
}
