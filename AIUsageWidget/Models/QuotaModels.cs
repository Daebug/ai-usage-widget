namespace AIUsageWidget.Models;

public enum ProviderId
{
    Antigravity,
    Codex,
    Claude
}

public enum ProviderStatus
{
    Loading,
    Ok,
    Stale,
    NotConfigured,
    Unavailable,
    Error
}

public sealed record QuotaWindow(
    string Id,
    string Label,
    double RemainingPercent,
    DateTimeOffset? ResetsAt,
    bool IsStale = false,
    string? Detail = null)
{
    public double ClampedRemaining => Math.Clamp(RemainingPercent, 0, 100);
    public double UsedPercent => 100 - ClampedRemaining;
}

public sealed record ProviderSnapshot(
    ProviderId Provider,
    string DisplayName,
    ProviderStatus Status,
    IReadOnlyList<QuotaWindow> Windows,
    DateTimeOffset? LastUpdated = null,
    string? PlanLabel = null,
    string? Message = null)
{
    public static ProviderSnapshot Empty(ProviderId provider, string displayName, ProviderStatus status, string? message = null)
        => new(provider, displayName, status, [], null, null, message);
}

public sealed class AppConfig
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowVisible { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public bool CompactMode { get; set; }
    public double Opacity { get; set; } = 0.96;
    public int PollIntervalSeconds { get; set; } = 90;
    public int LowQuotaAlertPercent { get; set; } = 15;
    public bool AlertsEnabled { get; set; } = true;
    public bool EnableAntigravity { get; set; } = true;
    public bool EnableCodex { get; set; } = true;
    public bool EnableClaude { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public bool InstallPromptDismissed { get; set; }

    public bool IsEnabled(ProviderId id) => id switch
    {
        ProviderId.Antigravity => EnableAntigravity,
        ProviderId.Codex => EnableCodex,
        ProviderId.Claude => EnableClaude,
        _ => true
    };
}

public sealed record UsageSnapshotCache(
    IReadOnlyList<ProviderSnapshot> Snapshots,
    DateTimeOffset CachedAt);
