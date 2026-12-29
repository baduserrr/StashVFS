using System.Text.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class Converted
{
    public string Id { get; set; }
    public List<string> Sources { get; set; } = new(); // the library's original folders

    // Library settings as they were, saved when online metadata is switched off
    public bool SettingsSaved { get; set; }
    public TypeOptions[] TypeOptions { get; set; }
    public string[] MetadataSavers { get; set; }
    public bool SaveLocalMetadata { get; set; }
}

// Which libraries use the VFS. Kept in its own file so saving the settings page cannot erase it.
public static class Libraries
{
    private static readonly object Sync = new();

    private static string Store => Path.Combine(Plugin.Instance.ConfigDir, "StashVFS.libraries.json");

    public static string VfsRoot(string id) => Path.Combine(Plugin.Instance.DefaultVfsPath + "-libraries", id);

    public static List<Converted> Load()
    {
        lock (Sync)
        {
            return File.Exists(Store) ? JsonSerializer.Deserialize<List<Converted>>(File.ReadAllText(Store)) : new();
        }
    }

    private static void Save(List<Converted> list)
    {
        lock (Sync)
        {
            File.WriteAllText(Store, JsonSerializer.Serialize(list));
        }
    }

    public static VirtualFolderInfo Find(ILibraryManager library, string id)
        => library.GetVirtualFolders().FirstOrDefault(f => f.ItemId == id);

    // Series layout only works in Shows or mixed-content libraries
    public static bool Supported(VirtualFolderInfo folder)
        => folder.CollectionType == null || folder.CollectionType == CollectionTypeOptions.tvshows
            || folder.CollectionType == CollectionTypeOptions.mixed;

    public static List<string> Sources(VirtualFolderInfo folder)
        => Load().FirstOrDefault(c => c.Id == folder.ItemId)?.Sources
            ?? folder.Locations.Where(l => l != VfsRoot(folder.ItemId)).ToList();

    // Only records the choice; folders are swapped after the VFS has been built
    public static void Enable(ILibraryManager library, string id)
    {
        var folder = Find(library, id);
        if (folder == null || !Supported(folder))
        {
            throw new InvalidOperationException("Pick a Shows or mixed-content library.");
        }

        var list = Load();
        if (list.All(c => c.Id != id))
        {
            list.Add(new Converted { Id = id, Sources = folder.Locations.ToList() });
            Save(list);
        }
    }

    public static bool Swap(ILibraryManager library, Converted item)
    {
        var folder = Find(library, item.Id);
        var root = VfsRoot(item.Id);
        if (folder == null)
        {
            return false;
        }

        var changed = false;
        // Add first, so the library is never left without a folder
        if (!folder.Locations.Contains(root))
        {
            library.AddMediaPath(folder.Name, new MediaPathInfo(root));
            changed = true;
        }

        foreach (var source in item.Sources.Where(folder.Locations.Contains))
        {
            library.RemoveMediaPath(folder.Name, source);
            changed = true;
        }

        return changed;
    }

    // Only the NFO files (from Stash) may describe a converted library
    public static void UseStashOnly(ILibraryManager library, Converted item, ILogger log)
    {
        if (library.GetItemById(Guid.Parse(item.Id)) is not CollectionFolder folder) return;
        var options = library.GetLibraryOptions(folder);
        if (!item.SettingsSaved)
        {
            item.TypeOptions = options.TypeOptions;
            item.MetadataSavers = options.MetadataSavers;
            item.SaveLocalMetadata = options.SaveLocalMetadata;
            item.SettingsSaved = true;
            var list = Load();
            list.RemoveAll(c => c.Id == item.Id);
            list.Add(item);
            Save(list);
            ActivityLog.Info(log, $"Online metadata switched off for {folder.Name}");
        }

        options.TypeOptions = new[] { "Series", "Season", "Episode", "Movie" }.Select(type => new TypeOptions
        {
            Type = type,
            MetadataFetchers = type is "Series" or "Episode" ? new[] { "StashVFS" } : Array.Empty<string>(),
            ImageFetchers = Array.Empty<string>()
        }).ToArray();
        options.MetadataSavers = Array.Empty<string>();
        options.SaveLocalMetadata = false;
        folder.UpdateLibraryOptions(options);
    }

    private static void RestoreSettings(ILibraryManager library, Converted item)
    {
        if (!item.SettingsSaved || library.GetItemById(Guid.Parse(item.Id)) is not CollectionFolder folder) return;
        var options = library.GetLibraryOptions(folder);
        options.TypeOptions = item.TypeOptions;
        options.MetadataSavers = item.MetadataSavers;
        options.SaveLocalMetadata = item.SaveLocalMetadata;
        folder.UpdateLibraryOptions(options);
    }

    public static void Restore(ILibraryManager library, string id, ILogger log)
    {
        SyncTask.Gate.Wait();
        try
        {
            var list = Load();
            var item = list.FirstOrDefault(c => c.Id == id);
            if (item == null)
            {
                return;
            }

            var folder = Find(library, id);
            if (folder != null)
            {
                var present = item.Sources.Where(Directory.Exists).ToList();
                if (present.Count == 0)
                {
                    throw new InvalidOperationException("None of the original folders exists: " + string.Join(", ", item.Sources));
                }

                foreach (var missing in item.Sources.Except(present))
                {
                    ActivityLog.Info(log, $"Restore: folder no longer exists, skipped: {missing}");
                }

                foreach (var source in present.Where(s => !folder.Locations.Contains(s)))
                {
                    library.AddMediaPath(folder.Name, new MediaPathInfo(source));
                }

                if (folder.Locations.Contains(VfsRoot(id)))
                {
                    library.RemoveMediaPath(folder.Name, VfsRoot(id));
                }
                RestoreSettings(library, item);
            }

            list.Remove(item);
            Save(list);
            ActivityLog.Info(log, $"Restored original folders of {folder?.Name ?? id}");
        }
        finally
        {
            SyncTask.Gate.Release();
        }
    }
}

// Finds where a Stash file is inside the library's folders, so no prefix has to be typed
public sealed class PathResolver
{
    private readonly List<string> _roots;
    private readonly List<(string From, string To)> _learned = new();

    public PathResolver(IEnumerable<string> roots) => _roots = roots.Select(r => r.TrimEnd('/', '\\')).ToList();

    public string Resolve(string stashPath)
    {
        var path = stashPath.Replace('\\', '/');
        foreach (var (from, to) in _learned)
        {
            if (path.StartsWith(from, StringComparison.Ordinal) && File.Exists(to + path[from.Length..]))
            {
                return to + path[from.Length..];
            }
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++) // longest matching tail first
        {
            var tail = string.Join('/', parts[i..]);
            foreach (var root in _roots)
            {
                var candidate = root + "/" + tail;
                if (File.Exists(candidate))
                {
                    _learned.Add((path[..^tail.Length], root + "/"));
                    return candidate;
                }
            }
        }

        return null;
    }
}
