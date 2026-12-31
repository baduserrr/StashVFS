using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public static class VfsWriter
{
    private const string Manifest = ".StashVFS.json";

    // Only ever deletes paths listed in our own manifest
    public static async Task<bool> Apply(string root, VfsPlan plan, StashClient client, ILogger log,
        IProgress<double> progress, CancellationToken token, List<string> changedNfo = null)
    {
        Directory.CreateDirectory(root);
        var manifest = Path.Combine(root, Manifest);
        var old = new Dictionary<string, string>();
        if (File.Exists(manifest))
        {
            old = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(manifest, token));
        }
        else if (Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new InvalidOperationException(root + " is not empty and was not created by StashVFS.");
        }

        var wanted = new Dictionary<string, string>(plan.Images);
        foreach (var path in plan.Links.Keys.Concat(plan.Texts.Keys)) wanted[path] = "";

        // Record before writing, so an interrupted run can be cleaned up later
        var pending = new Dictionary<string, string>(old);
        foreach (var path in wanted.Keys) pending.TryAdd(path, "");
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(pending), token);

        var changed = false;
        foreach (var path in old.Keys.Where(p => !wanted.ContainsKey(p)))
        {
            var full = Path.Combine(root, path);
            if (Directory.Exists(Path.GetDirectoryName(full))) File.Delete(full);
            changed = true;
        }

        foreach (var (path, source) in plan.Links)
        {
            var full = Prepare(root, path);
            if (new FileInfo(full).LinkTarget == source) continue;
            File.Delete(full);
            File.CreateSymbolicLink(full, source);
            changed = true;
        }

        foreach (var (path, content) in plan.Texts)
        {
            var full = Prepare(root, path);
            if (File.Exists(full) && await File.ReadAllTextAsync(full, token) == content) continue;
            if (File.Exists(full)) changedNfo?.Add(path);
            await File.WriteAllTextAsync(full, content, token);
            changed = true;
        }

        var done = 0;
        foreach (var (path, url) in plan.Images)
        {
            progress.Report(100.0 * done++ / plan.Images.Count);
            var full = Prepare(root, path);
            if (File.Exists(full) && old.GetValueOrDefault(path) == url) continue;
            try
            {
                await File.WriteAllBytesAsync(full, await client.GetImage(url, token), token);
                changed = true;
            }
            catch (HttpRequestException ex)
            {
                log.LogWarning(ex, "Image failed: {Path}", path);
                wanted[path] = ""; // retry next run
            }
        }

        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(wanted), token);
        foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }

        return changed;
    }

    private static string Prepare(string root, string path)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        return full;
    }
}
