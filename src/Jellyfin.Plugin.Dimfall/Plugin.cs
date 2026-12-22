using Jellyfin.Plugin.Dimfall.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dimfall;

// The configuration stays empty: what we keep is secret and lives in the data folder.
public class Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer, ILogger<Plugin> logger)
    : BasePlugin<BasePluginConfiguration>(applicationPaths, xmlSerializer), IHasWebPages
{
    public override string Name => "Dimfall";

    public override Guid Id => Guid.Parse("a9bc4e82-a0b2-4ccc-8f38-37c7a6d3c31e");

    public override string Description => "Sends what linked people watch to your Dimfall.";

    // Our keys and queue. The same folder as BasePlugin.DataFolderPath.
    public static string DataFolder(IApplicationPaths paths) =>
        Path.Combine(paths.PluginsPath, typeof(Plugin).Assembly.GetName().Name!);

    // Only our own folder. What fails to go is left for the admin, who finds it in the log.
    public override void OnUninstalling()
    {
        var folder = DataFolder(ApplicationPaths);
        if (!Store.Erase(folder))
        {
            logger.LogWarning("Dimfall could not remove all of its data folder. Remove {Folder} by hand", folder);
        }

        base.OnUninstalling();
    }

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html" },
    ];
}
