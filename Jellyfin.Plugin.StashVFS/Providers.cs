using System.Globalization;
using System.Text.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.StashVFS;

public record NameOnly(string name);
public record StashPerformer(string id, string name, string disambiguation, string details, string gender, string birthdate,
    string death_date, string country, string ethnicity, string eye_color, string hair_color, int? height_cm, int? weight,
    string measurements, string fake_tits, string tattoos, string piercings, string image_path, List<string> alias_list,
    List<NameOnly> tags, int? rating100, List<string> urls);
public record StashStudio(string id, string name, string image_path);

// Artist pages and studio images come from Stash
public static class StashLookup
{
    public const string Id = "StashVFS";

    public static StashClient Client(IHttpClientFactory http) => new(http.CreateClient(), Plugin.Instance.Configuration);

    public static async Task<StashPerformer> Performer(IHttpClientFactory http, string name, CancellationToken token)
    {
        using var client = Client(http);
        var data = await client.Query("query($name:String!){findPerformers(filter:{per_page:1},performer_filter:{name:{value:$name,modifier:EQUALS}}){performers{"
            + "id name disambiguation details gender birthdate death_date country ethnicity eye_color hair_color height_cm weight "
            + "measurements fake_tits tattoos piercings image_path alias_list tags{name} rating100 urls}}}", new { name }, token);
        return data.GetProperty("findPerformers").GetProperty("performers").Deserialize<List<StashPerformer>>().FirstOrDefault();
    }

    public static async Task<HttpResponseMessage> Image(IHttpClientFactory http, string url, CancellationToken token)
    {
        using var client = Client(http);
        return await client.GetImageResponse(url, token);
    }

    public static bool Real(string imageUrl) => !string.IsNullOrEmpty(imageUrl) && !imageUrl.Contains("default=true");
}

public class StashPersonProvider : IRemoteMetadataProvider<Person, PersonLookupInfo>
{
    private readonly IHttpClientFactory _http;

    public StashPersonProvider(IHttpClientFactory http) => _http = http;

    public string Name => "StashVFS";

    public async Task<MetadataResult<Person>> GetMetadata(PersonLookupInfo info, CancellationToken cancellationToken)
    {
        var p = await StashLookup.Performer(_http, info.Name, cancellationToken);
        var result = new MetadataResult<Person> { Item = new Person() };
        if (p == null) return result;

        result.Item.Name = info.Name;
        Fill(result.Item, p);
        result.HasMetadata = true;
        return result;
    }

    // Everything Jellyfin has a field for goes into that field; the rest goes into the overview
    internal static void Fill(Person person, StashPerformer p)
    {
        var gender = Words(p.gender);
        var facts = new (string Label, string Value)[]
        {
            ("Gender", gender), ("Measurements", p.measurements), ("Height", p.height_cm > 0 ? $"{p.height_cm} cm" : null),
            ("Weight", p.weight > 0 ? $"{p.weight} kg" : null), ("Breasts", Words(p.fake_tits)), ("Ethnicity", Words(p.ethnicity)),
            ("Eyes", Words(p.eye_color)), ("Hair", Words(p.hair_color)), ("Tattoos", p.tattoos), ("Piercings", p.piercings),
            ("Also known as", string.Join(", ", p.alias_list ?? new())), ("Note", p.disambiguation)
        };
        var lines = facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => $"{f.Label}: {f.Value}");
        person.Overview = string.Join("\n\n", new[] { p.details, string.Join("  \n", lines) }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (DateTime.TryParse(p.birthdate, out var born))
        {
            person.PremiereDate = born;
            person.ProductionYear = born.Year;
        }

        if (DateTime.TryParse(p.death_date, out var died)) person.EndDate = died;
        if (!string.IsNullOrWhiteSpace(p.country)) person.ProductionLocations = new[] { Country(p.country) };
        // Jellyfin has no gender field, so it is also a tag
        person.Tags = (p.tags ?? new()).Select(t => t.name).Append(gender).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToArray();
        if (p.rating100 > 0) person.CommunityRating = p.rating100.Value / 10f;
        if (p.urls?.Count > 0) person.HomePageUrl = p.urls[0];
        person.ProviderIds[StashLookup.Id] = p.id;
    }

