using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StashVFS;

// Writes to the Jellyfin log and keeps the last lines for the settings page
public static class ActivityLog
{
    private static readonly Queue<string> Lines = new();

    public static void Info(ILogger log, string message)
    {
        log.LogInformation("StashVFS: {Message}", message);
        Keep(message);
    }

    public static void Error(ILogger log, Exception ex, string message)
    {
        log.LogError(ex, "StashVFS: {Message}", message);
        Keep($"ERROR {message}: {ex.GetType().Name}: {ex.Message}");
    }

    public static List<string> Recent()
    {
        lock (Lines) return Lines.ToList();
    }

    private static void Keep(string message)
    {
        lock (Lines)
        {
            Lines.Enqueue($"{DateTime.Now:HH:mm:ss} {message}");
            while (Lines.Count > 100) Lines.Dequeue();
        }
    }
}
