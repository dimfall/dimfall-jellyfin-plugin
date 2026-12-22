namespace Jellyfin.Plugin.Dimfall.Tests;

// The background writer and what may happen around it.
public sealed class WriterTests : IDisposable
{
    private readonly Rig _rig = new();
    private readonly string _folder;
    private readonly TimerClock _clock = new();

    public WriterTests() => _folder = Path.Combine(_rig.Folder, "own");

    public void Dispose() => _rig.Dispose();

    private string[] Files => Directory.GetFiles(Path.Combine(_folder, "queue"));

    [Fact]
    public void A_failed_write_is_tried_again_after_five_seconds_and_leaves_nothing_behind()
    {
        var full = true;
        using var store = new Store(_folder, _clock, null, (stream, bytes) =>
        {
            stream.Write(bytes, 0, bytes.Length / 2);
            if (full && bytes.Length > 0)
            {
                throw new IOException("No space left on device");
            }

            stream.Write(bytes, bytes.Length / 2, bytes.Length - (bytes.Length / 2));
        });
        store.Add(Event());

        _clock.Pass(1);
        _clock.Pass(5);
        _clock.Pass(5);
        Assert.Empty(Files);
        Assert.True(store.Failing);

        full = false;
        _clock.Pass(4);
        Assert.Empty(Files);
        _clock.Pass(1);
        Assert.Single(Files);
        Assert.False(store.Failing);
    }

    [Fact]
    public void An_error_nobody_expected_in_the_writer_is_reported_once_and_stays_inside()
    {
        var broken = false;
        var reports = 0;
        using var store = new Store(_folder, _clock, _ => reports++, (stream, bytes) =>
        {
            if (broken)
            {
                throw new InvalidOperationException("surprise");
            }

            stream.Write(bytes);
        });
        broken = true;
        store.Add(Event());

        _clock.Pass(1);
        _clock.Pass(5);

        Assert.Equal(1, reports);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void An_error_nobody_expected_at_the_start_leaves_a_store_that_still_works()
    {
        using var store = new Store(_folder, _clock, null, (_, _) => throw new InvalidOperationException("surprise"));
        store.Add(Event());

        Assert.True(store.Unusable);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void A_save_that_is_under_way_is_not_trouble()
    {
        Store? store = null;
        var seen = new List<bool>();
        store = new Store(_folder, _clock, null, (stream, bytes) =>
        {
            seen.Add(store?.Failing ?? false);
            stream.Write(bytes);
        });
        using (store)
        {
            store.Update(s => s with { Name = "Den" });
        }

        Assert.DoesNotContain(true, seen);
    }

    [Fact]
    public async Task Events_added_while_others_are_removed_are_all_accounted_for()
    {
        using var store = new Store(_folder, _clock);
        var adding = Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                store.Add(Event());
            }
        });
        var removed = 0;
        while (!adding.IsCompleted || store.Count > 0)
        {
            store.Flush();
            var some = store.Take(7).Select(q => q.Id).ToList();
            store.Remove(some);
            removed += some.Count;
        }

        await adding;
        store.Flush();
        Assert.Equal(200, removed);
        Assert.Empty(Files);
    }

    [Fact]
    public void An_event_added_after_Dispose_is_written_at_once()
    {
        var store = new Store(_folder, _clock);
        store.Dispose();
        store.Add(Event());

        Assert.Single(Files);
    }

    private string Event() =>
        $"{{\"id\":\"{Guid.CreateVersion7()}\",\"userId\":\"u1\",\"at\":\"{_clock.GetUtcNow():O}\"}}";

    // A clock whose timers fire only when time is passed by hand.
    private sealed class TimerClock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, () => callback(state));
            _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Pass(double seconds)
        {
            _now = _now.AddSeconds(seconds);
            foreach (var timer in _timers.Where(t => t.Due <= _now).ToList())
            {
                timer.Due = null;
                timer.Fire();
            }
        }

        private sealed class Timer(TimerClock clock, Action fire) : ITimer
        {
            public DateTimeOffset? Due { get; set; }

            public Action Fire { get; } = fire;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                return true;
            }

            public void Dispose() => Due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