    // "TRANSGENDER_FEMALE" -> "Transgender Female"; values that are not all capitals stay as typed
    private static string Words(string value)
        => string.IsNullOrEmpty(value) || value != value.ToUpperInvariant()
            ? value
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Replace('_', ' ').ToLowerInvariant());

    private static string Country(string code)
    {
        if (code.Length != 2) return code;
        try
        {
            return new RegionInfo(code).EnglishName;
        }
        catch (ArgumentException)
        {
            return code;
        }
    }

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(PersonLookupInfo searchInfo, CancellationToken cancellationToken)
    {
        var p = await StashLookup.Performer(_http, searchInfo.Name, cancellationToken);
        if (p == null) return Array.Empty<RemoteSearchResult>();
        var found = new RemoteSearchResult { Name = p.name, SearchProviderName = Name, ImageUrl = p.image_path };
        found.ProviderIds[StashLookup.Id] = p.id;
        return new[] { found };
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => StashLookup.Image(_http, url, cancellationToken);
}

// The profile picture first, then pictures from the performer's Stash images to choose from
public class StashPersonImages : IRemoteImageProvider
{
    private readonly IHttpClientFactory _http;

    public StashPersonImages(IHttpClientFactory http) => _http = http;

    public string Name => "StashVFS";

    public bool Supports(BaseItem item) => item is Person;

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => new[] { ImageType.Primary, ImageType.Backdrop };

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        var p = await StashLookup.Performer(_http, item.Name, cancellationToken);
        var images = new List<RemoteImageInfo>();
        if (p == null) return images;
        if (StashLookup.Real(p.image_path)) images.Add(new() { ProviderName = Name, Url = p.image_path, Type = ImageType.Primary });

        using var client = StashLookup.Client(_http);
        var data = await client.Query("query($id:ID!){findImages(filter:{per_page:12},image_filter:{performers:{value:[$id],modifier:INCLUDES}}){images{paths{image}}}}",
            new { id = p.id }, cancellationToken);
        foreach (var image in data.GetProperty("findImages").GetProperty("images").EnumerateArray())
        {
            var url = image.GetProperty("paths").GetProperty("image").GetString();
            if (url == null) continue;
            images.Add(new() { ProviderName = Name, Url = url, Type = ImageType.Primary });
            images.Add(new() { ProviderName = Name, Url = url, Type = ImageType.Backdrop });
        }

        return images;
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => StashLookup.Image(_http, url, cancellationToken);
}

public class StashStudioImages : IRemoteImageProvider
{
    private readonly IHttpClientFactory _http;

    public StashStudioImages(IHttpClientFactory http) => _http = http;

    public string Name => "StashVFS";

    public bool Supports(BaseItem item) => item is Studio;

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => new[] { ImageType.Primary, ImageType.Thumb };

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        using var client = StashLookup.Client(_http);
        var data = await client.Query("query($name:String!){findStudios(filter:{per_page:1},studio_filter:{name:{value:$name,modifier:EQUALS}}){studios{id name image_path}}}",
            new { name = item.Name }, cancellationToken);
        var studio = data.GetProperty("findStudios").GetProperty("studios").Deserialize<List<StashStudio>>().FirstOrDefault();
        return studio != null && StashLookup.Real(studio.image_path)
            ? new[] { ImageType.Primary, ImageType.Thumb }.Select(t => new RemoteImageInfo { ProviderName = Name, Url = studio.image_path, Type = t })
            : Array.Empty<RemoteImageInfo>();
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => StashLookup.Image(_http, url, cancellationToken);
}
