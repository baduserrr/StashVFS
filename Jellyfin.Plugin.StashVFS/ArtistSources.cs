using System.Text.Json;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

// Undoes the server-wide provider switch of earlier versions; ArtistLock replaced it
public static class ArtistSources
{
    private static string Backup => Path.Combine(Plugin.Instance.ConfigDir, "StashVFS.artists.json");

    public static void Restore(IServerConfigurationManager server, ILogger log)
    {
        if (!File.Exists(Backup)) return;
        var old = JsonSerializer.Deserialize<MetadataOptions>(File.ReadAllText(Backup));
        var list = server.Configuration.MetadataOptions.Where(o => o.ItemType != "Person");
        server.Configuration.MetadataOptions = (old == null ? list : list.Append(old)).ToArray();
        server.SaveConfiguration();
        File.Delete(Backup);
        ActivityLog.Info(log, "Artist providers restored");
    }
}
