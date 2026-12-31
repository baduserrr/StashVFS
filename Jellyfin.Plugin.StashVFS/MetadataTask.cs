using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class MetadataTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<MetadataTask> _log;

    public MetadataTask(ILibraryManager library, IHttpClientFactory http, ILogger<MetadataTask> log)
    {
        _library = library;
        _http = http;
        _log = log;
    }

    public string Name => "Refresh Stash metadata";
    public string Key => "StashVFSMetadata";
    public string Description => "Takes artist details, artist images and scene metadata from Stash.";
    public string Category => "StashVFS";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[] { SyncTask.Every(24) };

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken token)
    {
        if (Libraries.Load().Count == 0) return;
        await SyncTask.RefreshFiles(_http, _log, token, true);
        progress.Report(50);
        var updated = ArtistService.Instance == null ? 0 : await ArtistService.Instance.ApplyAll(token);
        _library.QueueLibraryScan();
        ActivityLog.Info(_log, $"Metadata refresh finished: {updated} artists updated");
        progress.Report(100);
    }
}
