using System.Collections.Concurrent;
using System.Security.Cryptography;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        => serviceCollection.AddHostedService<ArtistService>();
}

// Keeps performers of converted libraries matching Stash, whatever Jellyfin's own refresh did to them
public class ArtistService : IHostedService
{
    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _files;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<ArtistService> _log;
    private readonly ConcurrentDictionary<Guid, bool> _pending = new();

    public ArtistService(ILibraryManager library, IProviderManager providers, IFileSystem files,
        IHttpClientFactory http, ILogger<ArtistService> log)
    {
        _library = library;
        _providers = providers;
        _files = files;
        _http = http;
        _log = log;
    }

    public static ArtistService Instance { get; private set; }

    private static string Pictures => Plugin.Instance.DefaultVfsPath + "-artists";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Instance = this;
        _library.ItemUpdated += OnUpdated;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemUpdated -= OnUpdated;
        return Task.CompletedTask;
    }

    public static bool Wanted(string name)
        => ArtistLock.Wanted().Contains(name, StringComparer.OrdinalIgnoreCase);

    // Jellyfin's refresh may drop the picture or add another site's ID after our providers ran
    private void OnUpdated(object sender, ItemChangeEventArgs e)
    {
        if (e.Item is not Person person || !Plugin.Instance.Configuration.StashOnlyArtists || !Wanted(person.Name)) return;
        var picture = person.GetImageInfo(ImageType.Primary, 0)?.Path;
        var clean = picture != null && picture.StartsWith(Pictures, StringComparison.Ordinal) && File.Exists(picture)
            && person.ProviderIds.Keys.All(k => k == StashLookup.Id);
        if (clean || !_pending.TryAdd(person.Id, true)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5)); // let the refresh finish
                await Apply(person, CancellationToken.None);
                await Task.Delay(TimeSpan.FromSeconds(30)); // our own save must not start this again
            }
            catch (Exception ex)
            {
                ActivityLog.Error(_log, ex, $"Artist {person.Name} failed");
            }
            finally
            {
                _pending.TryRemove(person.Id, out _);
            }
        });
    }

    public async Task<bool> Apply(Person person, CancellationToken token)
    {
        var change = await StashArtist.Apply(person, _http, _log, token);
        if (change == ItemUpdateType.None) return false;
        await person.UpdateToRepositoryAsync(change, token);
        return true;
    }

    public async Task<int> ApplyAll(CancellationToken token)
    {
        var updated = 0;
        foreach (var name in ArtistLock.Wanted())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var person = _library.GetPerson(name);
                if (person != null && await Apply(person, token)) updated++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ActivityLog.Error(_log, ex, $"Artist {name} failed");
            }
        }

        return updated;
    }

    // A plain library scan does not re-read a changed NFO, so ask for a refresh of just those items
    public void Refresh(string root, VfsPlan plan, List<string> changedNfo)
    {
        foreach (var nfo in changedNfo)
        {
            var folder = nfo.EndsWith("/tvshow.nfo", StringComparison.Ordinal);
            var path = folder ? nfo[..^"/tvshow.nfo".Length]
                : plan.Links.Keys.FirstOrDefault(k => Path.ChangeExtension(k, ".nfo") == nfo);
            var item = path == null ? null : _library.FindByPath(Path.Combine(root, path), folder);
            if (item == null) continue;
            var options = new MetadataRefreshOptions(new DirectoryService(_files))
            {
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                ReplaceAllMetadata = true
            };
            _providers.QueueRefresh(item.Id, options, RefreshPriority.Low);
        }
    }

    // A new file name for each new picture, so Jellyfin and browsers notice the change
    internal static string SavePicture(string performerId, string mime, byte[] bytes)
    {
        Directory.CreateDirectory(Pictures);
        var extension = mime.EndsWith("png", StringComparison.Ordinal) ? ".png"
            : mime.EndsWith("webp", StringComparison.Ordinal) ? ".webp" : ".jpg";
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..12];
        var file = Path.Combine(Pictures, $"{performerId}-{hash}{extension}");
        if (!File.Exists(file))
        {
            foreach (var old in Directory.GetFiles(Pictures, performerId + "-*")) File.Delete(old);
            File.WriteAllBytes(file, bytes);
        }

        return file;
    }
}

// After every full library scan
public class ArtistPostScan : ILibraryPostScanTask
{
    public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
        => ArtistService.Instance?.ApplyAll(cancellationToken) ?? Task.CompletedTask;
}
