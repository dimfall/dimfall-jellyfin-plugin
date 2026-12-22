using Jellyfin.Plugin.Dimfall.Core;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dimfall;

// Passes Jellyfin's events on to the logic, and runs the sending in the background.
// Jellyfin raises progress on the thread of the request that reported it, start and stop on a
// thread of their own, and saved user data on whatever thread saved it. All must return quickly.
public sealed class JellyfinListener(
    ISessionManager sessions,
    IUserDataManager userData,
    IServerConfigurationManager configuration,
    Store store,
    Tracker tracker,
    Recorder recorder,
    Sync sync,
    ILogger<JellyfinListener> logger) : BackgroundService
{
    // How often to look for sessions that never got a stop.
    private static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    // Listens before the loop starts, so nothing played meanwhile is missed.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // A newer plugin may have been installed since; the next status call decides.
        Safely(() => store.Update(s => s with { TooOld = false }));
        sessions.PlaybackStart += OnStart;
        sessions.PlaybackProgress += OnProgress;
        sessions.PlaybackStopped += OnStopped;
        userData.UserDataSaved += OnUserDataSaved;
        return base.StartAsync(cancellationToken);
    }

    // Stops listening first, so that nothing is added after the last sessions are written.
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        sessions.PlaybackStart -= OnStart;
        sessions.PlaybackProgress -= OnProgress;
        sessions.PlaybackStopped -= OnStopped;
        userData.UserDataSaved -= OnUserDataSaved;
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        // What is playing now would be forgotten over the restart.
        Safely(() =>
        {
            foreach (var finished in tracker.EndAll())
            {
                recorder.Session(finished);
            }

            store.Flush();
        });
    }

    // Ends abandoned sessions and sends the queue, then sleeps until there is something new.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = SweepEvery;
            try
            {
                foreach (var finished in tracker.Sweep())
                {
                    recorder.Session(finished);
                }

                var next = await sync.RunAsync(stoppingToken).ConfigureAwait(false);
                wait = next < wait ? next : wait;
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "Sending to Dimfall failed");
            }

            try
            {
                await sync.WaitAsync(wait, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static ProviderIds Providers(BaseItem? item) => new(
        item?.GetProviderId(MetadataProvider.Tmdb),
        item?.GetProviderId(MetadataProvider.Imdb),
        item?.GetProviderId(MetadataProvider.Tvdb));

    // What Dimfall needs to know of a film or an episode; null for everything else.
    private static ItemInfo? Describe(BaseItem? item) => item switch
    {
        Movie movie => new ItemInfo("movie", movie.Name, null, null, null, movie.ProductionYear, Providers(movie), null),
        Episode episode => new ItemInfo(
            "episode",
            episode.Name,
            episode.SeriesName,
            episode.ParentIndexNumber,
            episode.IndexNumber,
            episode.ProductionYear,
            Providers(episode),
            Providers(episode.Series)),
        _ => null,
    };

    private void OnStart(object? sender, PlaybackProgressEventArgs e) => OnPlayback(ReportKind.Start, e);

    private void OnProgress(object? sender, PlaybackProgressEventArgs e) => OnPlayback(ReportKind.Progress, e);

    private void OnStopped(object? sender, PlaybackStopEventArgs e) => OnPlayback(ReportKind.Stop, e);

    private void OnPlayback(ReportKind kind, PlaybackProgressEventArgs e) => Safely(() =>
    {
        var sessionId = e.Session?.Id ?? e.DeviceId;
        if (store.State.Key is null || sessionId is null || e.Item is not (Movie or Episode))
        {
            return;
        }

        var finished = tracker.Apply(new Report(
            kind,
            sessionId,
            Wire.Id(e.Item.Id),
            // Jellyfin guesses a position every second; those need no description.
            e.IsAutomated ? null : Describe(e.Item),
            [.. e.Users.Select(u => Wire.Id(u.Id))],
            e.PlaybackPositionTicks,
            // MediaInfo has the runtime of the version that is played.
            e.MediaInfo?.RunTimeTicks ?? e.Item.RunTimeTicks,
            e.IsPaused,
            e.IsAutomated,
            configuration.Configuration.MaxResumePct));
        var recorded = finished is not null && recorder.Session(finished);
        if (recorded || kind == ReportKind.Start)
        {
            sync.Wake(status: kind == ReportKind.Start);
        }
    });

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e) => Safely(() =>
    {
        if (e.SaveReason == UserDataSaveReason.TogglePlayed && Describe(e.Item) is { } item
            && !CopiedDuringPlayback(e.Item, e.UserId)
            && recorder.Mark(Wire.Id(e.UserId), Wire.Id(e.Item.Id), item, e.UserData.Played))
        {
            sync.Wake();
        }
    });

    // Jellyfin 12 copies "played" to the other versions of a film on every report of a playback,
    // as if someone marked them by hand. So while this person plays any version of it, or just
    // stopped, a mark on one of them is that copy and not theirs.
    private bool CopiedDuringPlayback(BaseItem item, Guid userId)
    {
        if (item is not Video video)
        {
            return false;
        }

        var versions = video.GetMediaSources(false).Select(s => Wire.Id(s.Id)).ToHashSet();
        if (versions.Count < 2)
        {
            return false;
        }

        // Jellyfin's own sessions too: it can copy before we have seen the playback ourselves.
        return tracker.IsPlaying(Wire.Id(userId), versions)
            || sessions.Sessions.Any(s => s.NowPlayingItem is { } playing
                && versions.Contains(Wire.Id(playing.Id))
                && (s.UserId == userId || s.AdditionalUsers.Any(u => u.UserId == userId)));
    }

    // Our trouble must not reach Jellyfin's playback.
    private void Safely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            logger.LogError(e, "Dimfall could not handle an event");
        }
    }
}
