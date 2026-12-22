using System.Text.Json;
using Jellyfin.Plugin.Dimfall.Core;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Dimfall;

// What the admin filled in on the settings page.
public sealed record ConnectRequest(string? Url, string? Code, string? ServerUrl);

// What the settings page calls. Admins only.
[ApiController]
[Route("Dimfall")]
[Authorize(Policy = Policies.RequiresElevation)]
public class DimfallController(
    Store store,
    Pairing pairing,
    IAuthenticationManager authentication,
    IServerApplicationHost server) : ControllerBase
{
    [HttpGet("Status")]
    public ContentResult Status() => Json(StatusView.Of(store));

    [HttpGet("Address")]
    public ContentResult CheckAddress([FromQuery] string? url) =>
        Json(new { warning = Address.IsExposed(url) ? Messages.PlainHttp : null });

    [HttpPost("Connect")]
    public async Task<ContentResult> Connect([FromBody] ConnectRequest request)
    {
        var info = new ServerInfo(
            server.SystemId,
            server.FriendlyName,
            server.ApplicationVersionString,
            request.ServerUrl?.Trim().TrimEnd('/') ?? string.Empty);
        // Not the request's token: once Dimfall has the key, a closed browser tab must not stop us.
        return Json(await pairing
            .ConnectAsync(request.Url, request.Code, info, new ApiKeys(authentication), CancellationToken.None)
            .ConfigureAwait(false));
    }

    [HttpPost("Disconnect")]
    public async Task<ContentResult> Disconnect() =>
        Json(await pairing.DisconnectAsync(CancellationToken.None).ConfigureAwait(false));

    // Writes the JSON ourselves, so Jellyfin's own naming rules do not apply.
    private ContentResult Json(object value) => Content(JsonSerializer.Serialize(value, Wire.Json), "application/json");

    // Jellyfin's API keys, as Pairing needs them.
    private sealed class ApiKeys(IAuthenticationManager authentication) : IApiKeys
    {
        private const string Name = "Dimfall";

        public async Task<string> CreateAsync()
        {
            // CreateApiKey returns nothing: ours is the one that was not there before.
            var before = (await authentication.GetApiKeys().ConfigureAwait(false)).Select(k => k.AccessToken).ToHashSet();
            await authentication.CreateApiKey(Name).ConfigureAwait(false);
            var after = await authentication.GetApiKeys().ConfigureAwait(false);
            return after.First(k => k.AppName == Name && !before.Contains(k.AccessToken)).AccessToken;
        }

        public Task DeleteAsync(string key) => authentication.DeleteApiKey(key);
    }
}
