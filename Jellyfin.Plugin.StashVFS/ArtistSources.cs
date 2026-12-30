using System.Text.Json;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

// Jellyfin chooses artist providers server-wide, so this switches the others off and can put them back
public static class ArtistSources
{
    private static string Backup => Path.Combine(Plugin.Instance.ConfigDir, "StashVFS.artists.json");

    public static void Apply(IServerConfigurationManager server, IProviderManager providers, ILogger log)
    {
        if (!Plugin.Instance.Configuration.StashOnlyArtists || Libraries.Load().Count == 0)
        {
            Restore(server, log);
            return;
        }

        var all = server.Configuration.MetadataOptions;
        var current = all.FirstOrDefault(o => o.ItemType == "Person");
        if (!File.Exists(Backup)) File.WriteAllText(Backup, JsonSerializer.Serialize(current));

        var others = providers.GetRemoteImageProviderInfo(new Person { Name = "StashVFS" })
            .Select(p => p.Name).Append("TheMovieDb").Where(n => n != "StashVFS").Distinct().ToArray();
        var options = current ?? new MetadataOptions { ItemType = "Person" };
        var images = (options.DisabledImageFetchers ?? Array.Empty<string>()).Union(others).ToArray();
        var metadata = (options.DisabledMetadataFetchers ?? Array.Empty<string>()).Union(others).ToArray();
        if (current != null && images.Length == current.DisabledImageFetchers?.Length
            && metadata.Length == current.DisabledMetadataFetchers?.Length)
        {
            return;
        }

        options.DisabledImageFetchers = images;
        options.DisabledMetadataFetchers = metadata;
        if (current == null) server.Configuration.MetadataOptions = all.Append(options).ToArray();
        server.SaveConfiguration();
        ActivityLog.Info(log, $"Artists use StashVFS only; switched off: {string.Join(", ", others)}");
    }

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
