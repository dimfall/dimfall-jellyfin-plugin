using System.Text;

namespace Jellyfin.Plugin.Dimfall.Core;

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
    private DateTimeOffset _lastStatus = DateTimeOffset.MinValue;
    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;
    private volatile bool _statusWanted = true;
    private int _failures;
    private int _batch = BatchSize;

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
        _statusWanted |= status;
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
        _failures = 0;
        _notBefore = DateTimeOffset.MinValue;
        _lastStatus = DateTimeOffset.MinValue;
        _batch = BatchSize;
        Wake(status: true);
    }

    public async Task WaitAsync(TimeSpan longest, CancellationToken token) =>
        await _signal.WaitAsync(longest, token).ConfigureAwait(false);

    // One round. Returns how long to sleep unless something wakes us.
    public async Task<TimeSpan> RunAsync(CancellationToken token)
    {
        var state = store.State;
        if (state.Url is not { } url || state.Key is not { } key || state.Revoked)
        {
            return StatusEvery;
        }

        var now = clock.GetUtcNow();
        if (now < _notBefore)
        {
            return _notBefore - now;
        }

        if ((_statusWanted || now - _lastStatus >= StatusEvery) && !await StatusAsync(url, key, token).ConfigureAwait(false))
        {
            return Next();
        }

        while (Current(key) is { Revoked: false, TooOld: false } current)
        {
            var waiting = store.Take(_batch);
            // Someone unlinked since the event was made.
            var gone = waiting.Where(q => !current.Users.Contains(q.UserId)).Select(q => q.Id).ToList();
            if (gone.Count > 0)
            {
                store.Remove(gone);
                continue;
            }

            if (waiting.Count == 0 || !await SendAsync(url, key, Fit(waiting), token).ConfigureAwait(false))
            {
                break;
            }
        }

        return Next();
    }

    public void Dispose() => _signal.Dispose();

    // As many as fit in one call; always at least one.
    private static List<Queued> Fit(IReadOnlyList<Queued> events)
    {
        var bytes = "{\"events\":[]}".Length;
        return [.. events.TakeWhile((q, i) => (bytes += Encoding.UTF8.GetByteCount(q.Json) + 1) <= BatchBytes || i == 0)];
    }

    private TimeSpan Next()
    {
        var now = clock.GetUtcNow();
        var next = now < _notBefore ? _notBefore - now : _lastStatus + StatusEvery - now;
        return next > TimeSpan.FromSeconds(1) ? next : TimeSpan.FromSeconds(1);
    }

    // The state, unless the pairing changed during a call.
    private State? Current(string key)
    {
        var state = store.State;
        return state.Key == key ? state : null;
    }

    private void Change(string key, Func<State, State> change) =>
        store.Update(s => s.Key == key ? change(s) : s);

    private async Task<bool> StatusAsync(string url, string key, CancellationToken token)
    {
        _statusWanted = false;
        var users = store.State.Users;
        var playing = tracker.NowPlaying().Where(p => users.Contains(p.UserId)).ToList();
        var sentAt = clock.GetUtcNow();
        var request = new StatusRequest(sentAt, info.ServerVersion(), info.Version, store.Count, playing);
        var answer = await client.StatusAsync(url, key, request, token).ConfigureAwait(false);
        if (Current(key) is null)
        {
            // Paired anew meanwhile: this answer is about the old pairing.
            return false;
        }

        if (answer.Body is not { } body)
        {
            _statusWanted = true;
            Failed(key, answer.Status, answer.Code, answer.RetryAfter);
            if (answer.Status == 426)
            {
                _statusWanted = false;
                _lastStatus = sentAt;
            }

            return false;
        }

        _failures = 0;
        _lastStatus = sentAt;
        Change(key, s => s with
        {
            Users = body.Users is null ? s.Users : [.. body.Users.Select(Wire.Id)],
            TooOld = Older(info.Version, body.MinPluginVersion),
            ClockSkewSeconds = body.ServerTime is { } time ? Math.Round((time - clock.GetUtcNow()).TotalSeconds) : 0,
            Problem = null,
        });
        return true;
    }

    private async Task<bool> SendAsync(string url, string key, List<Queued> events, CancellationToken token)
    {
        var answer = await client.EventsAsync(url, key, events.Select(q => q.Json), token).ConfigureAwait(false);
        if (Current(key) is null)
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
            .Where(r => r.Status is "accepted" or "refused")
            .Select(r => r.Id)
            .Intersect(events.Select(q => q.Id))
            .ToList() ?? [];
        if (done.Count == 0)
        {
            Failed(key, answer.Status, answer.Code, answer.RetryAfter);
            return false;
        }

        var accepted = answer.Body!.Results!.Any(r => r.Status == "accepted");
        store.Remove(done);
        _failures = 0;
        _batch = BatchSize;
        Change(key, s => s with { LastSentAt = accepted ? clock.GetUtcNow() : s.LastSentAt, Problem = null });
        return true;
    }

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
            _notBefore = clock.GetUtcNow() + Pause(++_failures, retryAfter);
            Change(key, s => s with { Problem = Messages.Trouble(status, code) });
        }
    }

    private static bool Older(string version, string? minimum) =>
        System.Version.TryParse(minimum, out var min) && System.Version.TryParse(version, out var own) && own < min;
}
