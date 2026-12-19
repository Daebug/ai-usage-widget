using System.IO;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public interface IQuotaProvider
{
    ProviderId Provider { get; }
    string DisplayName { get; }
    Task<ProviderSnapshot> FetchAsync(CancellationToken ct);
}

public static class CliLocator
{
    public static string? FindExecutable(params string[] names)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var dir in dirs)
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Skip invalid PATH entries.
                }
            }
        }

        return null;
    }
}

public static class TimeFormatter
{
    public static string FormatCountdown(DateTimeOffset? resetsAt, DateTimeOffset? now = null)
    {
        if (resetsAt is null) return "—";
        var current = now ?? DateTimeOffset.UtcNow;
        var diff = resetsAt.Value - current;
        if (diff <= TimeSpan.Zero) return "resetting…";

        if (diff.TotalDays >= 1)
        {
            var days = (int)diff.TotalDays;
            return $"{days}d {diff.Hours}h";
        }

        if (diff.TotalHours >= 1)
        {
            return $"{(int)diff.TotalHours}h {diff.Minutes}m";
        }

        if (diff.TotalMinutes >= 1)
        {
            return $"{Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes))}m";
        }

        return "<1m";
    }

    public static string FormatAge(DateTimeOffset? updatedAt, DateTimeOffset? now = null)
    {
        if (updatedAt is null) return "never";
        var current = now ?? DateTimeOffset.UtcNow;
        var diff = current - updatedAt.Value;
        if (diff.TotalSeconds < 20) return "just now";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m ago";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h ago";
        return $"{(int)diff.TotalDays}d ago";
    }

    public static string FormatWindowDuration(int? minutes)
    {
        if (minutes is null or <= 0) return "Limit";
        return minutes.Value switch
        {
            <= 60 => $"{minutes.Value}m Limit",
            < 1440 when minutes.Value % 60 == 0 => $"{minutes.Value / 60}h Limit",
            10080 => "Weekly Limit",
            43200 or 44640 => "Monthly Limit",
            _ when minutes.Value % 1440 == 0 => $"{minutes.Value / 1440}d Limit",
            _ => $"{Math.Round(minutes.Value / 60.0, 1)}h Limit"
        };
    }

    public static string FormatPlanLabel(string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan)) return string.Empty;
        var trimmed = plan.Trim();
        return char.ToUpperInvariant(trimmed[0]) + trimmed[1..].ToLowerInvariant();
    }
}
