using Jellyfin.Plugin.Dimfall.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dimfall;

// Jellyfin calls this at startup. Everything is a singleton, so the web requests of the
// settings page and the background sender share the same store and pairing state.
public class Registrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        var version = typeof(Registrator).Assembly.GetName().Version!.ToString(3);
        serviceCollection.AddSingleton(new PluginInfo(version, () => applicationHost.ApplicationVersionString));
        serviceCollection.AddSingleton(services =>
        {
            var logger = services.GetRequiredService<ILogger<Store>>();
            return new Store(
                Plugin.DataFolder(services.GetRequiredService<IApplicationPaths>()),
                TimeProvider.System,
                e => logger.LogError(e, "Dimfall cannot use its data folder"));
        });
        serviceCollection.AddSingleton(_ => new DimfallClient(DimfallClient.DefaultHandler(), TimeProvider.System));
        serviceCollection.AddSingleton(_ => new Tracker(TimeProvider.System));
        serviceCollection.AddSingleton(services => new Recorder(services.GetRequiredService<Store>(), TimeProvider.System));
        serviceCollection.AddSingleton(services => new Sync(
            services.GetRequiredService<Store>(),
            services.GetRequiredService<DimfallClient>(),
            services.GetRequiredService<Tracker>(),
            services.GetRequiredService<PluginInfo>(),
            TimeProvider.System));
        serviceCollection.AddSingleton<Pairing>();
        serviceCollection.AddHostedService<JellyfinListener>();
    }
}
