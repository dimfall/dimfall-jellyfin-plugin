namespace Jellyfin.Plugin.Dimfall.Tests;

// Who plays what right now, which decides whether a mark is Jellyfin's own copy.
public sealed class PlayingTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public void A_person_counts_as_playing_an_item_from_the_first_report_until_just_after_the_stop()
    {
        _rig.Play(ReportKind.Progress, 5);
        var (item, user) = (_rig.Tracker.NowPlaying().Single().ItemId, _rig.Tracker.NowPlaying().Single().UserId);

        Assert.True(_rig.Tracker.IsPlaying(user, [item, "other"]));
        Assert.False(_rig.Tracker.IsPlaying("someone else", [item]));
        Assert.False(_rig.Tracker.IsPlaying(user, ["other"]));

        _rig.Play(ReportKind.Stop, 9);
        Assert.True(_rig.Tracker.IsPlaying(user, [item]));
        _rig.Clock.Pass(11);
        Assert.False(_rig.Tracker.IsPlaying(user, [item]));
    }
}
