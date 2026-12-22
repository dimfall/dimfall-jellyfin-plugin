using Jellyfin.Plugin.Dimfall.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Dimfall;

public class Registrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        var version = typeof(Registrator).Assembly.GetName().Version!.ToString(3);
        serviceCollection.AddSingleton(new PluginInfo(version, () => applicationHost.ApplicationVersionString));
        // The same folder as BasePlugin.DataFolderPath.
        serviceCollection.AddSingleton(services => new Store(
            Path.Combine(services.GetRequiredService<IApplicationPaths>().PluginsPath, typeof(Registrator).Assembly.GetName().Name!),
            TimeProvider.System));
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
