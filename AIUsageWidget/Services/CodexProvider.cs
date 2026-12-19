using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public sealed class CodexProvider : IQuotaProvider
{
    public ProviderId Provider => ProviderId.Codex;
    public string DisplayName => "ChatGPT / Codex";

    private ProviderSnapshot? _lastGood;

    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var live = await FetchFromAppServerAsync(ct);
        if (live.Status == ProviderStatus.Ok)
        {
            _lastGood = live;
            return live;
        }

        var fromLogs = TryReadLatestSessionFallback();
        if (fromLogs is not null)
        {
            return fromLogs with { Message = live.Message ?? "Showing latest local session snapshot" };
        }

        if (_lastGood is not null)
        {
            return _lastGood with
            {
                Status = ProviderStatus.Stale,
                Message = live.Message,
                Windows = _lastGood.Windows.Select(w => w with { IsStale = true }).ToList()
            };
        }

        return live;
    }

    private async Task<ProviderSnapshot> FetchFromAppServerAsync(CancellationToken ct)
    {
        var codexPath = AccountActions.FindCodexExecutable();
        if (codexPath is null)
        {
            return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Unavailable, "codex CLI not installed yet");
        }

        var isCmd = codexPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo
        {
            FileName = isCmd ? "cmd.exe" : codexPath,
            Arguments = isCmd ? $"/c \"{codexPath}\" app-server" : "app-server",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, "Failed to start codex app-server");
            }

            await process.StandardInput.WriteLineAsync(
                "{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"ai-usage-widget\",\"version\":\"1.0.0\"},\"capabilities\":{}}}");
            await process.StandardInput.FlushAsync(timeoutCts.Token);

            var initReply = await ReadResponseForIdAsync(process.StandardOutput, 1, timeoutCts.Token);
            if (initReply is null)
            {
                return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, "codex app-server handshake failed");
            }

            await process.StandardInput.WriteLineAsync("{\"method\":\"initialized\",\"params\":{}}");
            await process.StandardInput.WriteLineAsync("{\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}");
            await process.StandardInput.FlushAsync(timeoutCts.Token);

            var rateLimitReply = await ReadResponseForIdAsync(process.StandardOutput, 2, timeoutCts.Token);
            if (rateLimitReply is null)
            {
                return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, "No rate-limit reply from codex");
            }

            return ParseRateLimitsRpc(rateLimitReply, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, "Timed out querying codex limits");
        }
        catch (Exception ex)
        {
            return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, ex.Message);
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Ignore kill race.
                }
                process.Dispose();
            }
        }
    }

    private static async Task<string?> ReadResponseForIdAsync(StreamReader reader, int targetId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) return null;
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("id", out var idEl) &&
                    idEl.ValueKind == JsonValueKind.Number &&
                    idEl.GetInt32() == targetId)
                {
                    return line;
                }
            }
            catch (JsonException)
            {
                // Ignore any non-JSON diagnostic lines.
            }
        }

        return null;
    }

    public static ProviderSnapshot ParseRateLimitsRpc(string json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var err))
            {
                var msg = err.TryGetProperty("message", out var m) ? m.GetString() : "RPC error from codex";
                return ProviderSnapshot.Empty(ProviderId.Codex, "ChatGPT / Codex", ProviderStatus.Error, msg);
            }

            if (!root.TryGetProperty("result", out var result))
            {
                return ProviderSnapshot.Empty(ProviderId.Codex, "ChatGPT / Codex", ProviderStatus.Error, "Missing result from codex");
            }

            if (!result.TryGetProperty("rateLimits", out var rateLimits) || rateLimits.ValueKind != JsonValueKind.Object)
            {
                return ProviderSnapshot.Empty(ProviderId.Codex, "ChatGPT / Codex", ProviderStatus.NotConfigured,
                    "No rate limits reported (sign in to Codex?)");
            }

            var windows = new List<QuotaWindow>();
            string? planType = rateLimits.TryGetProperty("planType", out var pt) ? pt.GetString() : null;

            ExtractRateLimitWindows(rateLimits, prefix: null, isStale: false, windows);

            if (result.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object)
            {
                var primaryId = rateLimits.TryGetProperty("limitId", out var lid) ? lid.GetString() : null;
                foreach (var prop in byId.EnumerateObject())
                {
                    if (string.Equals(prop.Name, primaryId, StringComparison.OrdinalIgnoreCase)) continue;
                    var limitName = prop.Value.TryGetProperty("limitName", out var ln) ? ln.GetString() : prop.Name;
                    ExtractRateLimitWindows(prop.Value, prefix: limitName, isStale: false, windows);
                }
            }

            string? message = null;
            if (rateLimits.TryGetProperty("credits", out var credits) &&
                credits.ValueKind == JsonValueKind.Object &&
                credits.TryGetProperty("hasCredits", out var hc) && hc.ValueKind == JsonValueKind.True &&
                credits.TryGetProperty("balance", out var bal) && bal.ValueKind != JsonValueKind.Null)
            {
                message = $"Credits: {bal}";
            }

            return new ProviderSnapshot(
                ProviderId.Codex,
                "ChatGPT / Codex",
                ProviderStatus.Ok,
                windows,
                now,
                PlanLabel: TimeFormatter.FormatPlanLabel(planType),
                Message: message);
        }
        catch (JsonException ex)
        {
            return ProviderSnapshot.Empty(ProviderId.Codex, "ChatGPT / Codex", ProviderStatus.Error,
                $"Invalid JSON from codex: {ex.Message}");
        }
    }

    public static ProviderSnapshot? ParseSessionJsonlLine(string line, DateTimeOffset fileTimestamp)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (!FindRateLimitsElement(doc.RootElement, out var rl))
            {
                return null;
            }

            var windows = new List<QuotaWindow>();
            string? planType = rl.TryGetProperty("plan_type", out var pt1) ? pt1.GetString()
                : rl.TryGetProperty("planType", out var pt2) ? pt2.GetString() : null;

            ExtractRateLimitWindows(rl, prefix: null, isStale: true, windows);
            if (windows.Count == 0) return null;

            var timestamp = fileTimestamp;
            if (doc.RootElement.TryGetProperty("timestamp", out var ts) &&
                ts.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(ts.GetString(), out var parsedTs))
            {
                timestamp = parsedTs;
            }

            return new ProviderSnapshot(
                ProviderId.Codex,
                "ChatGPT / Codex",
                ProviderStatus.Stale,
                windows,
                timestamp,
                PlanLabel: TimeFormatter.FormatPlanLabel(planType));
        }
        catch
        {
            return null;
        }
    }

    private static ProviderSnapshot? TryReadLatestSessionFallback()
    {
        try
        {
            if (!Directory.Exists(AppPaths.CodexSessionsDirectory)) return null;

            var recentFiles = Directory.EnumerateFiles(AppPaths.CodexSessionsDirectory, "*.jsonl", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(5);

            foreach (var file in recentFiles)
            {
                var lines = ReadTailLines(file.FullName, 200);
                for (var i = lines.Count - 1; i >= 0; i--)
                {
                    if (!lines[i].Contains("rate_limits", StringComparison.OrdinalIgnoreCase) &&
                        !lines[i].Contains("rateLimits", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var parsed = ParseSessionJsonlLine(lines[i], file.LastWriteTimeUtc);
                    if (parsed is not null) return parsed;
                }
            }
        }
        catch
        {
            // Ignore unreadable session logs.
        }

        return null;
    }

    private static List<string> ReadTailLines(string path, int maxLines)
    {
        var result = new List<string>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs);
        while (sr.ReadLine() is { } line)
        {
            result.Add(line);
            if (result.Count > maxLines)
            {
                result.RemoveAt(0);
            }
        }
        return result;
    }

    private static bool FindRateLimitsElement(JsonElement el, out JsonElement found)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                if ((prop.NameEquals("rate_limits") || prop.NameEquals("rateLimits")) &&
                    prop.Value.ValueKind == JsonValueKind.Object)
                {
                    found = prop.Value;
                    return true;
                }

                if (FindRateLimitsElement(prop.Value, out found))
                {
                    return true;
                }
            }
        }

        found = default;
        return false;
    }

    private static void ExtractRateLimitWindows(JsonElement rl, string? prefix, bool isStale, List<QuotaWindow> windows)
    {
        if (rl.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.Object)
        {
            var win = BuildWindow("primary", primary, prefix, isStale);
            if (win is not null) windows.Add(win);
        }

        if (rl.TryGetProperty("secondary", out var secondary) && secondary.ValueKind == JsonValueKind.Object)
        {
            var win = BuildWindow("secondary", secondary, prefix, isStale);
            if (win is not null) windows.Add(win);
        }
    }

    private static QuotaWindow? BuildWindow(string key, JsonElement el, string? prefix, bool isStale)
    {
        double? usedPct = TryGetDouble(el, "usedPercent") ?? TryGetDouble(el, "used_percent");
        if (usedPct is null) return null;

        int? durationMins = TryGetInt(el, "windowDurationMins") ?? TryGetInt(el, "window_minutes");
        long? resetsEpoch = TryGetLong(el, "resetsAt") ?? TryGetLong(el, "resets_at");

        DateTimeOffset? resetsAt = resetsEpoch is > 0
            ? DateTimeOffset.FromUnixTimeSeconds(resetsEpoch.Value)
            : null;

        var label = TimeFormatter.FormatWindowDuration(durationMins);
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            label = $"{prefix} · {label}";
        }

        var id = string.IsNullOrWhiteSpace(prefix) ? $"codex-{key}" : $"codex-{prefix}-{key}";
        return new QuotaWindow(id, label, Math.Clamp(100.0 - usedPct.Value, 0, 100), resetsAt, isStale);
    }

    private static double? TryGetDouble(JsonElement el, string name)
        => el.TryGetProperty(name, out var prop) && prop.TryGetDouble(out var v) ? v : null;

    private static int? TryGetInt(JsonElement el, string name)
        => el.TryGetProperty(name, out var prop) && prop.TryGetInt32(out var v) ? v : null;

    private static long? TryGetLong(JsonElement el, string name)
        => el.TryGetProperty(name, out var prop) && prop.TryGetInt64(out var v) ? v : null;
}
