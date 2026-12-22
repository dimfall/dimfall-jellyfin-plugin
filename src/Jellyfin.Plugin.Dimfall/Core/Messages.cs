using System.Globalization;

namespace Jellyfin.Plugin.Dimfall.Core;

// What the admin reads: what is wrong and what to do about it.
public static class Messages
{
    public const string BadAddress = "Enter Dimfall's address, starting with http:// or https://.";
    public const string BadServerAddress = "Enter the address Dimfall can reach Jellyfin on, starting with http:// or https://.";
    public const string NoCode = "Enter the code from Dimfall: Manage, Media servers.";
    public const string PlainHttp = "This address uses plain http outside a private network, so the keys travel unprotected. Use https if you can.";
    public const string Disconnected = "Disconnected. Dimfall may still read this server with the API key named Dimfall; to stop that, remove the server in Dimfall and delete the key under Dashboard, API Keys.";
    public const string DisconnectedUntold = "Disconnected here, but Dimfall could not be told. Disconnect the plugin in Dimfall too: Manage, Media servers.";
    public const string NotSaved = "But this could not be saved, so a restart may bring the connection back. The plugin keeps trying.";

    public const string ConnectionNotSaved = "But this could not be saved, so a restart may lose the connection. The plugin keeps trying.";

    public static string Connected(string? earlier) => earlier is null
        ? "Connected."
        : $"Connected. The earlier Dimfall at {earlier} can still read Jellyfin with its API key until you delete that key under Dashboard, API Keys.";

    public static string NoFolder(string folder) =>
        $"The plugin cannot use its data folder {folder}, so nothing is kept. Give Jellyfin read and write access to it and restart Jellyfin.";

    public static string FolderTrouble(string folder) =>
        $"The plugin could not write to its data folder {folder}. What waits may be lost when Jellyfin restarts.";

    public static string Pairing(int status, string? code, TimeSpan? retryAfter) => (status, code) switch
    {
        (_, "pairing_code_invalid") => "The code is wrong, used or expired. Ask Dimfall for a new one: Manage, Media servers.",
        (_, "server_unreachable") => "Dimfall could not reach Jellyfin. Check the Jellyfin address below as seen from Dimfall, then try the same code again.",
        (_, "server_mismatch") => "Another Jellyfin server answered at the Jellyfin address. Correct that address, then try the same code again.",
        (_, "server_key_refused") => "Jellyfin refused Dimfall at that address. Check the Jellyfin address and any proxy in between, then try the same code again.",
        (_, "server_url_blocked") => "Dimfall is not allowed to call that Jellyfin address. Use another address, or allow it in Dimfall's settings for outgoing requests, then try the same code again.",
        (_, "server_moved") => "Dimfall knows this Jellyfin server at another address, and that address did not answer or refused the check. Use the address Dimfall already has, or correct it in Dimfall first, then try the same code again.",
        (_, "invalid_request") => "Dimfall did not understand the request. Update both Dimfall and this plugin.",
        (429, _) => "Too many attempts. " + (retryAfter is { } wait
            ? $"Wait {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes)).ToString(CultureInfo.InvariantCulture)} minute(s), then try again."
            : "Wait a while, then try again."),
        (404, _) => "There is nothing to pair with at that address. Check Dimfall's address. Public instances do not take plugins.",
        (426, _) => "Dimfall needs a newer version of this plugin. Update it, restart Jellyfin and try again.",
        _ => Trouble(status, code),
    };

    public static string Trouble(int status, string? code) => status switch
    {
        0 when code == "bad_key" => "The stored key is damaged. Disconnect, then connect again with a new code.",
        0 when code == "not_dimfall" => "The answer at that address is not from Dimfall. Check Dimfall's address.",
        0 => "Dimfall could not be reached. Check the address and that Dimfall is running.",
        >= 300 and < 400 => "Dimfall's address redirects elsewhere. Enter the address it ends up at, often the https one.",
        404 => "Dimfall does not know this call. Check the address and that Dimfall is up to date.",
        429 => "Dimfall asked to slow down. The plugin tries again by itself.",
        >= 500 => $"Dimfall has a problem ({status.ToString(CultureInfo.InvariantCulture)}). The plugin tries again by itself.",
        _ => $"Dimfall answered with an error ({status.ToString(CultureInfo.InvariantCulture)}). Check the address and Dimfall's log.",
    };
}
