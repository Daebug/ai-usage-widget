using System.Windows;
using AIUsageWidget.Services;

namespace AIUsageWidget.Views;

public partial class SettingsWindow : Window
{
    private readonly UsageAggregator _aggregator;
    private readonly UpdateService _updateService;
    private readonly Action _onSaved;
    private readonly Action _onUninstallExit;
    private readonly Func<UpdateInfo, Task> _installUpdate;
    private UpdateInfo? _foundUpdate;

    public SettingsWindow(
        UsageAggregator aggregator,
        UpdateService updateService,
        Action onSaved,
        Action onUninstallExit,
        Func<UpdateInfo, Task> installUpdate)
    {
        InitializeComponent();
        _aggregator = aggregator;
        _updateService = updateService;
        _onSaved = onSaved;
        _onUninstallExit = onUninstallExit;
        _installUpdate = installUpdate;

        var cfg = _aggregator.Config;
        ChkAntigravity.IsChecked = cfg.EnableAntigravity;
        ChkCodex.IsChecked = cfg.EnableCodex;
        ChkClaude.IsChecked = cfg.EnableClaude;
        PollSlider.Value = cfg.PollIntervalSeconds;
        OpacitySlider.Value = cfg.Opacity;
        ChkAlerts.IsChecked = cfg.AlertsEnabled;
        AlertSlider.Value = cfg.LowQuotaAlertPercent;
        ChkAlwaysOnTop.IsChecked = cfg.AlwaysOnTop;
        ChkAutoUpdates.IsChecked = cfg.AutoCheckUpdates;
        ChkStartup.IsChecked = StartupShortcutHelper.IsEnabled();
        AppVersionText.Text = $"v{UpdateService.CurrentVersion}";
        UpdateStatusText.Text = cfg.LastUpdateCheck is null
            ? $"Repo: {UpdateService.GitHubRepo}"
            : $"Last checked {TimeFormatter.FormatAge(cfg.LastUpdateCheck)} · {UpdateService.GitHubRepo}";

        UpdateLabels();
        UpdateHookStatus();
        UpdateConnectButtons();
    }

