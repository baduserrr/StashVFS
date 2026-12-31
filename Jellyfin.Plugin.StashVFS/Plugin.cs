using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class PluginConfiguration : BasePluginConfiguration
{
    public string StashUrl { get; set; } = "http://localhost:9999";
    public string ApiKey { get; set; } = "";
    public string SpecialTag { get; set; } = "Special";
    public string ExtraTag { get; set; } = "Extra";
    public string TrailerTag { get; set; } = "Trailer";
    public bool PerformerPosters { get; set; }
    public bool StashOnlyArtists { get; set; } = true;
    public bool ScanAfterSync { get; set; } = true;
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    private readonly IServiceProvider _services;
    private readonly ILogger<Plugin> _log;

    public Plugin(IApplicationPaths paths, IXmlSerializer xml, IServiceProvider services, ILogger<Plugin> log) : base(paths, xml)
    {
        _services = services; // the library manager is only needed at uninstall
        _log = log;
        ConfigDir = paths.PluginConfigurationsPath;
        Instance = this;
        DefaultVfsPath = Path.Combine(paths.DataPath, "StashVFS");
        ActivityLog.Info(log, $"Loaded version {GetType().Assembly.GetName().Version}");
    }

    public static Plugin Instance { get; private set; }

    public string DefaultVfsPath { get; }

    public string ConfigDir { get; }

    // Put every converted library back before the plugin goes away
    public override void OnUninstalling()
    {
        try
        {
            var library = _services.GetRequiredService<ILibraryManager>();
            foreach (var item in Libraries.Load())
            {
                try
                {
                    Libraries.Restore(library, item.Id, _log);
                }
                catch (Exception ex)
                {
                    ActivityLog.Error(_log, ex, $"Uninstall: could not restore library {item.Id}; it stays on the VFS. Folders: {string.Join(", ", item.Sources)}");
                }
            }

            library.QueueLibraryScan();
            ArtistSources.Restore(_services.GetRequiredService<IServerConfigurationManager>(), _log);
            ArtistLock.Release(library, true, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            ActivityLog.Error(_log, ex, "Uninstall: restoring libraries failed");
        }
    }

    public override string Name => "StashVFS";

    public override Guid Id => Guid.Parse("6f0c2b1e-8a4d-4f7a-9c53-2d1b7e90a4c8");

    public IEnumerable<PluginPageInfo> GetPages() => new[]
    {
        new PluginPageInfo { Name = "StashVFS", EmbeddedResourcePath = "Jellyfin.Plugin.StashVFS.config.html" },
        new PluginPageInfo { Name = "StashVFS.js", EmbeddedResourcePath = "Jellyfin.Plugin.StashVFS.config.js" }
    };
}
