using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public sealed class ClaudeSnapshotProvider : IQuotaProvider
{
    public ProviderId Provider => ProviderId.Claude;
    public string DisplayName => "Claude";

    public Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(AppPaths.ClaudeSnapshotFile))
            {
                var cliInstalled = AccountActions.FindClaudeExecutable() is not null;
                var hookInstalled = ClaudeHookInstaller.IsInstalled();

                if (!cliInstalled)
                {
                    return Task.FromResult(ProviderSnapshot.Empty(
                        Provider, DisplayName, ProviderStatus.Unavailable, "Claude Code CLI not installed yet"));
                }

                var message = hookInstalled
                    ? "Hook active — sign in & send 1 message in Claude Code"
                    : "Click Connect Claude to enable live usage updates";
                return Task.FromResult(ProviderSnapshot.Empty(
                    Provider, DisplayName, ProviderStatus.NotConfigured, message));
            }

            var json = File.ReadAllText(AppPaths.ClaudeSnapshotFile);
            var snapshot = ParseSnapshotJson(json, DateTimeOffset.UtcNow);
            return Task.FromResult(snapshot);
        }
        catch (Exception ex)
        {
            return Task.FromResult(ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, ex.Message));
        }
    }

    public static ProviderSnapshot ParseSnapshotJson(string json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            DateTimeOffset? updatedAt = null;
            if (root.TryGetProperty("updated_at", out var upd) &&
                upd.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(upd.GetString(), out var dto))
            {
                updatedAt = dto;
            }

            var windows = new List<QuotaWindow>();
            var isStale = updatedAt is not null && (now - updatedAt.Value) > TimeSpan.FromMinutes(30);

            if (TryBuildWindow(root, "five_hour", "5h Limit", isStale, out var fiveHour))
            {
                windows.Add(fiveHour);
            }

            if (TryBuildWindow(root, "seven_day", "Weekly Limit", isStale, out var sevenDay))
            {
                windows.Add(sevenDay);
            }

            string? plan = root.TryGetProperty("plan", out var pl) && pl.ValueKind == JsonValueKind.String
                ? TimeFormatter.FormatPlanLabel(pl.GetString())
                : null;

            if (windows.Count == 0)
            {
                return new ProviderSnapshot(
                    ProviderId.Claude,
                    "Claude",
                    ProviderStatus.NotConfigured,
                    [],
                    updatedAt,
                    PlanLabel: plan,
                    Message: "No subscription rate limits reported in last Claude turn");
            }

            var status = isStale ? ProviderStatus.Stale : ProviderStatus.Ok;
            return new ProviderSnapshot(
                ProviderId.Claude,
                "Claude",
                status,
                windows,
                updatedAt,
                PlanLabel: plan);
        }
        catch (JsonException ex)
        {
            return ProviderSnapshot.Empty(ProviderId.Claude, "Claude", ProviderStatus.Error,
                $"Invalid Claude snapshot: {ex.Message}");
        }
    }

    private static bool TryBuildWindow(
        JsonElement root,
        string propertyName,
        string label,
        bool isStale,
        out QuotaWindow window)
    {
        window = default!;
        if (!root.TryGetProperty(propertyName, out var obj) || obj.ValueKind != JsonValueKind.Object)
            return false;

        if (!obj.TryGetProperty("used_percentage", out var usedEl) || !usedEl.TryGetDouble(out var usedPct))
            return false;

        DateTimeOffset? resetsAt = null;
        if (obj.TryGetProperty("resets_at", out var resetEl))
        {
            if (resetEl.ValueKind == JsonValueKind.Number && resetEl.TryGetInt64(out var epoch) && epoch > 0)
            {
                resetsAt = DateTimeOffset.FromUnixTimeSeconds(epoch);
            }
            else if (resetEl.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(resetEl.GetString(), out var iso))
            {
                resetsAt = iso;
            }
        }

        window = new QuotaWindow(
            $"claude-{propertyName}",
            label,
            Math.Clamp(100.0 - usedPct, 0, 100),
            resetsAt,
            isStale);
        return true;
    }
}

public static class ClaudeHookInstaller
{
    private const string HookMarker = "claude-statusline-hook.ps1";

    public static bool IsInstalled()
    {
        try
        {
            if (!File.Exists(AppPaths.ClaudeSettingsFile)) return false;
            var text = File.ReadAllText(AppPaths.ClaudeSettingsFile);
            return text.Contains(HookMarker, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) Install()
    {
        try
        {
            var scriptPath = EnsureHookScriptDeployed();
            var settingsPath = AppPaths.ClaudeSettingsFile;
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);

            JsonObject root;
            if (File.Exists(settingsPath))
            {
                var backupPath = settingsPath + $".bak.{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Copy(settingsPath, backupPath, overwrite: false);
                var existing = File.ReadAllText(settingsPath);
                root = JsonNode.Parse(existing)?.AsObject() ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            root["statusLine"] = new JsonObject
            {
                ["type"] = "command",
                ["command"] = $"powershell -NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\""
            };

            var options = new JsonSerializerOptions { WriteIndented = true };
            var tmp = settingsPath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(options));
            File.Move(tmp, settingsPath, overwrite: true);

            return (true, $"Installed hook using {scriptPath}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Success, string Message) Remove()
    {
        try
        {
            var settingsPath = AppPaths.ClaudeSettingsFile;
            if (!File.Exists(settingsPath)) return (true, "No settings.json found.");

            var existing = File.ReadAllText(settingsPath);
            var root = JsonNode.Parse(existing)?.AsObject();
            if (root is null) return (true, "Nothing to remove.");

            var backupPath = settingsPath + $".bak.{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(settingsPath, backupPath, overwrite: false);

            var statusLine = root["statusLine"]?.ToJsonString() ?? string.Empty;
            if (!statusLine.Contains(HookMarker, StringComparison.OrdinalIgnoreCase))
            {
                return (true, "Existing statusLine belongs to another tool — left untouched.");
            }

            root.Remove("statusLine");
            var options = new JsonSerializerOptions { WriteIndented = true };
            var tmp = settingsPath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(options));
            File.Move(tmp, settingsPath, overwrite: true);

            return (true, "Removed Claude statusLine hook.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string EnsureHookScriptDeployed()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var source = AppPaths.FindHookScriptPath();
        var dest = Path.Combine(AppPaths.DataDirectory, HookMarker);

        if (File.Exists(source) && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(source, dest, overwrite: true);
            return dest;
        }

        // Extract embedded resource so single-file portable builds work without an external scripts\ folder.
        var assembly = typeof(ClaudeHookInstaller).Assembly;
        using var stream = assembly.GetManifestResourceStream("AIUsageWidget.claude-statusline-hook.ps1");
        if (stream is not null)
        {
            using var fs = File.Create(dest);
            stream.CopyTo(fs);
            return dest;
        }

        if (File.Exists(dest)) return dest;
        throw new FileNotFoundException($"Could not locate or extract {HookMarker}");
    }
}
