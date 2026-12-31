using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class SyncTask : IScheduledTask
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ILibraryManager _library;
    private readonly IServerConfigurationManager _server;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<SyncTask> _log;

    public SyncTask(ILibraryManager library, IHttpClientFactory http, ILogger<SyncTask> log,
        IServerConfigurationManager server)
    {
        _server = server;
        _library = library;
        _http = http;
        _log = log;
    }

    private static DateTime _refreshed;
    private static DateTime _artists;

    // Rewrites NFO files and images of converted libraries; folders and scans are left alone
    public static async Task RefreshFiles(IHttpClientFactory http, ILogger log, CancellationToken token, bool force = false)
    {
        var artists = false;
        await Gate.WaitAsync(token);
        try
        {
            // One refresh of a whole series asks once per episode
            if (!force && DateTime.UtcNow - _refreshed < TimeSpan.FromSeconds(30)) return;
            var config = Plugin.Instance.Configuration;
            using var client = new StashClient(http.CreateClient(), config);
            var scenes = await client.GetScenes(token);
            if (scenes.Count == 0) return;
            foreach (var item in Libraries.Load())
            {
                var root = Libraries.VfsRoot(item.Id);
                var plan = Planner.Build(scenes, config, new PathResolver(item.Sources).Resolve, root, out _);
                if (plan.Links.Count == 0) continue;
                var changedNfo = new List<string>();
                await VfsWriter.Apply(root, plan, client, log, new Progress<double>(), token, changedNfo);
                ArtistService.Instance?.Refresh(root, plan, changedNfo);
            }

            ActivityLog.Info(log, "Refreshed files from Stash");
            artists = DateTime.UtcNow - _artists > TimeSpan.FromMinutes(5);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ActivityLog.Error(log, ex, "Refresh from Stash failed; keeping the existing files");
        }
        finally
        {
            _refreshed = DateTime.UtcNow;
            Gate.Release();
        }

        // Scene refreshes also bring artist pictures up to date (the daily task does this itself)
        if (artists && !force && ArtistService.Instance != null)
        {
            _artists = DateTime.UtcNow;
            await ArtistService.Instance.ApplyAll(token);
        }
    }

    public string Name => "Sync StashVFS";
    public string Key => "StashVFSSync";
    public string Description => "Rebuilds the virtual series folders from Stash.";
    public string Category => "StashVFS";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[] { Every(1) };

    internal static TaskTriggerInfo Every(int hours) => new()
    {
#if STRING_TRIGGERS
        Type = TaskTriggerInfo.TriggerInterval,
#else
        Type = TaskTriggerInfoType.IntervalTrigger,
#endif
        IntervalTicks = TimeSpan.FromHours(hours).Ticks
    };

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken token)
    {
        var config = Plugin.Instance.Configuration;

        await Gate.WaitAsync(token);
        try
        {
            ArtistSources.Restore(_server, _log);
            var items = Libraries.Load();
            if (items.Count == 0)
            {
                ArtistLock.SetWanted(Array.Empty<string>());
                await ArtistLock.Release(_library, false, token);
                return; // nothing converted yet
            }

            ActivityLog.Info(_log, $"Sync started for {items.Count} library(ies)");
            using var client = new StashClient(_http.CreateClient(), config);
            var scenes = await client.GetScenes(token);
            ActivityLog.Info(_log, $"Stash returned {scenes.Count} scenes");
            if (scenes.Count == 0)
            {
                throw new InvalidOperationException("Stash returned no scenes; VFS left untouched.");
            }

            var performers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var complete = true;
            foreach (var item in items)
            {
                var name = Libraries.Find(_library, item.Id)?.Name ?? item.Id;
                try
                {
                    var resolver = new PathResolver(item.Sources);
                    var root = Libraries.VfsRoot(item.Id);
                    performers.UnionWith(scenes.Where(s => (s.files ?? new()).Any(f => resolver.Resolve(f.path) != null))
                        .SelectMany(s => s.performers ?? new()).Select(p => p.name));
                    var plan = Planner.Build(scenes, config, resolver.Resolve, root, out var unmatched);
                    ActivityLog.Info(_log, $"{name}: {plan.Links.Count} files matched in {string.Join(", ", item.Sources)}; {unmatched} Stash files are elsewhere");
                    if (plan.Links.Count == 0)
                    {
                        ActivityLog.Info(_log, $"{name}: nothing matched, library left unchanged");
                        continue;
                    }

                    var changedNfo = new List<string>();
                    var changed = await VfsWriter.Apply(root, plan, client, _log, progress, token, changedNfo);
                    // Always scan after swapping folders; otherwise only when files changed
                    var swapped = Libraries.Swap(_library, item);
                    Libraries.UseStashOnly(_library, item, _log);
                    if (swapped || (changed && config.ScanAfterSync))
                    {
                        _library.QueueLibraryScan();
                    }

                    ArtistService.Instance?.Refresh(root, plan, changedNfo);
                    ActivityLog.Info(_log, $"{name}: done, VFS at {root}");
                }
                catch (Exception ex)
                {
                    ActivityLog.Error(_log, ex, $"{name}: sync failed");
                    complete = false;
                }
            }

            // Only when every library was read, so a failure cannot unlock artists
            if (complete)
            {
                ArtistLock.SetWanted(performers);
                await ArtistLock.Release(_library, false, token);
                if (ArtistService.Instance != null) await ArtistService.Instance.ApplyAll(token);
            }
        }
        catch (Exception ex)
        {
            ActivityLog.Error(_log, ex, "Sync failed");
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }
}
