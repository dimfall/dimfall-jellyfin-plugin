using System.Globalization;

namespace Jellyfin.Plugin.Dimfall.Core;

// What the settings page shows. Holds no secret.
public sealed record StatusView(bool Paired, string? Url, string Line, IReadOnlyList<string> Warnings)
{
    public static StatusView Of(Store store) =>
        store.Unusable
            ? new StatusView(false, null, Messages.NoFolder(store.Folder), [])
            : Of(store.State, store.Count, store.Failing ? Messages.FolderTrouble(store.Folder) : null);

    // The line about the connection, and what the admin should do something about.
    public static StatusView Of(State state, int waiting, string? trouble = null)
    {
        if (state.Key is null)
        {
            return new StatusView(false, null, "Not connected.", trouble is null ? [] : [trouble]);
        }

        var name = state.Name ?? "Dimfall";
        var line = state.Revoked
            ? $"No longer connected. {name} refused the plugin's key: enter a new code to connect again."
            : state.TooOld
                ? $"{name} needs a newer version of this plugin. Update it and restart Jellyfin."
                : state.Problem ?? $"Connected to {name}.";
        var last = state.LastSentAt is { } at
            ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
            : "none yet";
        line += $" Last event sent: {last}. Waiting: {waiting.ToString(CultureInfo.InvariantCulture)}.";

        List<string> warnings = trouble is null ? [] : [trouble];
        if (Math.Abs(state.ClockSkewSeconds) > 300)
        {
            var minutes = ((int)Math.Round(Math.Abs(state.ClockSkewSeconds) / 60)).ToString(CultureInfo.InvariantCulture);
            warnings.Add($"The clocks of Jellyfin and {name} are {minutes} minutes apart. Set both to the right time.");
        }

        if (Address.IsExposed(state.Url))
        {
            warnings.Add(Messages.PlainHttp);
        }

        return new StatusView(true, state.Url, line, warnings);
    }
}
