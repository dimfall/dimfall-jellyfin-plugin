namespace Jellyfin.Plugin.Dimfall.Tests;

// Which marks are copies Jellyfin makes while a film with versions plays.
public sealed class PlayingTests : IDisposable
{
    private static readonly Playback[] None = [];

    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static IReadOnlyCollection<string> Versions() => ["i1", "i2"];

    private bool Copy(string item, string user = "u1", params Playback[] elsewhere) =>
        _rig.Tracker.IsCopy(user, item, elsewhere, Versions);

    [Fact]
    public void While_a_version_plays_only_the_other_versions_get_copies()
    {
        _rig.Play(ReportKind.Progress, 5);

        Assert.True(Copy("i2"));
        // A real mark on what plays, as for a player that vanished.
        Assert.False(Copy("i1"));
        Assert.False(Copy("i2", "someone else"));
    }

    [Fact]
    public void The_version_that_plays_is_the_media_source_when_there_is_one()
    {
        _rig.Tracker.Apply(new Report(ReportKind.Progress, "s1", "i1", Rig.Film, ["u1"], 0, 1, false, false, 90, "i2"));

        Assert.True(Copy("i1"));
        Assert.False(Copy("i2"));
    }

    [Fact]
    public void Nothing_is_a_copy_once_the_stop_is_in()
    {
        _rig.Play(ReportKind.Progress, 5);
        _rig.Play(ReportKind.Stop, 9);

        Assert.False(Copy("i2"));
    }

    [Fact]
    public void A_session_only_Jellyfin_knows_of_counts_too()
    {
        Assert.True(Copy("i2", "u1", new Playback("i1", null)));
        Assert.False(Copy("i1", "u1", new Playback("i1", null)));
        Assert.False(Copy("i2", "u1", new Playback("another film", null)));
    }

    [Fact]
    public void Versions_are_not_looked_up_while_nothing_plays()
    {
        Assert.False(_rig.Tracker.IsCopy("u1", "i1", None, () => throw new InvalidOperationException("asked")));
    }

    [Fact]
    public async Task An_unmark_is_never_a_copy_and_nobody_is_asked_about_the_unlinked()
    {
        await _rig.Paired();
        Assert.True(_rig.Recorder.Mark("u1", "i1", Rig.Film, false, () => throw new InvalidOperationException("asked")));
        Assert.False(_rig.Recorder.Mark("u2", "i1", Rig.Film, true, () => throw new InvalidOperationException("asked")));
        Assert.False(_rig.Recorder.Mark("u1", "i1", Rig.Film, true, () => true));
    }
}
