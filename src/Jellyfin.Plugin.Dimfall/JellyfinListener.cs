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

    // Films and episodes only.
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
        if (store.State.Key is null || sessionId is null || Describe(e.Item) is not { } item)
        {
            return;
        }

        var finished = tracker.Apply(new Report(
            kind,
            sessionId,
            Wire.Id(e.Item!.Id),
            item,
            [.. e.Users.Select(u => Wire.Id(u.Id))],
            e.PlaybackPositionTicks,
            e.Item.RunTimeTicks,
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
            && recorder.Mark(Wire.Id(e.UserId), Wire.Id(e.Item.Id), item, e.UserData.Played))
        {
            sync.Wake();
        }
    });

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
