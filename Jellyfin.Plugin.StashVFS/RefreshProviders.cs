using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

internal static class VfsItem
{
    public static bool Is(BaseItem item)
        => item.Path != null && item.Path.StartsWith(Plugin.Instance.DefaultVfsPath + "-libraries", StringComparison.Ordinal);

    // "... [stash-g12]", "... [stash-s45]" or "... [stash-45] - 1080p.mkv"
    public static string Id(string path)
    {
        var match = Regex.Matches(path ?? "", @"\[stash-([gs]?\d+)\]").LastOrDefault();
        return match?.Groups[1].Value;
    }

    // A rewritten image keeps its path, so Jellyfin has to be told that it changed
    public static bool Reload(BaseItem item, ImageType type, string path)
    {
        var current = item.GetImageInfo(type, 0);
        if (!File.Exists(path) || (current != null && current.DateModified >= File.GetLastWriteTimeUtc(path))) return false;
        item.SetImagePath(type, path);
        return true;
    }
}

// These make "StashVFS" selectable under a library's metadata downloaders
public class StashSeriesProvider : IRemoteMetadataProvider<Series, SeriesInfo>
{
    private readonly IHttpClientFactory _http;

    public StashSeriesProvider(IHttpClientFactory http) => _http = http;

    public string Name => "StashVFS";

    public Task<MetadataResult<Series>> GetMetadata(SeriesInfo info, CancellationToken cancellationToken)
    {
        var id = VfsItem.Id(info.Path);
        var result = new MetadataResult<Series> { Item = new Series(), HasMetadata = id != null };
        if (id != null) result.Item.ProviderIds[StashLookup.Id] = id;
        return Task.FromResult(result);
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeriesInfo searchInfo, CancellationToken cancellationToken)
        => Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => StashLookup.Image(_http, url, cancellationToken);
}

public class StashEpisodeProvider : IRemoteMetadataProvider<Episode, EpisodeInfo>
{
    private readonly IHttpClientFactory _http;

    public StashEpisodeProvider(IHttpClientFactory http) => _http = http;

    public string Name => "StashVFS";

    public Task<MetadataResult<Episode>> GetMetadata(EpisodeInfo info, CancellationToken cancellationToken)
    {
        var id = VfsItem.Id(info.Path);
        var result = new MetadataResult<Episode> { Item = new Episode(), HasMetadata = id != null };
        if (id != null) result.Item.ProviderIds[StashLookup.Id] = id;
        return Task.FromResult(result);
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(EpisodeInfo searchInfo, CancellationToken cancellationToken)
        => Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => StashLookup.Image(_http, url, cancellationToken);
}

// Runs before Jellyfin reads the NFO files: pulls the latest from Stash first
public class StashSeriesRefresh : ICustomMetadataProvider<Series>, IPreRefreshProvider
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger<StashSeriesRefresh> _log;

    public StashSeriesRefresh(IHttpClientFactory http, ILogger<StashSeriesRefresh> log)
    {
        _http = http;
        _log = log;
    }

    public string Name => "StashVFS refresh";

    public async Task<ItemUpdateType> FetchAsync(Series item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        if (!VfsItem.Is(item) || options.MetadataRefreshMode != MetadataRefreshMode.FullRefresh) return ItemUpdateType.None;
        await SyncTask.RefreshFiles(_http, _log, cancellationToken);
        var poster = VfsItem.Reload(item, ImageType.Primary, Path.Combine(item.Path, "poster.jpg"));
        var backdrop = VfsItem.Reload(item, ImageType.Backdrop, Path.Combine(item.Path, "backdrop.jpg"));
        return poster || backdrop ? ItemUpdateType.ImageUpdate : ItemUpdateType.None;
    }
}

public class StashEpisodeRefresh : ICustomMetadataProvider<Episode>, IPreRefreshProvider
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger<StashEpisodeRefresh> _log;

    public StashEpisodeRefresh(IHttpClientFactory http, ILogger<StashEpisodeRefresh> log)
    {
        _http = http;
        _log = log;
    }

    public string Name => "StashVFS refresh";

    public async Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        if (!VfsItem.Is(item) || options.MetadataRefreshMode != MetadataRefreshMode.FullRefresh) return ItemUpdateType.None;
        await SyncTask.RefreshFiles(_http, _log, cancellationToken);
        var thumb = Path.ChangeExtension(item.Path, null) + "-thumb.jpg";
        return VfsItem.Reload(item, ImageType.Primary, thumb) ? ItemUpdateType.ImageUpdate : ItemUpdateType.None;
    }
}

// Artists: every refresh takes the current details, and the picture if it changed in Stash
public class StashPersonRefresh : ICustomMetadataProvider<Person>
{
    private const string ImageKey = "StashVFSImage";
    private readonly IHttpClientFactory _http;
    private readonly IProviderManager _providers;

    public StashPersonRefresh(IHttpClientFactory http, IProviderManager providers)
    {
        _http = http;
        _providers = providers;
    }

    public string Name => "StashVFS refresh";

    public async Task<ItemUpdateType> FetchAsync(Person item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        var p = await StashLookup.Performer(_http, item.Name, cancellationToken);
        if (p == null) return ItemUpdateType.None;
        StashPersonProvider.Fill(item, p);
        var result = ItemUpdateType.MetadataEdit;

        item.ProviderIds.TryGetValue(ImageKey, out var previous);
        if (StashLookup.Real(p.image_path) && (previous != p.image_path || item.GetImageInfo(ImageType.Primary, 0) == null))
        {
            using var response = await StashLookup.Image(_http, p.image_path, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var mime = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            await _providers.SaveImage(item, stream, mime, ImageType.Primary, null, cancellationToken);
            item.ProviderIds[ImageKey] = p.image_path;
            result |= ItemUpdateType.ImageUpdate;
        }

        return result;
    }
}
