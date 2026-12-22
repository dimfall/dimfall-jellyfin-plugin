using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.Dimfall.Core;

// Status 0 means no usable answer.
public sealed record Answer<T>(int Status, T? Body = default, string? Code = null, TimeSpan? RetryAfter = null)
    where T : class
{
    public bool Ok => Status is >= 200 and < 300;
}

// The only place that talks to the network, and only to the address the admin entered.
public sealed class DimfallClient(HttpMessageHandler handler, TimeProvider clock) : IDisposable
{
    private readonly HttpClient _http = new(handler) { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 1 << 20 };

    // dfp_ and 43 characters of base64url. Anything else could not even go in a header.
    public static bool IsKey(string? key) =>
        key is { Length: 47 }
        && key.StartsWith("dfp_", StringComparison.Ordinal)
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // No redirects, so the key never follows one to another host.
    public static HttpMessageHandler DefaultHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    public Task<Answer<PairResponse>> PairAsync(string url, PairRequest request, CancellationToken token) =>
        SendAsync<PairResponse>(HttpMethod.Post, url, "pair", null, JsonContent.Create(request, options: Wire.Json), token);

    public Task<Answer<object>> UnpairAsync(string url, string key, CancellationToken token) =>
        SendAsync<object>(HttpMethod.Delete, url, "pair", key, null, token);

    public Task<Answer<StatusResponse>> StatusAsync(string url, string key, StatusRequest request, CancellationToken token) =>
        SendAsync<StatusResponse>(HttpMethod.Post, url, "status", key, JsonContent.Create(request, options: Wire.Json), token);

    // The events are already JSON, as they wait in the queue.
    public Task<Answer<EventsResponse>> EventsAsync(string url, string key, IEnumerable<string> events, CancellationToken token) =>
        SendAsync<EventsResponse>(
            HttpMethod.Post,
            url,
            "events",
            key,
            new StringContent("{\"events\":[" + string.Join(',', events) + "]}", Encoding.UTF8, "application/json"),
            token);

    public void Dispose() => _http.Dispose();

    // Never throws for a network or server problem; the answer says what happened.
    private async Task<Answer<T>> SendAsync<T>(
        HttpMethod method,
        string url,
        string call,
        string? key,
        HttpContent? content,
        CancellationToken token)
        where T : class
    {
        if (key is not null && !IsKey(key))
        {
            return new Answer<T>(0, Code: "bad_key");
        }

        try
        {
            using var request = new HttpRequestMessage(method, $"{url}/api/v1/plugins/jellyfin/{call}") { Content = content };
            if (key is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }

            using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                if (status == (int)HttpStatusCode.NoContent)
                {
                    return new Answer<T>(status);
                }

                var body = Read<T>(text);
                // A 200 that is not ours, such as a web page at a wrong address.
                return body is null ? new Answer<T>(0, Code: "not_dimfall") : new Answer<T>(status, body);
            }

            var retry = response.Headers.RetryAfter;
            var wait = retry?.Delta ?? (retry?.Date - clock.GetUtcNow());
            return new Answer<T>(status, Code: Read<Problem>(text)?.Code, RetryAfter: wait);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UriFormatException or InvalidOperationException
            || (e is OperationCanceledException && !token.IsCancellationRequested))
        {
            return new Answer<T>(0);
        }
    }

    private static T? Read<T>(string text)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Wire.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Problem(string? Code);
}
