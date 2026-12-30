using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

public record Check(bool Ok, string Name, string Detail);
public record LibraryInfo(string Id, string Name, bool Supported, bool Enabled);
public record Preview(int Matched, int Hidden);
public record Status(bool Running, List<string> Lines);

[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("StashVFS")]
public class StashVFSController : ControllerBase
{
    private readonly IHttpClientFactory _http;
    private readonly ITaskManager _tasks;
    private readonly ILibraryManager _library;
    private readonly ILogger<StashVFSController> _log;

    public StashVFSController(IHttpClientFactory http, ITaskManager tasks, ILibraryManager library, ILogger<StashVFSController> log)
    {
        _http = http;
        _tasks = tasks;
        _library = library;
        _log = log;
    }

    [HttpGet("Log")]
    public ActionResult<Status> GetLog() => new Status(SyncTask.Gate.CurrentCount == 0, ActivityLog.Recent());

    [HttpGet("Libraries")]
    public ActionResult<List<LibraryInfo>> GetLibraries() => Run("List libraries", () =>
    {
        var converted = Libraries.Load().Select(c => c.Id).ToHashSet();
        return _library.GetVirtualFolders()
            .Select(f => new LibraryInfo(f.ItemId, f.Name, Libraries.Supported(f), converted.Contains(f.ItemId)))
            .ToList();
    });

    // How many videos would stay, and how many Stash does not know and would be hidden
    [HttpGet("Libraries/{id}/Preview")]
    public async Task<ActionResult<Preview>> GetPreview(string id, CancellationToken token)
    {
        try
        {
            var folder = Libraries.Find(_library, id);
            if (folder == null) return NotFound("Library not found");
            var sources = Libraries.Sources(folder);
            var resolver = new PathResolver(sources);
            using var client = new StashClient(_http.CreateClient(), Plugin.Instance.Configuration);
            var scenes = await client.GetScenes(token);
            var matched = scenes.SelectMany(s => s.files ?? new())
                .Select(f => resolver.Resolve(f.path)).Where(p => p != null).ToHashSet();
            var videos = new[] { ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".m4v", ".ts", ".webm", ".mpg", ".iso" };
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var hidden = sources.Where(Directory.Exists).SelectMany(s => Directory.EnumerateFiles(s, "*", options))
                .Count(f => videos.Contains(Path.GetExtension(f).ToLowerInvariant()) && !matched.Contains(f));
            ActivityLog.Info(_log, $"Preview of {folder.Name}: folders {string.Join(", ", sources)}; {scenes.Count} scenes; {matched.Count} matched; {hidden} unknown to Stash");
            if (matched.Count == 0)
            {
                var example = scenes.SelectMany(s => s.files ?? new()).FirstOrDefault()?.path;
                ActivityLog.Info(_log, $"No match. A Stash file path looks like: {example}");
            }

            return new Preview(matched.Count, hidden);
        }
        catch (Exception ex)
        {
            ActivityLog.Error(_log, ex, "Preview failed");
            return StatusCode(500, ex.Message);
        }
    }

    [HttpPost("Libraries/{id}/Enable")]
    public ActionResult<bool> Enable(string id) => Run("Convert", () =>
    {
        Libraries.Enable(_library, id);
        ActivityLog.Info(_log, $"Converting {Libraries.Find(_library, id)?.Name}");
        _tasks.QueueScheduledTask<SyncTask>();
        return true;
    });

    [HttpPost("Libraries/{id}/Restore")]
    public ActionResult<bool> Restore(string id) => Run("Restore", () =>
    {
        Libraries.Restore(_library, id, _log);
        _library.QueueLibraryScan();
        _tasks.QueueScheduledTask<SyncTask>(); // puts artist providers back when nothing is converted
        return true;
    });

    [HttpPost("Metadata")]
    public ActionResult<bool> Metadata() => Run("Metadata refresh", () =>
    {
        _tasks.QueueScheduledTask<MetadataTask>();
        return true;
    });

    [HttpPost("Sync")]
    public ActionResult<bool> Sync() => Run("Sync", () =>
    {
        _tasks.QueueScheduledTask<SyncTask>();
        return true;
    });

    // Tests the values in the form, saved or not
    [HttpPost("Test")]
    public async Task<ActionResult<List<Check>>> Test([FromBody] PluginConfiguration config, CancellationToken token)
    {
        var checks = new List<Check>();
        try
        {
            using var client = new StashClient(_http.CreateClient(), config);
            var scenes = await client.GetScenes(token);
            checks.Add(new(true, "Stash API", $"Connected, {scenes.Count} scenes"));
        }
        catch (Exception ex)
        {
            ActivityLog.Error(_log, ex, "Connection test failed");
            checks.Add(new(false, "Stash API", ex.Message));
        }

        var root = Plugin.Instance.DefaultVfsPath + "-libraries";
        try
        {
            Directory.CreateDirectory(root);
            var probe = Path.Combine(root, ".probe-" + Guid.NewGuid().ToString("N"));
            System.IO.File.CreateSymbolicLink(probe, "probe-target");
            System.IO.File.Delete(probe);
            checks.Add(new(true, "VFS folder", root + " is writable and allows symlinks"));
        }
        catch (Exception ex)
        {
            ActivityLog.Error(_log, ex, "VFS folder test failed");
            checks.Add(new(false, "VFS folder", root + ": " + ex.Message));
        }

        foreach (var check in checks)
        {
            ActivityLog.Info(_log, $"Test {(check.Ok ? "OK" : "FAIL")} {check.Name}: {check.Detail}");
        }

        return checks;
    }

    // Every failure is logged and its message returned to the page
    private ActionResult<T> Run<T>(string what, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            ActivityLog.Error(_log, ex, what + " failed");
            return StatusCode(500, ex.Message);
        }
    }
}
