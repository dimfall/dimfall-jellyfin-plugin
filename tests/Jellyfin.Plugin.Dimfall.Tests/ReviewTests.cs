namespace Jellyfin.Plugin.Dimfall.Tests;

// Faults a code review found.
public sealed class ReviewTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    private string Queue => Path.Combine(_rig.Folder, "queue");

    private string StateFile => Path.Combine(_rig.Folder, "state.json");

    [Fact]
    public void A_start_that_comes_after_its_first_progress_keeps_the_session()
    {
        _rig.Play(ReportKind.Progress, 5);
        _rig.Clock.Pass(2);
        Assert.Null(_rig.Play(ReportKind.Start, 0));
        _rig.Clock.Pass(2);
        Assert.Equal(9, _rig.Play(ReportKind.Stop, 9)!.PositionSeconds);
    }

    [Fact]
    public void A_start_long_after_a_first_progress_is_a_new_session()
    {
        _rig.Play(ReportKind.Progress, 5);
        _rig.Clock.Pass(30);
        Assert.NotNull(_rig.Play(ReportKind.Start, 0));
    }

    [Fact]
    public async Task A_wall_clock_that_jumps_does_not_stretch_a_pause()
    {
        await _rig.Paired();
        _rig.Dimfall.Override = (_, _) => FakeDimfall.Problem(500, "x");
        _rig.Mark();
        await _rig.Run();
        var calls = _rig.Dimfall.Calls.Count;

        _rig.Clock.Pass(5);
        _rig.Clock.Now = _rig.Clock.Now.AddDays(-1);
        await _rig.Run();

        Assert.True(_rig.Dimfall.Calls.Count > calls);
    }

    [Fact]
    public async Task A_late_failure_of_the_old_pairing_does_not_pause_the_new_one()
    {
        await _rig.Paired();
        _rig.Dimfall.Override = (path, _) =>
        {
            // Paired again while this call is under way. The fake hands out the same key.
            _rig.Dimfall.Override = null;
            _rig.Connect().GetAwaiter().GetResult();
            return FakeDimfall.Problem(500, "x");
        };
        _rig.Sync.Wake(status: true);
        await _rig.Run();
        _rig.Dimfall.Calls.Clear();
        await _rig.Run();

        Assert.Single(_rig.Dimfall.Sent("status"));
        Assert.Null(_rig.Store.State.Problem);
    }

    [Fact]
    public void A_wrong_clock_at_the_start_does_not_empty_the_queue()
    {
        _rig.Store.Add(Event());
        _rig.Clock.Pass(10);
        _rig.Store.Add(Event());
        _rig.Clock.Now = _rig.Clock.Now.AddYears(3);
        _rig.Start();

        Assert.Equal(2, _rig.Store.Count);
    }

    [Fact]
    public void A_line_with_a_key_twice_is_dropped()
    {
        var id = Guid.CreateVersion7();
        File.WriteAllText(
            Path.Combine(Queue, "x.json"),
            $"{{\"id\":\"{id}\",\"id\":\"{id}\",\"userId\":\"u1\",\"at\":\"2026-01-10T12:00:00Z\"}}");
        _rig.Start();

        Assert.False(_rig.Store.Unusable);
        Assert.Equal(0, _rig.Store.Count);
    }

    [Fact]
    public void Trouble_is_reported_again_after_it_went_well_in_between()
    {
        var reports = 0;
        using var store = new Store(Path.Combine(_rig.Folder, "own"), _rig.Clock, _ => reports++);
        var queue = Path.Combine(store.Folder, "queue");
        for (var round = 0; round < 2; round++)
        {
            Directory.Delete(queue, true);
            File.WriteAllText(queue, "in the way");
            store.Add(Event());
            store.Flush();
            store.Flush();
            File.Delete(queue);
            Directory.CreateDirectory(queue);
            store.Flush();
        }

        Assert.Equal(2, reports);
    }

    [Fact]
    public async Task Disconnecting_while_the_disk_refuses_says_so_and_tries_again()
    {
        await _rig.Paired();
        File.Delete(StateFile);
        Directory.CreateDirectory(StateFile);

        var outcome = await _rig.Pairing.DisconnectAsync(CancellationToken.None);

        Assert.Contains("could not", outcome.Message);
        Assert.NotEmpty(StatusView.Of(_rig.Store).Warnings);
        Directory.Delete(StateFile);
        _rig.Store.Flush();
        Assert.DoesNotContain("dfp_", File.ReadAllText(StateFile));
        Assert.Empty(StatusView.Of(_rig.Store).Warnings);
    }

    [Fact]
    public async Task Events_of_an_old_pairing_left_on_disk_never_reach_another_Dimfall()
    {
        await _rig.Paired();
        _rig.Mark();
        _rig.Store.Flush();
        var file = Directory.GetFiles(Queue).Single();
        var copy = File.ReadAllText(file);
        await _rig.Connect("https://other.example");
        // As if the file could not be removed.
        File.WriteAllText(file, copy);
        _rig.Start();
        _rig.Dimfall.Calls.Clear();
        await _rig.Run();

        Assert.Equal(0, _rig.Store.Count);
        Assert.Empty(_rig.Dimfall.Sent("events"));
    }

    private string Event() =>
        $"{{\"id\":\"{Guid.CreateVersion7(_rig.Clock.Now)}\",\"userId\":\"u1\",\"at\":\"{_rig.Clock.Now:O}\"}}";
}
