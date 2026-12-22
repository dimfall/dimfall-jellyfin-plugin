using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.Dimfall.Tests;

public sealed class Clock : TimeProvider
{
    private long _ticks;

    public DateTimeOffset Now { get; set; } = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => Now;

    public override long GetTimestamp() => _ticks;

    public void Pass(double seconds)
    {
        Now = Now.AddSeconds(seconds);
        _ticks += (long)(seconds * TimeSpan.TicksPerSecond);
    }
}

// Stands in for Dimfall. Answers as the contract says unless a test says otherwise.
public sealed class FakeDimfall : HttpMessageHandler
{
    public const string Key = "dfp_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG";
    public const string OtherKey = "dfp_GFEDCBAzyxwvutsrqponmlkjihgfedcba9876543210";

    public List<(HttpMethod Method, string Path, string? Auth, string Body)> Calls { get; } = [];

    public List<string> Users { get; } = ["u1"];

    public Func<string, string, HttpResponseMessage?>? Override { get; set; }

    public static HttpResponseMessage Json(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Problem(int status, string code, int? retryAfter = null)
    {
        var response = Json(status, $"{{\"code\":\"{code}\"}}");
        if (retryAfter is { } seconds)
        {
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        }

        return response;
    }

    public IEnumerable<JsonNode> Sent(string path) =>
        Calls.Where(c => c.Path == path).Select(c => JsonNode.Parse(c.Body)!);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath.Split("/jellyfin/")[1];
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Add((request.Method, path, request.Headers.Authorization?.ToString(), body));
        if (Override?.Invoke(path, body) is { } response)
        {
            return response;
        }

        if (request.Method == HttpMethod.Delete)
        {
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        switch (path)
        {
            case "pair":
                return Json(200, $"{{\"key\":\"{Key}\",\"name\":\"Dimfall\",\"keepApiKey\":true}}");
            case "status":
                var users = string.Join(',', Users.Select(u => $"\"{u}\""));
                return Json(200, $"{{\"users\":[{users}],\"minPluginVersion\":\"0.1.0\"}}");
            default:
                var results = JsonNode.Parse(body)!["events"]!.AsArray()
                    .Select(e => $"{{\"id\":\"{e!["id"]}\",\"status\":\"accepted\"}}");
                return Json(200, $"{{\"results\":[{string.Join(',', results)}]}}");
        }
    }
}

public sealed class Keys : IApiKeys
{
    public List<string> Live { get; } = [];

    public Task<string> CreateAsync()
    {
        Live.Add("jellyfin-key-" + Live.Count);
        return Task.FromResult(Live[^1]);
    }

    public Task DeleteAsync(string key)
    {
        Live.Remove(key);
        return Task.CompletedTask;
    }
}

public sealed class Rig : IDisposable
{
    public const string Url = "https://dimfall.example";

    public static readonly ItemInfo Film = new("movie", "Alpha", null, null, null, 2001, new ProviderIds("101", null, null), null);

    public Rig()
    {
        Folder = Directory.CreateTempSubdirectory("dimfall-test").FullName;
        Start();
    }

    public string Folder { get; }

    public Clock Clock { get; } = new();

    public FakeDimfall Dimfall { get; } = new();

    public Keys Keys { get; } = new();

    public Store Store { get; private set; } = null!;

    public Tracker Tracker { get; private set; } = null!;

    public Recorder Recorder { get; private set; } = null!;

    public Sync Sync { get; private set; } = null!;

    public Pairing Pairing { get; private set; } = null!;

    // Also what a restart of Jellyfin does.
    public void Start()
    {
        var info = new PluginInfo("0.1.0", () => "10.11.11");
        var client = new DimfallClient(Dimfall, Clock);
        // As a normal stop does: what waits is written first.
        Store?.Dispose();
        Store = new Store(Folder, Clock);
        Tracker = new Tracker(Clock);
        Recorder = new Recorder(Store, Clock);
        Sync = new Sync(Store, client, Tracker, info, Clock);
        Pairing = new Pairing(Store, client, Sync, info);
    }

    public Task<Outcome> Connect(string url = Url) => Pairing.ConnectAsync(
        url,
        "CODE",
        new ServerInfo("s1", "Test", "10.11.11", "http://jellyfin:8096"),
        Keys,
        CancellationToken.None);

    // Paired, with the linked users known.
    public async Task Paired()
    {
        await Connect();
        await Run();
    }

    public Task<TimeSpan> Run() => Sync.RunAsync(CancellationToken.None);

    public void Mark(string user = "u1") => Assert.True(Recorder.Mark(user, "i1", Film, true));

    public Finished? Play(ReportKind kind, double position, bool paused = false, bool automated = false, params string[] users) =>
        Tracker.Apply(new Report(
            kind,
            "s1",
            "i1",
            Film,
            users.Length == 0 ? ["u1"] : users,
            (long)(position * TimeSpan.TicksPerSecond),
            400 * TimeSpan.TicksPerSecond,
            paused,
            automated,
            90));

    public void Dispose()
    {
        Store.Dispose();
        Directory.Delete(Folder, true);
    }
}
