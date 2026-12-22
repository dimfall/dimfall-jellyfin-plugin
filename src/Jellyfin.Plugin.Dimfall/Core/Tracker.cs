namespace Jellyfin.Plugin.Dimfall.Core;

public enum ReportKind
{
    Start,
    Progress,
    Stop,
}

// One playback report as Jellyfin passes it on.
public sealed record Report(
    ReportKind Kind,
    string SessionId,
    string ItemId,
    ItemInfo Item,
    IReadOnlyList<string> Users,
    long? PositionTicks,
    long? RuntimeTicks,
    bool Paused,
    bool Automated,
    int PlayedPercentage);

public sealed record Finished(
    string SessionId,
    string ItemId,
    ItemInfo Item,
    IReadOnlyList<string> Users,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    long? PositionSeconds,
    long PlayedSeconds,
    long? RuntimeSeconds,
    int PlayedPercentage);

// Follows what is playing and tells what the player really did apart from what Jellyfin guessed.
public sealed class Tracker(TimeProvider clock)
{
    // Jellyfin closes a session itself after five minutes without a report from the player. A stop
    // that comes later than this after the last report is Jellyfin's own, with a guessed position.
    public static readonly TimeSpan IdleStop = TimeSpan.FromSeconds(295);

    // In case no stop ever comes. Longer than Jellyfin takes to close an idle session.
    public static readonly TimeSpan Abandoned = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan Longest = TimeSpan.FromHours(24);

    private readonly Dictionary<(string Session, string Item), Open> _open = [];
    private readonly object _lock = new();

    // Returns the session that this report ended, if it did.
    public Finished? Apply(Report report)
    {
        var now = clock.GetUtcNow();
        var key = (report.SessionId, report.ItemId);
        lock (_lock)
        {
            _open.TryGetValue(key, out var open);
            if (report.Automated)
            {
                if (open is not null)
                {
                    open.GuessTicks = report.PositionTicks;
                }

                return null;
            }

            if (report.Kind == ReportKind.Stop)
            {
                if (open is null)
                {
                    return null;
                }

                _open.Remove(key);
                var fromPlayer = now - open.LastAt <= IdleStop
                    && !(report.PositionTicks is not null && report.PositionTicks == open.GuessTicks);
                if (fromPlayer)
                {
                    open.Real(now, report.PositionTicks, report.Paused);
                }

                open.Users.UnionWith(report.Users);
                return Close(open, now);
            }

            // A new start on an entry that is still open means its stop got lost.
            Finished? lost = null;
            if (report.Kind == ReportKind.Start && open is not null)
            {
                lost = Close(open, open.LastAt);
                open = null;
            }

            if (open is null)
            {
                _open[key] = open = new Open(report, now);
            }

            open.Users.UnionWith(report.Users);
            open.Real(now, report.PositionTicks, report.Paused);
            return lost;
        }
    }

    // Ends what has been silent for too long.
    public IReadOnlyList<Finished> Sweep() => End(open => clock.GetUtcNow() - open.LastAt > Abandoned);

    // Ends everything, when the server shuts down.
    public IReadOnlyList<Finished> EndAll() => End(_ => true);

    public IReadOnlyList<Playing> NowPlaying()
    {
        lock (_lock)
        {
            return [.. _open.Values.SelectMany(o => o.Users.Select(u => new Playing(o.SessionId, u, o.ItemId, o.StartedAt)))];
        }
    }

    private List<Finished> End(Func<Open, bool> which)
    {
        lock (_lock)
        {
            var ended = _open.Where(p => which(p.Value)).ToList();
            ended.ForEach(p => _open.Remove(p.Key));
            return [.. ended.Select(p => Close(p.Value, p.Value.LastAt))];
        }
    }

    private static Finished Close(Open open, DateTimeOffset end)
    {
        var start = end - open.StartedAt > Longest ? end - Longest : open.StartedAt;
        var played = open.Played > Longest ? Longest : open.Played;
        return new Finished(
            open.SessionId,
            open.ItemId,
            open.Item,
            [.. open.Users],
            start,
            end,
            Seconds(open.PositionTicks),
            (long)Math.Round(played.TotalSeconds),
            Seconds(open.RuntimeTicks),
            open.PlayedPercentage);
    }

    private static long? Seconds(long? ticks) => ticks / TimeSpan.TicksPerSecond;

    private sealed class Open(Report report, DateTimeOffset now)
    {
        public string SessionId { get; } = report.SessionId;

        public string ItemId { get; } = report.ItemId;

        public ItemInfo Item { get; } = report.Item;

        public long? RuntimeTicks { get; } = report.RuntimeTicks;

        public int PlayedPercentage { get; } = report.PlayedPercentage;

        public DateTimeOffset StartedAt { get; } = now;

        public HashSet<string> Users { get; } = [];

        // The last report the player made itself.
        public DateTimeOffset LastAt { get; private set; } = now;

        public long? PositionTicks { get; private set; }

        public long? GuessTicks { get; set; }

        public TimeSpan Played { get; private set; }

        private bool _paused = true;

        public void Real(DateTimeOffset at, long? positionTicks, bool paused)
        {
            // Time counts while not paused, and never more than the position moved: a jump ahead
            // adds nothing beyond the time that passed, a jump back or a stall adds nothing.
            if (!_paused)
            {
                var passed = at - LastAt;
                if (positionTicks is { } to && PositionTicks is { } from)
                {
                    var moved = TimeSpan.FromTicks(Math.Max(0, to - from));
                    passed = moved < passed ? moved : passed;
                }

                Played += passed > TimeSpan.Zero ? passed : TimeSpan.Zero;
            }

            LastAt = at;
            _paused = paused;
            PositionTicks = positionTicks ?? PositionTicks;
            GuessTicks = null;
        }
    }
}
