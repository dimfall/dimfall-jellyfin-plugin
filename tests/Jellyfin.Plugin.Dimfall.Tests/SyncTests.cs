using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.Dimfall.Tests;

public sealed class SyncTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    private async Task Answering(Func<string, string, HttpResponseMessage?> answer)
    {
        await _rig.Paired();
        _rig.Dimfall.Calls.Clear();
        _rig.Dimfall.Override = answer;
        _rig.Mark();
    }

    private int Sends => _rig.Dimfall.Sent("events").Count();

    [Fact]
    public async Task A_session_goes_out_as_the_contract_has_it()
    {
        await _rig.Paired();
        _rig.Play(ReportKind.Start, 0);
        _rig.Clock.Pass(10);
        Assert.True(_rig.Recorder.Session(_rig.Play(ReportKind.Stop, 10)!));
        await _rig.Run();

        var call = _rig.Dimfall.Calls.Last();
        Assert.Equal("Bearer " + FakeDimfall.Key, call.Auth);
        var sent = JsonNode.Parse(call.Body)!["events"]![0]!.AsObject();
        Assert.Equal(
            ["id", "type", "userId", "itemId", "at", "item", "sessionId", "startedAt", "endedAt", "positionSeconds", "playedSeconds", "runtimeSeconds", "playedPercentage"],
            sent.Select(p => p.Key));
        Assert.Equal("session", (string?)sent["type"]);
        Assert.Equal("2026-01-10T12:00:10.000Z", (string?)sent["at"]);
        Assert.Equal((string?)sent["at"], (string?)sent["endedAt"]);
        Assert.Equal("101", (string?)sent["item"]!["providerIds"]!["tmdb"]);
        Assert.Equal('7', ((string)sent["id"]!)[14]);
        Assert.Equal(0, _rig.Store.Count);
        Assert.Equal(_rig.Clock.Now, _rig.Store.State.LastSentAt);
    }

    [Fact]
    public async Task Someone_who_is_not_linked_is_never_sent()
    {
        await _rig.Paired();
        Assert.False(_rig.Recorder.Mark("u9", "i1", Rig.Film, true));
        _rig.Play(ReportKind.Start, 0, users: ["u9"]);
        _rig.Sync.Wake(status: true);
        await _rig.Run();
        Assert.False(_rig.Recorder.Session(_rig.Play(ReportKind.Stop, 1, users: ["u9"])!));
        await _rig.Run();

        Assert.DoesNotContain(_rig.Dimfall.Calls, c => c.Body.Contains("u9"));
    }

    [Fact]
    public async Task Someone_unlinked_while_an_event_waits_is_not_sent()
    {
        await _rig.Paired();
        _rig.Mark();
        _rig.Dimfall.Users.Clear();
        _rig.Sync.Wake(status: true);
        await _rig.Run();

        Assert.Equal(0, _rig.Store.Count);
        Assert.Equal(0, Sends);
    }

    [Fact]
    public async Task Refused_events_leave_the_queue_too()
    {
        await Answering((path, body) => path != "events" ? null : FakeDimfall.Json(
            200,
            $"{{\"results\":[{{\"id\":\"{JsonNode.Parse(body)!["events"]![0]!["id"]}\",\"status\":\"refused\",\"code\":\"too_old\"}}]}}"));
        await _rig.Run();

        Assert.Equal(0, _rig.Store.Count);
        Assert.Null(_rig.Store.State.LastSentAt);
    }

    [Fact]
    public async Task At_most_a_hundred_at_a_time()
    {
        await _rig.Paired();
        for (var i = 0; i < 250; i++)
        {
            _rig.Mark();
        }

        await _rig.Run();

        Assert.Equal([100, 100, 50], _rig.Dimfall.Sent("events").Select(b => b["events"]!.AsArray().Count));
        Assert.Equal(0, _rig.Store.Count);
    }

    [Fact]
    public async Task No_call_is_larger_than_256_kB()
    {
        await _rig.Paired();
        var big = Rig.Film with { Name = new string('x', 100_000) };
        for (var i = 0; i < 5; i++)
        {
            _rig.Recorder.Mark("u1", "i1", big, true);
        }

        await _rig.Run();

        Assert.All(_rig.Dimfall.Calls.Where(c => c.Path == "events"), c => Assert.True(c.Body.Length <= Sync.BatchBytes));
        Assert.Equal(0, _rig.Store.Count);
    }

    [Fact]
    public async Task Too_large_halves_the_batch_and_drops_a_single_event_that_still_is()
    {
        await _rig.Paired();
        for (var i = 0; i < 8; i++)
        {
            _rig.Mark();
        }

        _rig.Dimfall.Override = (path, _) => path == "events" ? FakeDimfall.Problem(413, "too_large") : null;
        await _rig.Run();

        Assert.Equal([8, 4, 2, 1], _rig.Dimfall.Sent("events").Take(4).Select(b => b["events"]!.AsArray().Count));
        Assert.Equal(0, _rig.Store.Count);
    }

    [Fact]
    public async Task A_dead_key_stops_everything_and_keeps_the_queue()
    {
        await Answering((_, _) => FakeDimfall.Problem(401, "plugin_key_invalid"));
        await _rig.Run();
        _rig.Clock.Pass(3600);
        await _rig.Run();

        Assert.True(_rig.Store.State.Revoked);
        Assert.Equal(1, _rig.Store.Count);
        Assert.Single(_rig.Dimfall.Calls);
        Assert.StartsWith("No longer connected", StatusView.Of(_rig.Store.State, 1).Line);
    }

    [Fact]
    public async Task Pairing_again_with_the_same_Dimfall_sends_what_waited()
    {
        await Answering((_, _) => FakeDimfall.Problem(401, "plugin_key_invalid"));
        await _rig.Run();
        _rig.Dimfall.Override = null;
        _rig.Dimfall.Calls.Clear();
        await _rig.Connect();
        await _rig.Run();

        Assert.Equal(0, _rig.Store.Count);
        Assert.Equal(1, Sends);
    }

    [Fact]
    public async Task Pairing_with_another_Dimfall_empties_the_queue()
    {
        await Answering((_, _) => FakeDimfall.Problem(401, "plugin_key_invalid"));
        await _rig.Run();
        _rig.Dimfall.Override = null;
        await _rig.Connect("https://other.example");

        Assert.Equal(0, _rig.Store.Count);
        Assert.Empty(_rig.Store.State.Users);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(0)]
    public async Task Trouble_is_tried_again_with_growing_pauses(int status)
    {
        await Answering((_, _) => status == 0 ? throw new HttpRequestException("down") : FakeDimfall.Problem(status, "x"));
        double[] pauses = [5, 10, 20, 40, 80, 160, 300, 300];
        foreach (var pause in pauses)
        {
            Assert.Equal(pause, (await _rig.Run()).TotalSeconds);
            var calls = _rig.Dimfall.Calls.Count;
            _rig.Sync.Wake(status: true);
            _rig.Clock.Pass(pause - 1);
            await _rig.Run();
            Assert.Equal(calls, _rig.Dimfall.Calls.Count);
            _rig.Clock.Pass(1);
        }

        Assert.Equal(1, _rig.Store.Count);
        _rig.Dimfall.Override = null;
        await _rig.Run();
        Assert.Equal(0, _rig.Store.Count);
        Assert.Null(_rig.Store.State.Problem);
    }

    [Fact]
    public async Task Retry_After_of_a_day_is_cut_to_an_hour()
    {
        await Answering((_, _) => FakeDimfall.Problem(429, "rate_limited", 86_400));
        Assert.Equal(3600, Sync.Pause(1, TimeSpan.FromDays(1)).TotalSeconds);
        await _rig.Run();
        var calls = _rig.Dimfall.Calls.Count;
        _rig.Dimfall.Override = null;
        _rig.Clock.Pass(3600);
        await _rig.Run();
        Assert.True(_rig.Dimfall.Calls.Count > calls);
    }

    [Fact]
    public async Task Retry_After_is_honoured()
    {
        await Answering((_, _) => FakeDimfall.Problem(429, "rate_limited", 120));
        Assert.Equal(120, (await _rig.Run()).TotalSeconds);
    }

    [Fact]
    public async Task Too_old_stops_events_keeps_them_and_keeps_asking_for_status()
    {
        await Answering((path, _) => path == "events" ? FakeDimfall.Problem(426, "plugin_too_old") : null);
        await _rig.Run();
        await _rig.Run();

        Assert.True(_rig.Store.State.TooOld);
        Assert.Equal(1, Sends);
        Assert.Equal(1, _rig.Store.Count);

        _rig.Dimfall.Override = null;
        _rig.Clock.Pass(300);
        await _rig.Run();
        Assert.Equal(0, _rig.Store.Count);
    }

    [Fact]
    public async Task A_higher_minimum_version_in_the_status_stops_events()
    {
        await Answering((path, _) => path == "status" ? FakeDimfall.Json(200, "{\"users\":[\"u1\"],\"minPluginVersion\":\"0.2.0\"}") : null);
        _rig.Sync.Wake(status: true);
        await _rig.Run();

        Assert.True(_rig.Store.State.TooOld);
        Assert.Equal(0, Sends);
    }

    [Fact]
    public async Task Status_tells_what_plays_and_normalises_ids_and_reports_the_clock()
    {
        await _rig.Paired();
        _rig.Dimfall.Override = (path, _) => path == "status"
            ? FakeDimfall.Json(200, $"{{\"users\":[\"AB-CD\",\"u1\"],\"serverTime\":\"{_rig.Clock.Now.AddMinutes(10):O}\",\"new\":1}}")
            : null;
        _rig.Play(ReportKind.Start, 0);
        _rig.Sync.Wake(status: true);
        await _rig.Run();

        var sent = _rig.Dimfall.Sent("status").Last();
        Assert.Equal("i1", (string?)sent["playing"]![0]!["itemId"]);
        Assert.Equal(["abcd", "u1"], _rig.Store.State.Users);
        Assert.Contains("10 minutes apart", StatusView.Of(_rig.Store.State, 0).Warnings.Single());
    }

    [Fact]
    public async Task Status_comes_every_five_minutes()
    {
        await _rig.Paired();
        _rig.Clock.Pass(299);
        await _rig.Run();
        Assert.Single(_rig.Dimfall.Sent("status"));
        _rig.Clock.Pass(1);
        await _rig.Run();
        Assert.Equal(2, _rig.Dimfall.Sent("status").Count());
    }
}
