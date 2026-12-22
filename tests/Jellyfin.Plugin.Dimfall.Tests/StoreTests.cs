namespace Jellyfin.Plugin.Dimfall.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    private string Event(int daysOld = 0) =>
        $"{{\"id\":\"{Guid.CreateVersion7(_rig.Clock.Now.AddDays(-daysOld))}\",\"userId\":\"u1\",\"at\":\"{_rig.Clock.Now.AddDays(-daysOld):O}\"}}";

    [Fact]
    public async Task The_queue_and_the_key_survive_a_restart()
    {
        await _rig.Paired();
        _rig.Mark();
        _rig.Start();

        Assert.Equal(1, _rig.Store.Count);
        Assert.Equal("dfp_secret", _rig.Store.State.Key);
        Assert.Equal(["u1"], _rig.Store.State.Users);
    }

    [Fact]
    public void A_cut_off_file_is_dropped_and_the_rest_stays()
    {
        _rig.Store.Add(Event());
        var queue = Path.Combine(_rig.Folder, "queue");
        File.WriteAllText(Path.Combine(queue, Guid.CreateVersion7() + ".json"), "{\"id\":\"0190");
        File.WriteAllText(Path.Combine(queue, "half.json.tmp"), Event());
        _rig.Start();

        Assert.Equal(1, _rig.Store.Count);
        Assert.Single(Directory.GetFiles(queue));
    }

    [Fact]
    public void A_cut_off_state_file_means_not_paired()
    {
        File.WriteAllText(Path.Combine(_rig.Folder, "state.json"), "{\"url\":");
        _rig.Start();
        Assert.Null(_rig.Store.State.Key);
    }

    [Fact]
    public void Events_older_than_thirty_days_are_dropped()
    {
        // Age counts against the clock and against the newest event, so each step adds a new one.
        _rig.Store.Add(Event(31));
        _rig.Store.Add(Event(29));
        _rig.Store.Add(Event());
        _rig.Store.Flush();
        Assert.Equal(2, _rig.Store.Count);
        _rig.Clock.Pass(TimeSpan.FromDays(2).TotalSeconds);
        _rig.Store.Add(Event());
        Assert.Equal(2, _rig.Store.Take(100).Count);
    }

    [Fact]
    public void Beyond_ten_thousand_events_the_oldest_go()
    {
        string? first = null;
        string? second = null;
        for (var i = 0; i <= Store.MaxEvents; i++)
        {
            _rig.Clock.Pass(1);
            var json = Event();
            first ??= json;
            second ??= i == 1 ? json : null;
            _rig.Store.Add(json);
        }

        _rig.Store.Flush();
        Assert.Equal(Store.MaxEvents, _rig.Store.Count);
        Assert.Equal(second, _rig.Store.Take(1)[0].Json);
    }

    private int OnDisk() => Directory.GetFiles(Path.Combine(_rig.Folder, "queue"), "*.json")
        .Sum(f => File.ReadAllLines(f).Length);

    private async Task<bool> WithinASecond(Func<bool> done)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(1))
        {
            try
            {
                if (done())
                {
                    return true;
                }
            }
            catch (IOException)
            {
                // Being written.
            }

            await Task.Delay(20);
        }

        return false;
    }

    [Fact]
    public async Task An_event_is_on_disk_within_a_second()
    {
        _rig.Store.Add(Event());
        Assert.True(await WithinASecond(() => OnDisk() == 1));
    }

    [Fact]
    public async Task Five_hundred_marks_at_once_go_to_disk_in_a_few_files()
    {
        for (var i = 0; i < 500; i++)
        {
            _rig.Clock.Pass(0.001);
            _rig.Store.Add(Event());
        }

        Assert.Equal(500, _rig.Store.Count);
        Assert.True(await WithinASecond(() => OnDisk() == 500));
        Assert.InRange(Directory.GetFiles(Path.Combine(_rig.Folder, "queue")).Length, 1, 10);

        _rig.Store.Remove([.. _rig.Store.Take(100).Select(q => q.Id)]);
        _rig.Start();
        Assert.Equal(400, _rig.Store.Count);
    }

    [Fact]
    public void A_folder_that_cannot_be_made_leaves_it_in_memory()
    {
        var blocked = Path.Combine(_rig.Folder, "blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        var reports = 0;
        using var store = new Store(blocked, _rig.Clock, _ => reports++);

        store.Update(s => s with { TooOld = true });
        store.Add(Event());
        store.Flush();
        store.Remove([.. store.Take(1).Select(q => q.Id)]);

        Assert.True(store.Unusable);
        Assert.Equal(1, reports);
        var view = StatusView.Of(store);
        Assert.False(view.Paired);
        Assert.Contains("cannot use its data folder", view.Line);
    }

    [Fact]
    public async Task An_unreadable_state_file_is_left_as_it_is()
    {
        await _rig.Paired();
        _rig.Store.Dispose();
        var file = Path.Combine(_rig.Folder, "state.json");
        var before = File.ReadAllText(file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            using var store = new Store(_rig.Folder, _rig.Clock);
            Assert.True(store.Unusable);
            Assert.Null(store.State.Key);
            store.Update(s => s with { TooOld = false, Name = "x" });
        }

        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public async Task Pairing_is_refused_while_the_folder_cannot_be_used()
    {
        var blocked = Path.Combine(_rig.Folder, "blocked");
        File.WriteAllText(blocked, "x");
        using var store = new Store(blocked, _rig.Clock);
        var info = new PluginInfo("0.1.0", () => "10.11.11");
        using var client = new DimfallClient(_rig.Dimfall, _rig.Clock);
        using var sync = new Sync(store, client, _rig.Tracker, info, _rig.Clock);

        var outcome = await new Pairing(store, client, sync, info).ConnectAsync(
            Rig.Url,
            "CODE",
            new ServerInfo("s1", "Test", "10.11.11", "http://jellyfin:8096"),
            _rig.Keys,
            CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Empty(_rig.Dimfall.Calls);
        Assert.Empty(_rig.Keys.Live);
    }

    [Fact]
    public void A_write_that_fails_keeps_the_event_and_is_tried_again()
    {
        var queue = Path.Combine(_rig.Folder, "queue");
        Directory.Delete(queue, true);
        File.WriteAllText(queue, "in the way");
        _rig.Store.Add(Event());
        _rig.Store.Flush();

        Assert.True(_rig.Store.Failing);
        Assert.Equal(1, _rig.Store.Count);
        Assert.Contains("could not write", StatusView.Of(_rig.Store).Warnings.Single());

        File.Delete(queue);
        Directory.CreateDirectory(queue);
        _rig.Store.Flush();

        Assert.False(_rig.Store.Failing);
        Assert.Equal(1, OnDisk());
    }
}
