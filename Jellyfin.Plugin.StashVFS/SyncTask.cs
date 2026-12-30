using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class SyncTask : IScheduledTask
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ILibraryManager _library;
    private readonly IServerConfigurationManager _server;
    private readonly IProviderManager _providers;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<SyncTask> _log;

    public SyncTask(ILibraryManager library, IHttpClientFactory http, ILogger<SyncTask> log,
        IServerConfigurationManager server, IProviderManager providers)
    {
        _server = server;
        _providers = providers;
        _library = library;
        _http = http;
        _log = log;
    }

    private static DateTime _refreshed;

    // Rewrites NFO files and images of converted libraries; folders and scans are left alone
    public static async Task RefreshFiles(IHttpClientFactory http, ILogger log, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            // One refresh of a whole series asks once per episode
            if (DateTime.UtcNow - _refreshed < TimeSpan.FromSeconds(30)) return;
            var config = Plugin.Instance.Configuration;
            using var client = new StashClient(http.CreateClient(), config);
            var scenes = await client.GetScenes(token);
            if (scenes.Count == 0) return;
            foreach (var item in Libraries.Load())
            {
                var root = Libraries.VfsRoot(item.Id);
                var plan = Planner.Build(scenes, config, new PathResolver(item.Sources).Resolve, root, out _);
                if (plan.Links.Count > 0) await VfsWriter.Apply(root, plan, client, log, new Progress<double>(), token);
            }

            ActivityLog.Info(log, "Refreshed files from Stash");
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
            ArtistSources.Apply(_server, _providers, _log);
            var items = Libraries.Load();
            if (items.Count == 0)
            {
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

            foreach (var item in items)
            {
                var name = Libraries.Find(_library, item.Id)?.Name ?? item.Id;
                try
                {
                    var resolver = new PathResolver(item.Sources);
                    var root = Libraries.VfsRoot(item.Id);
                    var plan = Planner.Build(scenes, config, resolver.Resolve, root, out var unmatched);
                    ActivityLog.Info(_log, $"{name}: {plan.Links.Count} files matched in {string.Join(", ", item.Sources)}; {unmatched} Stash files are elsewhere");
                    if (plan.Links.Count == 0)
                    {
                        ActivityLog.Info(_log, $"{name}: nothing matched, library left unchanged");
                        continue;
                    }

                    var changed = await VfsWriter.Apply(root, plan, client, _log, progress, token);
                    // Always scan after swapping folders; otherwise only when files changed
                    var swapped = Libraries.Swap(_library, item);
                    Libraries.UseStashOnly(_library, item, _log);
                    if (swapped || (changed && config.ScanAfterSync))
                    {
                        _library.QueueLibraryScan();
                    }

                    ActivityLog.Info(_log, $"{name}: done, VFS at {root}");
                }
                catch (Exception ex)
                {
                    ActivityLog.Error(_log, ex, $"{name}: sync failed");
                }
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
