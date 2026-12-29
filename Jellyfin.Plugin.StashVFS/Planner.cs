using System.Text;
using System.Xml.Linq;

namespace Jellyfin.Plugin.StashVFS;

public class VfsPlan
{
    public string Root { get; init; }

    public Dictionary<string, string> Links { get; } = new(); // vfs path -> real file
    public Dictionary<string, string> Texts { get; } = new(); // vfs path -> NFO
    public Dictionary<string, string> Images { get; } = new(); // vfs path -> Stash URL
}

public static class Planner
{
    public static VfsPlan Build(List<Scene> scenes, PluginConfiguration config, Func<string, string> resolve, string root, out int missing)
    {
        missing = 0;
        var series = new SortedDictionary<string, (Group Info, List<(int? Index, Scene Scene)> Items)>(StringComparer.Ordinal);
        foreach (var scene in scenes)
        {
            // Only files Jellyfin can actually open
            var files = new List<VideoFile>();
            foreach (var file in scene.files ?? new())
            {
                var mapped = resolve(file.path);
                if (mapped != null && File.Exists(mapped)) files.Add(file with { path = mapped });
                else missing++;
            }

            if (files.Count == 0) continue;
            var usable = scene with { files = files };

            foreach (var entry in scene.groups ?? new())
            {
                var key = "g" + entry.group.id;
                if (!series.ContainsKey(key)) series[key] = (entry.group, new());
                series[key].Items.Add((entry.scene_index, usable));
            }

            if (scene.groups == null || scene.groups.Count == 0)
            {
                // A loose scene is a one-episode series, as Shokofin does with movies
                var info = new Group(scene.id, Title(scene), scene.details, scene.date, null, scene.studio,
                    null, scene.rating100, null);
                series["s" + scene.id] = (info, new() { (1, usable) });
            }
        }

        var plan = new VfsPlan { Root = root };
        foreach (var (key, (info, items)) in series)
        {
            AddSeries(plan, key, info, items, config);
        }

        return plan;
    }

    private static void AddSeries(VfsPlan plan, string key, Group info, List<(int? Index, Scene Scene)> items, PluginConfiguration config)
    {
        var title = string.IsNullOrWhiteSpace(info.name) ? "Untitled" : info.name;
        var year = info.date?.Length >= 4 ? info.date[..4] : null;
        var folder = $"{Safe(title, 100)}{(year == null ? "" : $" ({year})")} [stash-{key}]";
        var show = new List<XElement>
        {
            El("title", title), El("plot", info.synopsis), El("premiered", info.date), El("year", year),
            El("studio", info.studio?.name), El("director", info.director), El("rating", info.rating100 / 10.0)
        };
        show.AddRange(items.SelectMany(i => i.Scene.tags ?? new()).Concat(info.tags ?? new()).Select(t => t.name).Distinct()
            .Select(t => El("tag", t)));
        show.AddRange(items.SelectMany(i => i.Scene.performers ?? new()).DistinctBy(p => p.id)
            .Select(p => Actor(plan, p)));
        plan.Texts[$"{folder}/tvshow.nfo"] = Xml("tvshow", show.ToArray());

        // Loose scenes can show a portrait performer photo instead of the landscape screenshot
        var portrait = config.PerformerPosters && key.StartsWith('s')
            ? items[0].Scene.performers?.Select(p => p.image_path).FirstOrDefault(StashLookup.Real)
            : null;
        var poster = info.front_image_path ?? portrait ?? items[0].Scene.paths?.screenshot;
        if (poster != null && !poster.Contains("default=true")) plan.Images[$"{folder}/poster.jpg"] = poster;

        var backdrop = items[0].Scene.paths?.screenshot;
        if (backdrop != null) plan.Images[$"{folder}/backdrop.jpg"] = backdrop;

        var used = new Dictionary<int, HashSet<int>> { [0] = new(), [1] = new() };
        foreach (var (index, scene) in items.OrderBy(i => i.Index ?? int.MaxValue)
                     .ThenBy(i => i.Scene.date ?? "").ThenBy(i => i.Scene.files[0].path, StringComparer.Ordinal))
        {
            // Trailers and extras of a group go to Jellyfin's extras folders, not the episode list
            var extraDir = HasTag(scene, config.TrailerTag) ? "trailers" : HasTag(scene, config.ExtraTag) ? "extras" : null;
            if (extraDir != null && key.StartsWith('g'))
            {
                var n = 1;
                foreach (var file in scene.files)
                {
                    plan.Links[$"{folder}/{extraDir}/{Safe(Title(scene), 100)} [stash-{scene.id}-{n++}]{Path.GetExtension(file.path)}"] = file.path;
                }

                continue;
            }

            var special = HasTag(scene, config.SpecialTag);
            var season = special ? 0 : 1;
            var taken = used[season];
            var episode = !special && index > 0 && !taken.Contains(index.Value)
                ? index.Value
                : taken.DefaultIfEmpty(0).Max() + 1;
            taken.Add(episode);

            var dir = $"{folder}/Season {season:D2}";
            var stem = $"{Safe(title, 70)} - S{season:D2}E{episode:D2} [stash-{scene.id}]";
            var labels = new HashSet<string>();
            foreach (var file in scene.files)
            {
                var name = stem;
                if (scene.files.Count > 1)
                {
                    var label = file.height > 0 ? $"{file.height}p" : "file";
                    var unique = label;
                    for (var n = 2; !labels.Add(unique); n++) unique = $"{label} {n}";
                    name = $"{stem} - {unique}";
                }

                plan.Links[$"{dir}/{name}{Path.GetExtension(file.path)}"] = file.path;
                plan.Texts[$"{dir}/{name}.nfo"] = Episode(plan, scene, season, episode);
                if (scene.paths?.screenshot != null) plan.Images[$"{dir}/{name}-thumb.jpg"] = scene.paths.screenshot;
            }
        }
    }

