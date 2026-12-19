using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public sealed class AntigravityProvider : IQuotaProvider
{
    public ProviderId Provider => ProviderId.Antigravity;
    public string DisplayName => "Antigravity";

    private ProviderSnapshot? _lastGood;

    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var agyPath = AccountActions.FindAgyExecutable();
        if (agyPath is null)
        {
            return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Unavailable, "agy CLI not installed yet");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = agyPath,
                Arguments = "usage --json",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return FallbackOrError("Failed to start agy CLI");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                var detail = string.IsNullOrWhiteSpace(stderr)
                    ? $"agy exited with code {process.ExitCode}"
                    : stderr.Trim().Split('\n')[0];
                return FallbackOrError(detail);
            }

            var parsed = ParseUsageJson(stdout, DateTimeOffset.UtcNow);
            if (parsed.Status == ProviderStatus.Ok)
            {
                _lastGood = parsed;
            }
            return parsed;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return FallbackOrError("Timed out querying agy usage");
        }
        catch (Exception ex)
        {
            return FallbackOrError(ex.Message);
        }
    }

    private ProviderSnapshot FallbackOrError(string message)
    {
        if (_lastGood is not null)
        {
            return _lastGood with
            {
                Status = ProviderStatus.Stale,
                Message = message,
                Windows = _lastGood.Windows.Select(w => w with { IsStale = true }).ToList()
            };
        }

        return ProviderSnapshot.Empty(Provider, DisplayName, ProviderStatus.Error, message);
    }

    public static ProviderSnapshot ParseUsageJson(string json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("status", out var statusEl) &&
                !string.Equals(statusEl.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                return ProviderSnapshot.Empty(ProviderId.Antigravity, "Antigravity", ProviderStatus.Error,
                    $"agy returned status: {statusEl.GetString()}");
            }

            if (!root.TryGetProperty("command", out var cmd) ||
                !cmd.TryGetProperty("data", out var data))
            {
                return ProviderSnapshot.Empty(ProviderId.Antigravity, "Antigravity", ProviderStatus.Error,
                    "Unexpected agy usage response format");
            }

            var windows = new List<QuotaWindow>();
            if (data.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var group in groups.EnumerateArray())
                {
                    var groupName = group.TryGetProperty("name", out var gn) ? gn.GetString() : null;
                    if (!group.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var bucket in buckets.EnumerateArray())
                    {
                        var id = bucket.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                        var window = bucket.TryGetProperty("window", out var wEl) ? wEl.GetString() : null;
                        var name = bucket.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;

                        double remainingPct = 0;
                        if (bucket.TryGetProperty("remaining_fraction", out var rf) && rf.TryGetDouble(out var frac))
                        {
                            remainingPct = Math.Clamp(frac * 100.0, 0, 100);
                        }
                        else if (bucket.TryGetProperty("remaining_percent", out var rp) && rp.TryGetDouble(out var pct))
                        {
                            remainingPct = Math.Clamp(pct, 0, 100);
                        }

                        DateTimeOffset? resetsAt = null;
                        if (bucket.TryGetProperty("reset_time", out var rt) &&
                            rt.ValueKind == JsonValueKind.String &&
                            DateTimeOffset.TryParse(rt.GetString(), out var dto))
                        {
                            resetsAt = dto;
                        }

                        var label = BuildLabel(groupName, window, name, groups.GetArrayLength());
                        var detail = bucket.TryGetProperty("description", out var desc) ? desc.GetString() : null;
                        windows.Add(new QuotaWindow(id, label, remainingPct, resetsAt, false, detail));
                    }
                }
            }

            if (windows.Count == 0)
            {
                var summary = data.TryGetProperty("description", out var d) ? d.GetString() : null;
                return new ProviderSnapshot(
                    ProviderId.Antigravity,
                    "Antigravity",
                    ProviderStatus.Ok,
                    [],
                    now,
                    Message: string.IsNullOrWhiteSpace(summary) ? "No bucketed quota reported" : summary);
            }

            return new ProviderSnapshot(
                ProviderId.Antigravity,
                "Antigravity",
                ProviderStatus.Ok,
                windows,
                now);
        }
        catch (JsonException ex)
        {
            return ProviderSnapshot.Empty(ProviderId.Antigravity, "Antigravity", ProviderStatus.Error,
                $"Invalid JSON from agy: {ex.Message}");
        }
    }

    private static string BuildLabel(string? groupName, string? window, string? bucketName, int groupCount)
    {
        var windowPart = window?.ToLowerInvariant() switch
        {
            "five_hour" or "5h" => "5h Limit",
            "weekly" => "Weekly Limit",
            "daily" => "Daily Limit",
            "monthly" => "Monthly Limit",
            _ => !string.IsNullOrWhiteSpace(bucketName)
                ? bucketName.Replace(" Remaining", "", StringComparison.OrdinalIgnoreCase).Trim()
                : "Limit"
        };

        if (groupCount > 1 && !string.IsNullOrWhiteSpace(groupName))
        {
            var shortGroup = groupName.Replace(" Models", "", StringComparison.OrdinalIgnoreCase).Trim();
            return $"{shortGroup} · {windowPart}";
        }

        return windowPart;
    }
}
