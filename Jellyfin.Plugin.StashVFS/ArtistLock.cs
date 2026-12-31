using System.Text.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

// Uses Jellyfin's own "lock item" switch on performers of converted libraries,
// and remembers which ones it locked so that only those are ever unlocked
public static class ArtistLock
{
    private static readonly object Sync = new();

    private class State
    {
        public List<string> Wanted { get; set; } = new();
        public List<string> Locked { get; set; } = new();
    }

    private static string Store => Path.Combine(Plugin.Instance.ConfigDir, "StashVFS.locked.json");

    private static State Load()
        => File.Exists(Store) ? JsonSerializer.Deserialize<State>(File.ReadAllText(Store)) : new State();

    private static void Save(State state) => File.WriteAllText(Store, JsonSerializer.Serialize(state));

    // Performers who appear in a converted library
    public static List<string> Wanted()
    {
        lock (Sync) return Load().Wanted;
    }

    public static void SetWanted(IEnumerable<string> names)
    {
        lock (Sync)
        {
            var state = Load();
            state.Wanted = names.ToList();
            Save(state);
        }
    }

    // Call after writing Stash data; the caller saves the person
    public static void Apply(Person person)
    {
        lock (Sync)
        {
            var state = Load();
            // Already locked, possibly by you: not ours to unlock later
            if (!Plugin.Instance.Configuration.StashOnlyArtists || person.IsLocked
                || !state.Wanted.Contains(person.Name, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            person.IsLocked = true;
            state.Locked.Add(person.Name);
            Save(state);
        }
    }

    // Unlocks what is no longer wanted; everything when "all" is set or the setting is off
    public static async Task Release(ILibraryManager library, bool all, CancellationToken token)
    {
        all |= !Plugin.Instance.Configuration.StashOnlyArtists;
        State state;
        lock (Sync) state = Load();
        var release = state.Locked.Where(n => all || !state.Wanted.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var name in release)
        {
            var person = library.GetPerson(name);
            if (person == null) continue;
            person.IsLocked = false;
            await person.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        }

        lock (Sync)
        {
            state = Load();
            state.Locked.RemoveAll(release.Contains);
            Save(state);
        }
    }
}
