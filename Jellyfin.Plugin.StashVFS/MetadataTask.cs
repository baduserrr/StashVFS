using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class MetadataTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly IHttpClientFactory _http;
    private readonly IProviderManager _providers;
    private readonly IServerConfigurationManager _server;
    private readonly ILogger<MetadataTask> _log;

    public MetadataTask(ILibraryManager library, IHttpClientFactory http, IProviderManager providers,
        IServerConfigurationManager server, ILogger<MetadataTask> log)
    {
        _server = server;
        _library = library;
        _http = http;
        _providers = providers;
        _log = log;
    }

    public string Name => "Refresh Stash metadata";
    public string Key => "StashVFSMetadata";
    public string Description => "Takes artist details, artist images and scene metadata from Stash.";
    public string Category => "StashVFS";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[] { SyncTask.Every(24) };

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken token)
    {
        ArtistSources.Apply(_server, _providers, _log);
        if (Libraries.Load().Count == 0) return;
        await SyncTask.RefreshFiles(_http, _log, token);

        using var client = StashLookup.Client(_http);
        var names = (await client.GetScenes(token)).SelectMany(s => s.performers ?? new())
            .Select(p => p.name).Distinct().ToList();
        var done = 0;
        var updated = 0;
        foreach (var name in names)
        {
            progress.Report(100.0 * done++ / names.Count);
            try
            {
                var person = _library.GetPerson(name);
                if (person == null) continue;
                var change = await StashArtist.Apply(person, _http, _providers, _log, token);
                if (change == ItemUpdateType.None) continue;
                await person.UpdateToRepositoryAsync(change, token);
                updated++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ActivityLog.Error(_log, ex, $"Artist {name} failed");
            }
        }

        _library.QueueLibraryScan();
        ActivityLog.Info(_log, $"Metadata refresh finished: {updated} artists updated");
    }
}