    private static bool HasTag(Scene scene, string tag)
        => !string.IsNullOrWhiteSpace(tag)
            && (scene.tags ?? new()).Any(t => t.name.Equals(tag.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Episode(VfsPlan plan, Scene scene, int season, int episode)
    {
        var parts = new List<XElement>
        {
            El("title", Title(scene)), El("plot", scene.details), El("season", season), El("episode", episode),
            El("aired", scene.date), El("director", scene.director), El("rating", scene.rating100 / 10.0), El("studio", scene.studio?.name)
        };
        parts.AddRange((scene.tags ?? new()).Select(t => El("tag", t.name)));
        parts.AddRange((scene.performers ?? new()).Select(p => Actor(plan, p)));
        parts.Add(new XElement("uniqueid", new XAttribute("type", "stash"), scene.id));
        return Xml("episodedetails", parts.ToArray());
    }

    private static string Title(Scene scene)
        => string.IsNullOrWhiteSpace(scene.title) ? Path.GetFileNameWithoutExtension(scene.files[0].path) : scene.title;

    private static XElement El(string name, object value)
        => value == null || value as string == "" ? null : new XElement(name, value);

    private static string Xml(string root, params XElement[] children) => new XElement(root, children).ToString();

    // Performer photos are downloaded, so the API key never ends up in an NFO
    private static XElement Actor(VfsPlan plan, Performer p)
    {
        var actor = new XElement("actor", El("name", p.name), El("type", "Actor"));
        if (p.image_path != null && !p.image_path.Contains("default=true"))
        {
            var relative = $".people/{p.id}.jpg";
            plan.Images[relative] = p.image_path;
            actor.Add(El("thumb", Path.Combine(plan.Root, relative)));
        }

        return actor;
    }

    private static string Safe(string name, int maxBytes)
    {
        var clean = new string(name.Select(c => "<>:\"/\\|?*".Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        while (Encoding.UTF8.GetByteCount(clean) > maxBytes) clean = clean[..^1];
        return clean.Length == 0 ? "Untitled" : clean;
    }
}
