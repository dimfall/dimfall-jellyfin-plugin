using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Dimfall;

// The configuration stays empty: what we keep is secret and lives in the data folder.
public class Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
    : BasePlugin<BasePluginConfiguration>(applicationPaths, xmlSerializer), IHasWebPages
{
    public override string Name => "Dimfall";

    public override Guid Id => Guid.Parse("a9bc4e82-a0b2-4ccc-8f38-37c7a6d3c31e");

    public override string Description => "Sends what linked people watch to your Dimfall.";

    // Our keys and queue. The same folder as BasePlugin.DataFolderPath.
    public static string DataFolder(IApplicationPaths paths) =>
        Path.Combine(paths.PluginsPath, typeof(Plugin).Assembly.GetName().Name!);

    // Only our own folder. What fails to go is left for the admin.
    public override void OnUninstalling()
    {
        try
        {
            var folder = DataFolder(ApplicationPaths);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Uninstalling goes on.
        }

        base.OnUninstalling();
    }

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html" },
    ];
}
