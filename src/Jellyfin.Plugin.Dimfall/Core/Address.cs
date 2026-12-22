using System.Net;
using System.Net.Sockets;

namespace Jellyfin.Plugin.Dimfall.Core;

// Checks the addresses an admin types in.
public static class Address
{
    // An http or https address without a trailing slash, or null.
    public static string? Normalize(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri.AbsoluteUri.TrimEnd('/')
            : null;

    // Plain http to something that is not clearly on the local network.
    public static bool IsExposed(string? address) =>
        Normalize(address) is { } url && new Uri(url) is { Scheme: "http" } uri && !IsLocal(uri);

    private static bool IsLocal(Uri uri)
    {
        var host = uri.Host.Trim('[', ']').TrimEnd('.');
        if (!IPAddress.TryParse(host, out var ip))
        {
            // A name without a dot, or in a domain kept for home networks.
            return !host.Contains('.', StringComparison.Ordinal)
                || new[] { ".local", ".lan", ".home", ".internal", ".home.arpa", ".localhost" }
                    .Any(end => host.EndsWith(end, StringComparison.OrdinalIgnoreCase));
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || (b[0] & 0xfe) == 0xfc;
        }

        // 100.64.0.0/10 is what Tailscale and the like use.
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and < 128);
    }
}
