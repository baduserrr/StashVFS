using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.StashVFS;

public record Named(string name);
public record Performer(string id, string name, string image_path);
public record VideoFile(string path, int? width, int? height);
public record Paths(string screenshot);
public record Group(string id, string name, string synopsis, string date, string front_image_path, Named studio,
    string director, int? rating100, List<Named> tags);
public record GroupEntry(int? scene_index, Group group);
public record Scene(string id, string title, string details, string date, int? rating100, List<VideoFile> files,
    Paths paths, Named studio, List<Named> tags, List<Performer> performers, List<GroupEntry> groups, string director);

public sealed class StashClient : IDisposable
{
    private const string ScenesQuery = "{ findScenes(filter: {per_page: -1}) { scenes { id title details date rating100 director "
        + "files { path width height } paths { screenshot } studio { name } tags { name } performers { id name image_path } "
        + "groups { scene_index group { id name synopsis date front_image_path studio { name } director rating100 tags { name } } } } } }";

    private readonly HttpClient _http;
    private readonly string _base;

    public StashClient(HttpClient http, PluginConfiguration config)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromMinutes(5);
        _base = config.StashUrl.Trim().TrimEnd('/');
        if (_base.EndsWith("/graphql", StringComparison.OrdinalIgnoreCase)) _base = _base[..^8];
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _http.DefaultRequestHeaders.Add("ApiKey", config.ApiKey.Trim());
        }
    }

    public async Task<List<Scene>> GetScenes(CancellationToken token)
        => (await Query(ScenesQuery, null, token)).GetProperty("findScenes").GetProperty("scenes").Deserialize<List<Scene>>();

    public async Task<JsonElement> Query(string query, object variables, CancellationToken token)
    {
        var body = new StringContent(JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(_base + "/graphql", body, token);
        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            throw new InvalidOperationException(code == 401
                ? "Stash rejected the API key (HTTP 401)"
                : $"Stash answered HTTP {code} {response.ReasonPhrase} at {_base}/graphql");
        }

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        if (json.RootElement.TryGetProperty("errors", out var errors))
        {
            throw new InvalidOperationException("Stash: " + errors[0].GetProperty("message").GetString());
        }

        return json.RootElement.GetProperty("data").Clone();
    }

    // Stash may report itself as localhost: keep its path, use the configured host. The ApiKey header goes along.
    public async Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken token)
    {
        var response = await _http.GetAsync(_base + new Uri(url).PathAndQuery, token);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (!response.IsSuccessStatusCode || type?.StartsWith("image/", StringComparison.Ordinal) != true)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"Stash did not return an image (HTTP {code}, {type}). Check the API key.");
        }

        return response;
    }

    public async Task<byte[]> GetImage(string url, CancellationToken token)
    {
        using var response = await GetImageResponse(url, token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    public void Dispose() => _http.Dispose();
}
