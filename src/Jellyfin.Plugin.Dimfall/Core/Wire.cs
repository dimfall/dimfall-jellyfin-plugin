using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Dimfall.Core;

// The JSON between the plugin and Dimfall.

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

public sealed record ServerInfo(string Id, string Name, string Version, string Url);

public sealed record PairRequest(string Code, ServerInfo Server, string ApiKey, string PluginVersion);

public sealed record PairResponse(string Key, string? Name, bool KeepApiKey);

public sealed record Playing(string SessionId, string UserId, string ItemId, DateTimeOffset StartedAt);

public sealed record StatusRequest(
    DateTimeOffset SentAt,
    string ServerVersion,
    string PluginVersion,
    int Waiting,
    IReadOnlyList<Playing> Playing);

public sealed record StatusResponse(IReadOnlyList<string>? Users, string? MinPluginVersion, DateTimeOffset? ServerTime);

public sealed record EventResult(string Id, string Status, string? Code);

public sealed record EventsResponse(IReadOnlyList<EventResult>? Results);

public sealed record ProviderIds(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tmdb,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Imdb,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tvdb);

public sealed record ItemInfo(
    string Kind,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SeriesName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Season,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Episode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Year,
    ProviderIds ProviderIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProviderIds? SeriesProviderIds);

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

public sealed record MarkEvent(string Id, string Type, string UserId, string ItemId, DateTimeOffset At, ItemInfo Item);
