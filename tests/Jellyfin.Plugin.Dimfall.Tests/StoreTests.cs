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
        _rig.Store.Add(Event(31));
        _rig.Store.Add(Event(29));
        Assert.Equal(1, _rig.Store.Count);
        _rig.Clock.Pass(TimeSpan.FromDays(2).TotalSeconds);
        Assert.Empty(_rig.Store.Take(100));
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

        Assert.Equal(Store.MaxEvents, _rig.Store.Count);
        Assert.Equal(second, _rig.Store.Take(1)[0].Json);
    }
}
