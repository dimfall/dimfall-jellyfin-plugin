namespace Jellyfin.Plugin.Dimfall.Tests;

public sealed class TrackerTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    // Reports every ten seconds from one position to another, as a player does.
    private void Watch(int from, int to)
    {
        for (var at = from + 10; at <= to; at += 10)
        {
            _rig.Clock.Pass(10);
            _rig.Play(ReportKind.Progress, at);
        }
    }

    [Fact]
    public void A_normal_viewing()
    {
        var start = _rig.Clock.Now;
        _rig.Play(ReportKind.Start, 0);
        Watch(0, 390);
        var done = _rig.Play(ReportKind.Stop, 390)!;

        Assert.Equal(390, done.PositionSeconds);
        Assert.Equal(390, done.PlayedSeconds);
        Assert.Equal(400, done.RuntimeSeconds);
        Assert.Equal(90, done.PlayedPercentage);
        Assert.Equal(start, done.StartedAt);
        Assert.Equal(_rig.Clock.Now, done.EndedAt);
        Assert.Empty(_rig.Tracker.NowPlaying());
    }

    [Fact]
    public void An_app_that_vanishes_keeps_the_last_position_it_reported()
    {
        _rig.Play(ReportKind.Start, 0);
        Watch(0, 100);
        // Jellyfin guesses on, then closes the session with the guess.
        for (var guess = 101; guess <= 400; guess++)
        {
            _rig.Clock.Pass(1);
            _rig.Play(ReportKind.Progress, guess, automated: true);
        }

        _rig.Clock.Pass(200);
        var done = _rig.Play(ReportKind.Stop, 400)!;

        Assert.Equal(100, done.PositionSeconds);
        Assert.Equal(100, done.PlayedSeconds);
        Assert.Equal(_rig.Clock.Now, done.EndedAt);
    }

    [Fact]
    public void A_stop_late_after_the_last_report_is_not_the_players()
    {
        _rig.Play(ReportKind.Start, 100);
        _rig.Clock.Pass(400);
        Assert.Equal(100, _rig.Play(ReportKind.Stop, 395)!.PositionSeconds);
    }

    [Fact]
    public void A_stop_that_repeats_the_guess_is_not_the_players()
    {
        _rig.Play(ReportKind.Start, 100);
        _rig.Clock.Pass(60);
        _rig.Play(ReportKind.Progress, 160, automated: true);
        Assert.Equal(100, _rig.Play(ReportKind.Stop, 160)!.PositionSeconds);
    }

    [Fact]
    public void A_pause_adds_no_time()
    {
        _rig.Play(ReportKind.Start, 0);
        Watch(0, 50);
        _rig.Play(ReportKind.Progress, 50, paused: true);
        for (var i = 0; i < 60; i++)
        {
            _rig.Clock.Pass(10);
            _rig.Play(ReportKind.Progress, 50, paused: true);
        }

        _rig.Play(ReportKind.Progress, 50);
        Watch(50, 80);

        Assert.Equal(80, _rig.Play(ReportKind.Stop, 80)!.PlayedSeconds);
    }

    [Fact]
    public void A_jump_ahead_or_back_adds_no_time_of_its_own()
    {
        _rig.Play(ReportKind.Start, 0);
        Watch(0, 20);
        _rig.Clock.Pass(2);
        _rig.Play(ReportKind.Progress, 300);
        _rig.Clock.Pass(2);
        _rig.Play(ReportKind.Progress, 30);
        Watch(30, 50);
        var done = _rig.Play(ReportKind.Stop, 50)!;

        Assert.Equal(42, done.PlayedSeconds);
        Assert.Equal(50, done.PositionSeconds);
    }

    [Fact]
    public void Two_people_each_get_the_session()
    {
        _rig.Play(ReportKind.Start, 0, users: ["u1"]);
        _rig.Clock.Pass(10);
        _rig.Play(ReportKind.Progress, 10, users: ["u1", "u2"]);
        Assert.Equal(2, _rig.Tracker.NowPlaying().Count);
        var done = _rig.Play(ReportKind.Stop, 10, users: ["u1", "u2"])!;

        Assert.Equal(["u1", "u2"], done.Users.Order());
    }

    [Fact]
    public void A_stop_without_a_session_and_a_lone_guess_are_ignored()
    {
        Assert.Null(_rig.Play(ReportKind.Progress, 10, automated: true));
        Assert.Null(_rig.Play(ReportKind.Stop, 10));
        Assert.Empty(_rig.Tracker.NowPlaying());
    }

    [Fact]
    public void A_session_without_a_stop_ends_after_a_while()
    {
        _rig.Play(ReportKind.Start, 30);
        var last = _rig.Clock.Now;
        _rig.Clock.Pass(600);
        Assert.Empty(_rig.Tracker.Sweep());
        _rig.Clock.Pass(600);
        Assert.Equal(last, Assert.Single(_rig.Tracker.Sweep()).EndedAt);
    }

    [Fact]
    public void A_second_start_ends_the_first()
    {
        _rig.Play(ReportKind.Start, 30);
        _rig.Clock.Pass(10);
        Assert.Equal(30, _rig.Play(ReportKind.Start, 0)!.PositionSeconds);
        Assert.Single(_rig.Tracker.NowPlaying());
    }

    [Fact]
    public void Never_longer_than_a_day()
    {
        _rig.Play(ReportKind.Start, 0);
        for (var i = 0; i < 1800; i++)
        {
            _rig.Clock.Pass(60);
            _rig.Play(ReportKind.Progress, (i + 1) * 60);
        }

        var done = _rig.Play(ReportKind.Stop, 108_000)!;

        Assert.Equal(TimeSpan.FromHours(24), done.EndedAt - done.StartedAt);
        Assert.Equal(86_400, done.PlayedSeconds);
    }
}
