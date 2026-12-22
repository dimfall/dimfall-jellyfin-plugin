namespace Jellyfin.Plugin.Dimfall.Tests;

// Faults a second code review found.
public sealed class SecondReviewTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task Connecting_while_the_disk_refuses_says_so()
    {
        Directory.CreateDirectory(Path.Combine(_rig.Folder, "state.json"));

        var outcome = await _rig.Connect();

        Assert.True(outcome.Ok);
        Assert.Contains("could not be saved", outcome.Message);
    }

    [Theory]
    [InlineData("dfp_short")]
    [InlineData("dfp_0123456789abcdefghijklmnopqrstuvwxyzABCDE\\nG")]
    public async Task A_malformed_key_from_Dimfall_is_not_taken(string key)
    {
        _rig.Dimfall.Override = (_, _) => FakeDimfall.Json(200, $"{{\"key\":\"{key}\",\"name\":\"Dimfall\",\"keepApiKey\":true}}");

        var outcome = await _rig.Connect();

        Assert.False(outcome.Ok);
        Assert.Null(_rig.Store.State.Key);
        Assert.Empty(_rig.Keys.Live);
    }

    [Fact]
    public async Task A_malformed_stored_key_is_a_failure_with_pauses_and_no_call()
    {
        await _rig.Paired();
        _rig.Store.Update(s => s with { Key = "dfp_\r\nbroken" });
        _rig.Mark();
        _rig.Dimfall.Calls.Clear();

        var first = await _rig.Run();
        _rig.Clock.Pass(first.TotalSeconds);
        var second = await _rig.Run();

        Assert.True(second > first);
        Assert.Empty(_rig.Dimfall.Calls);
        Assert.Contains("damaged", _rig.Store.State.Problem);
        Assert.True((await _rig.Pairing.DisconnectAsync(CancellationToken.None)).Ok);
    }

    [Theory]
    [InlineData("{\"results\":[null]}")]
    [InlineData("{\"results\":[{\"id\":null,\"status\":\"accepted\"}]}")]
    public async Task A_null_in_the_results_is_an_ordinary_failure(string body)
    {
        await _rig.Paired();
        _rig.Dimfall.Override = (path, _) => path == "events" ? FakeDimfall.Json(200, body) : null;
        _rig.Mark();

        var pause = await _rig.Run();

        Assert.Equal(Sync.FirstPause, pause);
        Assert.Equal(1, _rig.Store.Count);
    }

    [Fact]
    public async Task A_null_among_the_users_is_left_out()
    {
        _rig.Dimfall.Override = (path, _) => path == "status" ? FakeDimfall.Json(200, "{\"users\":[null,\"u1\"]}") : null;

        await _rig.Paired();

        Assert.Equal(["u1"], _rig.Store.State.Users);
    }

    [Fact]
    public async Task Uninstalling_removes_the_keys_first_and_tries_the_folder_again()
    {
        await _rig.Paired();
        var folder = Path.Combine(_rig.Folder, "data");
        Directory.CreateDirectory(folder);
        var state = Path.Combine(folder, "state.json");
        File.WriteAllText(state, "secret");
        var tries = 0;

        var gone = Store.Erase(folder, path =>
        {
            Assert.False(File.Exists(state));
            if (++tries == 1)
            {
                throw new IOException("in use");
            }

            Directory.Delete(path, true);
        });

        Assert.True(gone);
        Assert.Equal(2, tries);
    }

    [Fact]
    public void Uninstalling_says_when_something_is_left()
    {
        var folder = Path.Combine(_rig.Folder, "data");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "state.json"), "secret");

        Assert.False(Store.Erase(folder, _ => throw new UnauthorizedAccessException()));
        Assert.False(File.Exists(Path.Combine(folder, "state.json")));
    }
}
