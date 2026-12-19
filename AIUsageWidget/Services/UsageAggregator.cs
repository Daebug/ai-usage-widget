using System.Collections.Concurrent;
using System.IO;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public sealed class UsageAggregator : IDisposable
{
    private readonly IQuotaProvider[] _providers;
    private readonly ConfigStore _configStore;
    private readonly ConcurrentDictionary<ProviderId, ProviderSnapshot> _latest = new();
    private readonly HashSet<string> _alertedWindows = [];
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private FileSystemWatcher? _claudeWatcher;
    private Timer? _claudeDebounce;

    public AppConfig Config { get; private set; }

    public event Action<IReadOnlyList<ProviderSnapshot>>? SnapshotsUpdated;
    public event Action<string, string>? LowQuotaAlert;
    public event Action<bool>? RefreshStateChanged;

    public UsageAggregator(ConfigStore configStore)
    {
        _configStore = configStore;
        Config = configStore.Load();
        _providers =
        [
            new AntigravityProvider(),
            new CodexProvider(),
            new ClaudeSnapshotProvider()
        ];

        foreach (var p in _providers)
        {
            _latest[p.Provider] = ProviderSnapshot.Empty(p.Provider, p.DisplayName, ProviderStatus.Loading, "Checking…");
        }

        var cached = configStore.LoadUsageCache();
        if (cached is not null)
        {
            foreach (var snapshot in cached.Snapshots)
            {
                _latest[snapshot.Provider] = AsCached(snapshot);
            }
        }
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        SetupClaudeWatcher();
        _loopTask = RunLoopAsync(_cts.Token);
    }

    public void UpdateConfig(AppConfig config)
    {
        Config = config;
        _configStore.Save(config);
        PublishSnapshots();
        _ = RefreshAllAsync();
    }

    public async Task RefreshAllAsync()
    {
        if (_cts is null || !await _refreshLock.WaitAsync(0)) return;
        RefreshStateChanged?.Invoke(true);

        try
        {
            var tasks = _providers
                .Where(p => Config.IsEnabled(p.Provider))
                .Select(async p =>
                {
                    var snap = await p.FetchAsync(_cts.Token);
                    _latest[p.Provider] = snap;
                    CheckLowQuotaAlerts(snap);
                });

            await Task.WhenAll(tasks);
            PublishSnapshots();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            _refreshLock.Release();
            RefreshStateChanged?.Invoke(false);
        }
    }

    public async Task RefreshClaudeOnlyAsync()
    {
        if (_cts is null || !Config.EnableClaude) return;
        var claude = _providers.First(p => p.Provider == ProviderId.Claude);
        var snap = await claude.FetchAsync(_cts.Token);
        _latest[ProviderId.Claude] = snap;
        CheckLowQuotaAlerts(snap);
        PublishSnapshots();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        await RefreshAllAsync();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var delay = TimeSpan.FromSeconds(Math.Clamp(Config.PollIntervalSeconds, 30, 600));
                await Task.Delay(delay, ct);
                await RefreshAllAsync();
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void SetupClaudeWatcher()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            _claudeDebounce = new Timer(_ => _ = RefreshClaudeOnlyAsync(), null, Timeout.Infinite, Timeout.Infinite);

            _claudeWatcher = new FileSystemWatcher(AppPaths.DataDirectory, Path.GetFileName(AppPaths.ClaudeSnapshotFile))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true
            };

            void OnChange(object sender, FileSystemEventArgs e)
                => _claudeDebounce?.Change(TimeSpan.FromMilliseconds(350), Timeout.InfiniteTimeSpan);

            _claudeWatcher.Changed += OnChange;
            _claudeWatcher.Created += OnChange;
            _claudeWatcher.Renamed += OnChange;
        }
        catch
        {
            // Polling loop still refreshes Claude snapshot periodically.
        }
    }

    private void CheckLowQuotaAlerts(ProviderSnapshot snapshot)
    {
        if (!Config.AlertsEnabled || snapshot.Status != ProviderStatus.Ok) return;

        foreach (var w in snapshot.Windows)
        {
            var alertKey = $"{snapshot.Provider}:{w.Id}:{w.ResetsAt?.ToUnixTimeSeconds() ?? 0}";
            if (w.RemainingPercent <= Config.LowQuotaAlertPercent)
            {
                if (_alertedWindows.Add(alertKey))
                {
                    LowQuotaAlert?.Invoke(
                        $"{snapshot.DisplayName} quota low",
                        $"{w.Label}: {Math.Round(w.RemainingPercent)}% remaining (resets {TimeFormatter.FormatCountdown(w.ResetsAt)}).");
                }
            }
            else
            {
                _alertedWindows.Remove(alertKey);
            }
        }
    }

    private void PublishSnapshots()
    {
        var ordered = _providers
            .Where(p => Config.IsEnabled(p.Provider))
            .Select(p => _latest[p.Provider])
            .ToList();

        _configStore.SaveUsageCache(_providers.Select(p => _latest[p.Provider]).ToList());
        SnapshotsUpdated?.Invoke(ordered);
    }

    private static ProviderSnapshot AsCached(ProviderSnapshot snapshot)
        => snapshot with
        {
            Status = snapshot.Status == ProviderStatus.Ok ? ProviderStatus.Stale : snapshot.Status,
            Windows = snapshot.Windows.Select(window => window with { IsStale = true }).ToList(),
            Message = string.IsNullOrWhiteSpace(snapshot.Message)
                ? "Showing cached data while refreshing…"
                : snapshot.Message
        };

    public void StopWatching()
    {
        try
        {
            _claudeDebounce?.Dispose();
            _claudeDebounce = null;
            if (_claudeWatcher is not null)
            {
                _claudeWatcher.EnableRaisingEvents = false;
                _claudeWatcher.Dispose();
                _claudeWatcher = null;
            }
        }
        catch
        {
            // Best-effort cleanup before uninstall.
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        StopWatching();
        _refreshLock.Dispose();
        _cts?.Dispose();
    }
}
