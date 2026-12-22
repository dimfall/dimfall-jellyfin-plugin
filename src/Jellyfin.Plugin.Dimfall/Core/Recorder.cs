using System.Text.Json;

namespace Jellyfin.Plugin.Dimfall.Core;

// Turns what happened into events in the queue, for linked people only.
public sealed class Recorder(Store store, TimeProvider clock)
{
    // One event for every linked person in the session. False when there is none.
    public bool Session(Finished finished)
    {
        var added = false;
        foreach (var user in Linked(finished.Users))
        {
            var id = Guid.CreateVersion7(clock.GetUtcNow()).ToString();
            var sent = new SessionEvent(
                id,
                "session",
                user,
                finished.ItemId,
                finished.EndedAt,
                finished.Item,
                finished.SessionId,
                finished.StartedAt,
                finished.EndedAt,
                finished.PositionSeconds,
                finished.PlayedSeconds,
                finished.RuntimeSeconds,
                finished.PlayedPercentage);
            store.Add(JsonSerializer.Serialize(sent, Wire.Json));
            added = true;
        }

        return added;
    }

    // One event for a mark by hand. False when that person is not linked, or when the mark is a copy
    // Jellyfin made itself. Only "played" is ever copied during a playback, so an unmark always counts.
    public bool Mark(string userId, string itemId, ItemInfo item, bool played, Func<bool>? isCopy = null)
    {
        if (!Linked([userId]).Any() || (played && isCopy?.Invoke() == true))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var sent = new MarkEvent(Guid.CreateVersion7(now).ToString(), played ? "marked" : "unmarked", userId, itemId, now, item);
        store.Add(JsonSerializer.Serialize(sent, Wire.Json));
        return true;
    }

    // Nobody is linked while there is no pairing.
    private IEnumerable<string> Linked(IEnumerable<string> users)
    {
        var state = store.State;
        return state.Key is null ? [] : users.Where(state.Users.Contains);
    }
}