    private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_foundUpdate is not null)
        {
            var info = _foundUpdate;
            Close();
            await _installUpdate(info);
            return;
        }

        CheckUpdatesBtn.IsEnabled = false;
        UpdateStatusText.Text = "Checking GitHub for updates…";
        var (update, error) = await _updateService.CheckForUpdateAsync(CancellationToken.None, silentOnFailure: false);
        CheckUpdatesBtn.IsEnabled = true;

        var cfg = _aggregator.Config;
        cfg.LastUpdateCheck = DateTimeOffset.UtcNow;
        _aggregator.UpdateConfig(cfg);

        if (update is not null)
        {
            _foundUpdate = update;
            UpdateStatusText.Text = $"New version v{update.Version} is available!";
            CheckUpdatesBtn.Content = $"Update to v{update.Version}";
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            UpdateStatusText.Text = error;
        }
        else
        {
            UpdateStatusText.Text = $"You're up to date (v{UpdateService.CurrentVersion}).";
        }
    }

    private void UpdateConnectButtons()
    {
        ConnectAgyBtn.Content = AccountActions.FindAgyExecutable() is null ? "Install Antigravity" : "Sign in Antigravity";
        ConnectCodexBtn.Content = AccountActions.FindCodexExecutable() is null ? "Install Codex" : "Sign in ChatGPT";
        ConnectClaudeBtn.Content = AccountActions.FindClaudeExecutable() is null ? "Install Claude" : "Open / Sign in Claude";
    }

    private void ConnectAgyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (AccountActions.FindAgyExecutable() is null)
            AccountActions.LaunchInstall(Models.ProviderId.Antigravity, () => _ = _aggregator.RefreshAllAsync());
        else
            AccountActions.LaunchSignIn(Models.ProviderId.Antigravity, () => _ = _aggregator.RefreshAllAsync());
    }

    private void ConnectCodexBtn_Click(object sender, RoutedEventArgs e)
    {
        if (AccountActions.FindCodexExecutable() is null)
            AccountActions.LaunchInstall(Models.ProviderId.Codex, () => _ = _aggregator.RefreshAllAsync());
        else
            AccountActions.LaunchSignIn(Models.ProviderId.Codex, () => _ = _aggregator.RefreshAllAsync());
    }

    private void ConnectClaudeBtn_Click(object sender, RoutedEventArgs e)
    {
        ClaudeHookInstaller.Install();
        UpdateHookStatus();
        if (AccountActions.FindClaudeExecutable() is null)
            AccountActions.LaunchInstall(Models.ProviderId.Claude, () => _ = _aggregator.RefreshAllAsync());
        else
            AccountActions.LaunchSignIn(Models.ProviderId.Claude, () => _ = _aggregator.RefreshClaudeOnlyAsync());
    }

    private void UpdateLabels()
    {
        PollValueText.Text = $"{(int)PollSlider.Value}s";
        OpacityValueText.Text = $"{Math.Round(OpacitySlider.Value * 100)}%";
        AlertValueText.Text = $"{(int)AlertSlider.Value}%";
    }

    private void UpdateHookStatus(string? overrideMessage = null)
    {
        var installed = ClaudeHookInstaller.IsInstalled();
        HookStatusText.Text = overrideMessage ?? (installed
            ? "Installed in ~/.claude/settings.json. Updates automatically after each Claude Code response."
            : "Not installed. Click Install Hook to back up ~/.claude/settings.json and capture local rate limits.");
        RemoveHookBtn.IsEnabled = installed;
    }

    private void PollSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) UpdateLabels();
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) UpdateLabels();
    }

    private void AlertSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) UpdateLabels();
    }

    private void InstallHookBtn_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = ClaudeHookInstaller.Install();
        UpdateHookStatus(ok ? $"✓ {msg}" : $"Failed: {msg}");
        _ = _aggregator.RefreshClaudeOnlyAsync();
    }

    private void RemoveHookBtn_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = ClaudeHookInstaller.Remove();
        UpdateHookStatus(ok ? $"✓ {msg}" : $"Failed: {msg}");
        _ = _aggregator.RefreshClaudeOnlyAsync();
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _aggregator.Config;
        cfg.EnableAntigravity = ChkAntigravity.IsChecked == true;
        cfg.EnableCodex = ChkCodex.IsChecked == true;
        cfg.EnableClaude = ChkClaude.IsChecked == true;
        cfg.PollIntervalSeconds = (int)PollSlider.Value;
        cfg.Opacity = OpacitySlider.Value;
        cfg.AlertsEnabled = ChkAlerts.IsChecked == true;
        cfg.LowQuotaAlertPercent = (int)AlertSlider.Value;
        cfg.AlwaysOnTop = ChkAlwaysOnTop.IsChecked == true;
        cfg.AutoCheckUpdates = ChkAutoUpdates.IsChecked == true;

        StartupShortcutHelper.SetEnabled(ChkStartup.IsChecked == true);
        _aggregator.UpdateConfig(cfg);
        _onSaved();
        Close();
    }

    private void UninstallBtn_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            this,
            "Uninstall AI Usage Widget from this PC?\n\n" +
            "This will:\n" +
            "• Remove the Claude statusLine hook (backs up ~/.claude/settings.json)\n" +
            "• Remove the Start Menu and Start with Windows shortcuts\n" +
            "• Delete %LOCALAPPDATA%\\AIUsageWidget\\ settings and cache\n" +
            "• Delete AIUsageWidget.exe after closing\n\n" +
            "Your agy, codex, and claude CLIs and account logins will NOT be touched.",
            "Uninstall AI Usage Widget",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (result != MessageBoxResult.Yes) return;

        _aggregator.StopWatching();
        var (ok, warning) = Uninstaller.PerformUninstall(deleteExecutable: true);
        if (!ok && !string.IsNullOrWhiteSpace(warning))
        {
            MessageBox.Show(
                this,
                $"Uninstall finished with minor warnings:\n\n{warning}",
                "Uninstall AI Usage Widget",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        Close();
        _onUninstallExit();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => Close();
}
