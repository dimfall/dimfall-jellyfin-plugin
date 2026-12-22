namespace Jellyfin.Plugin.Dimfall.Tests;

public sealed class PairingTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task Pairing_keeps_both_keys()
    {
        Assert.True((await _rig.Connect(Rig.Url + "/")).Ok);

        Assert.Equal(Rig.Url, _rig.Store.State.Url);
        Assert.Equal(FakeDimfall.Key, _rig.Store.State.Key);
        Assert.Single(_rig.Keys.Live);
        var sent = _rig.Dimfall.Sent("pair").Single();
        Assert.Equal("jellyfin-key-0", (string?)sent["apiKey"]);
        Assert.Equal("http://jellyfin:8096", (string?)sent["server"]!["url"]);
        Assert.Null(_rig.Dimfall.Calls.Single().Auth);
    }

    [Fact]
    public async Task A_key_Dimfall_does_not_want_is_deleted()
    {
        _rig.Dimfall.Override = (_, _) => FakeDimfall.Json(200, $"{{\"key\":\"{FakeDimfall.Key}\",\"name\":\"Dimfall\",\"keepApiKey\":false}}");
        Assert.True((await _rig.Connect()).Ok);
        Assert.Empty(_rig.Keys.Live);
    }

    [Theory]
    [InlineData(400, "invalid_request", "did not understand")]
    [InlineData(403, "pairing_code_invalid", "wrong, used or expired")]
    [InlineData(422, "server_unreachable", "could not reach Jellyfin")]
    [InlineData(422, "server_mismatch", "Another Jellyfin server")]
    [InlineData(422, "server_key_refused", "refused Dimfall")]
    [InlineData(422, "server_url_blocked", "not allowed to call")]
    [InlineData(422, "server_moved", "at another address")]
    [InlineData(429, "rate_limited", "Wait 2 minute(s)")]
    [InlineData(404, "not_found", "Public instances")]
    [InlineData(500, "x", "has a problem")]
    [InlineData(302, "x", "redirects")]
    [InlineData(200, "x", "has")]
    public async Task Each_refusal_is_explained_and_leaves_nothing_behind(int status, string code, string words)
    {
        _rig.Dimfall.Override = (_, _) => status == 200
            ? FakeDimfall.Json(200, "<html>has</html>")
            : FakeDimfall.Problem(status, code, status == 429 ? 90 : null);
        var outcome = await _rig.Connect();

        Assert.False(outcome.Ok);
        Assert.Contains(status == 200 ? "not from Dimfall" : words, outcome.Message);
        Assert.Empty(_rig.Keys.Live);
        Assert.Null(_rig.Store.State.Key);
    }

    [Fact]
    public async Task No_answer_is_explained()
    {
        _rig.Dimfall.Override = (_, _) => throw new HttpRequestException("down");
        Assert.Contains("could not be reached", (await _rig.Connect()).Message);
        Assert.Empty(_rig.Keys.Live);
    }

    [Theory]
    [InlineData("dimfall.example")]
    [InlineData("ftp://dimfall.example")]
    [InlineData("https://user:pass@dimfall.example")]
    public async Task A_bad_address_is_refused_before_anything(string address)
    {
        Assert.False((await _rig.Connect(address)).Ok);
        Assert.Empty(_rig.Dimfall.Calls);
    }

    [Fact]
    public async Task Pairing_with_another_Dimfall_says_the_earlier_key_still_works()
    {
        Assert.Equal("Connected.", (await _rig.Connect()).Message);
        Assert.Equal("Connected.", (await _rig.Connect()).Message);
        Assert.Contains($"earlier Dimfall at {Rig.Url} can still read", (await _rig.Connect("https://other.example")).Message);
        await _rig.Pairing.DisconnectAsync(CancellationToken.None);
        Assert.Contains("earlier Dimfall at https://other.example", (await _rig.Connect()).Message);
    }

    [Fact]
    public async Task An_answer_to_the_old_pairing_changes_nothing()
    {
        await _rig.Paired();
        _rig.Dimfall.Override = (path, _) =>
        {
            if (path != "status")
            {
                return null;
            }

            // The admin pairs with another Dimfall while this call is under way.
            _rig.Dimfall.Override = (p, _) => p == "pair"
                ? FakeDimfall.Json(200, $"{{\"key\":\"{FakeDimfall.OtherKey}\",\"name\":\"Dimfall\",\"keepApiKey\":true}}")
                : null;
            _rig.Connect("https://other.example").GetAwaiter().GetResult();
            return FakeDimfall.Problem(500, "x");
        };
        _rig.Sync.Wake(status: true);
        await _rig.Run();
        await _rig.Run();

        Assert.Null(_rig.Store.State.Problem);
        Assert.Equal(["u1"], _rig.Store.State.Users);
    }

    [Fact]
    public async Task Disconnecting_tells_Dimfall_and_forgets()
    {
        await _rig.Paired();
        _rig.Mark();
        var outcome = await _rig.Pairing.DisconnectAsync(CancellationToken.None);

        Assert.Equal(Messages.Disconnected, outcome.Message);
        Assert.Equal((HttpMethod.Delete, "pair", "Bearer " + FakeDimfall.Key), (_rig.Dimfall.Calls.Last().Method, _rig.Dimfall.Calls.Last().Path, _rig.Dimfall.Calls.Last().Auth));
        Assert.Null(_rig.Store.State.Key);
        Assert.Equal(0, _rig.Store.Count);
        Assert.DoesNotContain(FakeDimfall.Key, File.ReadAllText(Path.Combine(_rig.Folder, "state.json")));
    }

    [Fact]
    public async Task Disconnecting_works_without_Dimfall()
    {
        await _rig.Paired();
        _rig.Dimfall.Override = (_, _) => throw new HttpRequestException("down");

        Assert.Equal(Messages.DisconnectedUntold, (await _rig.Pairing.DisconnectAsync(CancellationToken.None)).Message);
        Assert.Null(_rig.Store.State.Key);
    }

    [Theory]
    [InlineData("http://dimfall.example.com", true)]
    [InlineData("http://8.8.8.8:8080", true)]
    [InlineData("https://dimfall.example.com", false)]
    [InlineData("http://192.168.1.10", false)]
    [InlineData("http://172.20.0.2:8080", false)]
    [InlineData("http://10.0.0.2", false)]
    [InlineData("http://100.100.1.1", false)]
    [InlineData("http://[::1]:8080", false)]
    [InlineData("http://[fd00::2]", false)]
    [InlineData("http://dimfall:8080", false)]
    [InlineData("http://dimfall.local", false)]
    public void Plain_http_outside_a_private_network_is_warned_about(string url, bool warned) =>
        Assert.Equal(warned, Address.IsExposed(url));

    [Fact]
    public async Task The_status_line_holds_no_secret()
    {
        await _rig.Paired();
        var view = System.Text.Json.JsonSerializer.Serialize(StatusView.Of(_rig.Store.State, 0), Wire.Json);

        Assert.Contains("Connected to Dimfall.", view);
        Assert.DoesNotContain("dfp_", view);
        Assert.DoesNotContain("jellyfin-key", view);
    }
}
