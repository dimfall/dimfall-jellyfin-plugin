using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Dimfall.Core;

// How both sides write JSON and IDs.
public static class Wire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new UtcTime() } };

    // Jellyfin IDs travel without dashes and in lower case.
    public static string Id(Guid id) => id.ToString("N");

    public static string Id(string id) => id.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    // Times go out in UTC, written with a Z.
    private sealed class UtcTime : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDateTimeOffset();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
    }
}

// Which Jellyfin is pairing, and the address Dimfall can reach it on.
public sealed record ServerInfo(string Id, string Name, string Version, string Url);

// Trades the admin's code and a Jellyfin API key for the plugin's own key.
public sealed record PairRequest(string Code, ServerInfo Server, string ApiKey, string PluginVersion);

// KeepApiKey false means Dimfall has a key already, so the new one can go.
public sealed record PairResponse(string Key, string? Name, bool KeepApiKey);

// One person playing one item right now.
public sealed record Playing(string SessionId, string UserId, string ItemId, DateTimeOffset StartedAt);

// The regular sign of life: versions, how much waits and what is playing.
public sealed record StatusRequest(
    DateTimeOffset SentAt,
    string ServerVersion,
    string PluginVersion,
    int Waiting,
    IReadOnlyList<Playing> Playing);

// Dimfall's answer: whose watching to send, and the oldest plugin it accepts.
public sealed record StatusResponse(IReadOnlyList<string>? Users, string? MinPluginVersion, DateTimeOffset? ServerTime);

// What Dimfall did with one event: accepted or refused, else it is sent again.
public sealed record EventResult(string Id, string Status, string? Code);

// One result for every event in a batch.
public sealed record EventsResponse(IReadOnlyList<EventResult>? Results);

// The IDs Dimfall matches a title by. Missing ones are left out.
public sealed record ProviderIds(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tmdb,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Imdb,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tvdb);

// A film or an episode as Jellyfin knows it.
public sealed record ItemInfo(
    string Kind,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SeriesName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Season,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Episode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Year,
    ProviderIds ProviderIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProviderIds? SeriesProviderIds);

// One person's finished playback.
public sealed record SessionEvent(
    string Id,
    string Type,
    string UserId,
    string ItemId,
    DateTimeOffset At,
    ItemInfo Item,
    string SessionId,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    long? PositionSeconds,
    long PlayedSeconds,
    long? RuntimeSeconds,
    int PlayedPercentage);

// Something marked or unmarked as watched by hand.
public sealed record MarkEvent(string Id, string Type, string UserId, string ItemId, DateTimeOffset At, ItemInfo Item);
