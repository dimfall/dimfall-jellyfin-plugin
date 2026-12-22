namespace Jellyfin.Plugin.Dimfall.Core;

// The three things a player reports.
public enum ReportKind
{
    Start,
    Progress,
    Stop,
}

// One playback report as Jellyfin passes it on. Item is null on the positions Jellyfin guesses
// itself (Automated), where only the position counts.
public sealed record Report(
    ReportKind Kind,
    string SessionId,
    string ItemId,
    ItemInfo? Item,
    IReadOnlyList<string> Users,
    long? PositionTicks,
    long? RuntimeTicks,
    bool Paused,
    bool Automated,
    int PlayedPercentage);

// A playback that is over, with everyone who was in it. PositionSeconds is the last one the player
// reported itself, and PlayedSeconds the time really played.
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

    // Jellyfin announces a start on another thread, so it can arrive after the first progress.
    public static readonly TimeSpan LateStart = TimeSpan.FromSeconds(10);

    // How long a session still counts as open after its stop, for what Jellyfin does around it.
    public static readonly TimeSpan JustStopped = TimeSpan.FromSeconds(10);

    private readonly Dictionary<(string Session, string Item), Open> _open = [];
    private readonly List<(string Item, HashSet<string> Users, DateTimeOffset At)> _stopped = [];
    private readonly object _lock = new();

    // Takes one report and returns a session when this report ended one. Three cases:
    // a position Jellyfin guessed is only remembered; a stop ends the session; a start or progress
    // opens or continues it, and a second start ends the session whose stop got lost.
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
                // A stop that repeats Jellyfin's last guess to the tick is Jellyfin closing the
                // session, not the player telling where it was.
                var fromPlayer = now - open.LastAt <= IdleStop
                    && !(report.PositionTicks is not null && report.PositionTicks == open.GuessTicks);
                if (fromPlayer)
                {
                    open.PlayerReported(now, report.PositionTicks, report.Paused);
                }

                open.Users.UnionWith(report.Users);
                _stopped.RemoveAll(s => now - s.At > JustStopped);
                _stopped.Add((open.ItemId, open.Users, now));
                return Close(open, now);
            }

            Finished? lost = null;
            if (report.Kind == ReportKind.Start && open is not null)
            {
                if (!open.Started && now - open.StartedAt <= LateStart)
                {
                    // This session's own start: its position is older than what we have.
                    open.Started = true;
                    open.Users.UnionWith(report.Users);
                    return null;
                }

                lost = Close(open, open.LastAt);
                open = null;
            }

            if (open is null)
            {
                _open[key] = open = new Open(report, now);
            }

            open.Users.UnionWith(report.Users);
            open.PlayerReported(now, report.PositionTicks, report.Paused);
            return lost;
        }
    }

    // Whether this person is playing one of these items, or stopped just now.
    public bool IsPlaying(string userId, IReadOnlyCollection<string> itemIds)
    {
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            return _open.Values.Any(o => itemIds.Contains(o.ItemId) && o.Users.Contains(userId))
                || _stopped.Any(s => now - s.At <= JustStopped && itemIds.Contains(s.Item) && s.Users.Contains(userId));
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

    // Ends the sessions that match, each at the player's last report.
    private List<Finished> End(Func<Open, bool> which)
    {
        lock (_lock)
        {
            var ended = _open.Where(p => which(p.Value)).ToList();
            ended.ForEach(p => _open.Remove(p.Key));
            return [.. ended.Select(p => Close(p.Value, p.Value.LastAt))];
        }
    }

    // What is left of a session once it is over, never longer than a day.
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

    // A session that is going on.
    private sealed class Open(Report report, DateTimeOffset now)
    {
        // Starts as paused so that no time counts before the first report.
        private bool _paused = true;

        public string SessionId { get; } = report.SessionId;

        public string ItemId { get; } = report.ItemId;

        public ItemInfo Item { get; } = report.Item!;

        public long? RuntimeTicks { get; } = report.RuntimeTicks;

        public int PlayedPercentage { get; } = report.PlayedPercentage;

        public DateTimeOffset StartedAt { get; } = now;

        public bool Started { get; set; } = report.Kind == ReportKind.Start;

        public HashSet<string> Users { get; } = [];

        // The last report the player made itself.
        public DateTimeOffset LastAt { get; private set; } = now;

        public long? PositionTicks { get; private set; }

        public long? GuessTicks { get; set; }

        public TimeSpan Played { get; private set; }

        // Takes a position the player sent. Time counts while not paused, and never more than the
        // position moved: a jump ahead adds only the time that passed, a jump back adds nothing.
        public void PlayerReported(DateTimeOffset at, long? positionTicks, bool paused)
        {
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
