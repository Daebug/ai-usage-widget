using System.IO;
using System.Text.Json;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AIUsageWidget");

    public static string ConfigFile => Path.Combine(DataDirectory, "config.json");
    public static string UsageCacheFile => Path.Combine(DataDirectory, "usage_cache.json");
    public static string ClaudeSnapshotFile => Path.Combine(DataDirectory, "claude_snapshot.json");
    public static string ClaudeSettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".claude",
        "settings.json");

    public static string CodexSessionsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".codex",
        "sessions");

    public static string StartupShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        "AI Usage Widget.lnk");

    public static string FindHookScriptPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "scripts", "claude-statusline-hook.ps1"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "scripts", "claude-statusline-hook.ps1")),
            Path.Combine(DataDirectory, "claude-statusline-hook.ps1")
        };

        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }
}

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public AppConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
            {
                var json = File.ReadAllText(AppPaths.ConfigFile);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg is not null)
                {
                    Normalize(cfg);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to defaults on unreadable config.
        }

        return new AppConfig();
    }

    public void Save(AppConfig config)
    {
        try
        {
            Normalize(config);
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions));
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        }
        catch
        {
            // Best-effort persistence.
        }
    }

    public UsageSnapshotCache? LoadUsageCache()
    {
        try
        {
            if (!File.Exists(AppPaths.UsageCacheFile)) return null;
            var json = File.ReadAllText(AppPaths.UsageCacheFile);
            return JsonSerializer.Deserialize<UsageSnapshotCache>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void SaveUsageCache(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var cache = new UsageSnapshotCache(snapshots, DateTimeOffset.UtcNow);
            var tmp = AppPaths.UsageCacheFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache, JsonOptions));
            File.Move(tmp, AppPaths.UsageCacheFile, overwrite: true);
        }
        catch
        {
            // Best-effort persistence.
        }
    }

    private static void Normalize(AppConfig config)
    {
        config.PollIntervalSeconds = Math.Clamp(config.PollIntervalSeconds, 30, 600);
        config.Opacity = Math.Clamp(config.Opacity, 0.55, 1.0);
        config.LowQuotaAlertPercent = Math.Clamp(config.LowQuotaAlertPercent, 1, 50);
    }
}
