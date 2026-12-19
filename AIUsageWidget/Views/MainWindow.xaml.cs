using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AIUsageWidget.Models;
using AIUsageWidget.Services;

namespace AIUsageWidget.Views;

public partial class MainWindow : Window
{
    private readonly UsageAggregator _aggregator;
    private readonly ConfigStore _configStore;
    private readonly Action _openSettings;
    private readonly Action _exitApp;
    private readonly UpdateService _updateService;
    private readonly Func<Task> _checkUpdatesNow;
    private readonly DispatcherTimer _uiTickTimer;

    private IReadOnlyList<ProviderSnapshot> _currentSnapshots = [];
    private DateTimeOffset? _lastRefreshAt;
    private UpdateInfo? _availableUpdate;
    private bool _isUpdating;
    private bool _isRefreshAnimating;

    public MainWindow(
        UsageAggregator aggregator,
        ConfigStore configStore,
        UpdateService updateService,
        Action openSettings,
        Action exitApp,
        Func<Task> checkUpdatesNow)
    {
        InitializeComponent();
        _aggregator = aggregator;
        _configStore = configStore;
        _updateService = updateService;
        _openSettings = openSettings;
        _exitApp = exitApp;
        _checkUpdatesNow = checkUpdatesNow;
        VersionText.Text = $"v{UpdateService.CurrentVersion}";

        _aggregator.SnapshotsUpdated += snapshots =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Fade cards in only when the provider set changes; plain data updates would otherwise blink the widget.
                var providersChanged = !_currentSnapshots.Select(s => s.Provider).SequenceEqual(snapshots.Select(s => s.Provider));
                _currentSnapshots = snapshots;
                _lastRefreshAt = DateTimeOffset.UtcNow;
                RenderSnapshots(animate: providersChanged);
            });
        };

        _aggregator.RefreshStateChanged += isRefreshing =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                RefreshBtn.IsEnabled = !isRefreshing;
                HeaderStatusText.Text = isRefreshing ? "updating…" : string.Empty;
                SetRefreshAnimation(isRefreshing);
            });
        };

        _uiTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _uiTickTimer.Tick += (_, _) =>
        {
            if (_currentSnapshots.Count > 0) RenderSnapshots();
        };
        _uiTickTimer.Start();

        ApplyConfigAppearance();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var cfg = _aggregator.Config;
        if (cfg.WindowLeft.HasValue && cfg.WindowTop.HasValue && IsOnScreen(cfg.WindowLeft.Value, cfg.WindowTop.Value))
        {
            Left = cfg.WindowLeft.Value;
            Top = cfg.WindowTop.Value;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - Width - 18;
            Top = area.Top + 18;
        }

        SyncMenuChecks();
        if (!cfg.WindowVisible)
        {
            Hide();
        }
    }

    public void ApplyConfigAppearance()
    {
        var cfg = _aggregator.Config;
        Topmost = cfg.AlwaysOnTop;
        Opacity = Math.Clamp(cfg.Opacity, 0.55, 1.0);
        PinIcon.Foreground = cfg.AlwaysOnTop
            ? new SolidColorBrush(ColorFromHex("#60A5FA"))
            : new SolidColorBrush(ColorFromHex("#9CA3AF"));
        CompactIcon.Text = cfg.CompactMode ? "\uE70D" : "\uE70E";
        FooterRow.Visibility = cfg.CompactMode ? Visibility.Collapsed : Visibility.Visible;
        SyncMenuChecks();
        if (_currentSnapshots.Count > 0) RenderSnapshots();
    }

    public void PersistPosition()
    {
        var cfg = _aggregator.Config;
        cfg.WindowLeft = Left;
        cfg.WindowTop = Top;
        cfg.WindowVisible = IsVisible;
        _configStore.Save(cfg);
    }

    public void ShowWidget()
    {
        var cfg = _aggregator.Config;
        cfg.WindowVisible = true;
        _configStore.Save(cfg);
        Show();
        Activate();
    }

    public void HideWidget()
    {
        var cfg = _aggregator.Config;
        cfg.WindowVisible = false;
        _configStore.Save(cfg);
        Hide();
    }

    public void ToggleAlwaysOnTop()
    {
        var cfg = _aggregator.Config;
        cfg.AlwaysOnTop = !cfg.AlwaysOnTop;
        _configStore.Save(cfg);
        ApplyConfigAppearance();
    }

    public void ToggleCompactMode()
    {
        var cfg = _aggregator.Config;
        cfg.CompactMode = !cfg.CompactMode;
        _configStore.Save(cfg);
        ApplyConfigAppearance();
    }

    private void SyncMenuChecks()
    {
        PinMenuItem.IsChecked = _aggregator.Config.AlwaysOnTop;
        CompactMenuItem.IsChecked = _aggregator.Config.CompactMode;
        StartupMenuItem.IsChecked = StartupShortcutHelper.IsEnabled();
    }

    private void RenderSnapshots(bool animate = false)
    {
        ProvidersPanel.Children.Clear();
        var compact = _aggregator.Config.CompactMode;

        foreach (var snap in _currentSnapshots)
        {
            ProvidersPanel.Children.Add(BuildProviderCard(snap, compact, animate));
        }

        LastCheckedText.Text = _lastRefreshAt is null
            ? "Checking accounts…"
            : $"Updated {TimeFormatter.FormatAge(_lastRefreshAt)}";
    }

    private UIElement BuildProviderCard(ProviderSnapshot snap, bool compact, bool animate)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(ColorFromHex("#18FFFFFF")),
            BorderBrush = new SolidColorBrush(ColorFromHex("#1FFFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = compact ? new Thickness(10, 7, 10, 7) : new Thickness(10, 8, 10, 9),
            Margin = new Thickness(0, 0, 0, 7)
        };

        if (animate)
        {
            card.Opacity = 0;
            card.RenderTransform = new TranslateTransform(0, 4);
            card.Loaded += (_, _) =>
            {
                var duration = new Duration(TimeSpan.FromMilliseconds(160));
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
                card.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(4, 0, duration));
            };
        }

        var stack = new StackPanel();
        card.Child = stack;

        // Top row: dot + name + plan badge + status/age
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var accent = GetProviderAccent(snap.Provider);
        var dotColor = snap.Status switch
        {
            ProviderStatus.Ok => accent,
            ProviderStatus.Stale => ColorFromHex("#94A3B8"),
            ProviderStatus.Error => ColorFromHex("#F87171"),
            _ => ColorFromHex("#6B7280")
        };

        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = new SolidColorBrush(dotColor),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(dot);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleRow, 1);

        titleRow.Children.Add(new TextBlock
        {
            Text = snap.DisplayName,
            Foreground = new SolidColorBrush(ColorFromHex("#F3F4F6")),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!string.IsNullOrWhiteSpace(snap.PlanLabel))
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(ColorFromHex("#28FFFFFF")),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = snap.PlanLabel,
                    Foreground = new SolidColorBrush(ColorFromHex("#CBD5E1")),
                    FontSize = 9.5,
                    FontWeight = FontWeights.Medium
                }
            };
            titleRow.Children.Add(badge);
        }

        header.Children.Add(titleRow);

        var rightText = snap.Status switch
        {
            ProviderStatus.Loading => "…",
            ProviderStatus.Stale => $"stale · {TimeFormatter.FormatAge(snap.LastUpdated)}",
            ProviderStatus.Ok when snap.Provider == ProviderId.Claude => TimeFormatter.FormatAge(snap.LastUpdated),
            ProviderStatus.Error => "error",
            ProviderStatus.NotConfigured => "setup",
            ProviderStatus.Unavailable => "missing",
            _ => string.Empty
        };

        if (compact && snap.Windows.Count > 0)
        {
            var primary = snap.Windows[0];
            rightText = $"{Math.Round(primary.ClampedRemaining)}% left";
        }

        var statusLabel = new TextBlock
        {
            Text = rightText,
            Foreground = new SolidColorBrush(snap.Status == ProviderStatus.Error
                ? ColorFromHex("#F87171")
                : ColorFromHex("#9CA3AF")),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(statusLabel, 2);
        header.Children.Add(statusLabel);

        stack.Children.Add(header);

        if (compact)
        {
            if (snap.Windows.Count > 0)
            {
                var bar = BuildProgressBar(snap.Windows[0], accent, height: 4);
                bar.Margin = new Thickness(0, 6, 0, 0);
                stack.Children.Add(bar);
            }
            return card;
        }

        if (snap.Windows.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(snap.Message) ? "No limit data yet" : snap.Message,
                Foreground = new SolidColorBrush(ColorFromHex("#9CA3AF")),
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(14, 5, 0, 0)
            });

            var actionBtn = BuildProviderActionButton(snap, accent);
            if (actionBtn is not null)
            {
                stack.Children.Add(actionBtn);
            }
            return card;
        }

        foreach (var w in snap.Windows)
        {
            var winBlock = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };

            var meta = new Grid();
            meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            meta.Children.Add(new TextBlock
            {
                Text = w.Label,
                Foreground = new SolidColorBrush(ColorFromHex("#CBD5E1")),
                FontSize = 10.5
            });

            var pctText = $"{Math.Round(w.ClampedRemaining)}% left";
            var resetText = w.ResetsAt is not null ? $"  ·  {TimeFormatter.FormatCountdown(w.ResetsAt)}" : string.Empty;
            var rightMeta = new TextBlock
            {
                FontSize = 10.5
            };
            rightMeta.Inlines.Add(new System.Windows.Documents.Run(pctText)
            {
                Foreground = new SolidColorBrush(GetBarColor(w, accent)),
                FontWeight = FontWeights.SemiBold
            });
            if (!string.IsNullOrEmpty(resetText))
            {
                rightMeta.Inlines.Add(new System.Windows.Documents.Run(resetText)
                {
                    Foreground = new SolidColorBrush(ColorFromHex("#9CA3AF"))
                });
            }

            Grid.SetColumn(rightMeta, 1);
            meta.Children.Add(rightMeta);
            winBlock.Children.Add(meta);

            var bar = BuildProgressBar(w, accent, height: 6);
            bar.Margin = new Thickness(0, 4, 0, 0);
            winBlock.Children.Add(bar);

            stack.Children.Add(winBlock);
        }

        if (!string.IsNullOrWhiteSpace(snap.Message) && snap.Status != ProviderStatus.Ok)
        {
            stack.Children.Add(new TextBlock
            {
                Text = snap.Message,
                Foreground = new SolidColorBrush(ColorFromHex("#94A3B8")),
                FontSize = 9.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0)
            });
        }

        if (snap.Status is ProviderStatus.Error or ProviderStatus.NotConfigured or ProviderStatus.Unavailable)
        {
            var retryBtn = BuildProviderActionButton(snap, accent);
            if (retryBtn is not null)
            {
                stack.Children.Add(retryBtn);
            }
        }

        return card;
    }

    private UIElement? BuildProviderActionButton(ProviderSnapshot snap, Color accent)
    {
        if (snap.Status == ProviderStatus.Loading || snap.Status == ProviderStatus.Ok || snap.Status == ProviderStatus.Stale)
            return null;

        string label;
        Action onClick;

        if (snap.Provider == ProviderId.Claude)
        {
            if (snap.Status == ProviderStatus.Unavailable)
            {
                label = "Install & Connect Claude";
                onClick = () =>
                {
                    ClaudeHookInstaller.Install();
                    AccountActions.LaunchInstall(ProviderId.Claude, () => _ = _aggregator.RefreshAllAsync());
                };
            }
            else if (!ClaudeHookInstaller.IsInstalled())
            {
                label = "Connect Claude Hook";
                onClick = () =>
                {
                    ClaudeHookInstaller.Install();
                    _ = _aggregator.RefreshClaudeOnlyAsync();
                };
            }
            else
            {
                label = "Sign in / Open Claude";
                onClick = () => AccountActions.LaunchSignIn(ProviderId.Claude, () => _ = _aggregator.RefreshClaudeOnlyAsync());
            }
        }
        else if (snap.Provider == ProviderId.Antigravity)
        {
            if (snap.Status == ProviderStatus.Unavailable)
            {
                label = "Install & Sign in (agy)";
                onClick = () => AccountActions.LaunchInstall(ProviderId.Antigravity, () => _ = _aggregator.RefreshAllAsync());
            }
            else
            {
                label = "Sign in to Antigravity";
                onClick = () => AccountActions.LaunchSignIn(ProviderId.Antigravity, () => _ = _aggregator.RefreshAllAsync());
            }
        }
        else
        {
            if (snap.Status == ProviderStatus.Unavailable)
            {
                label = AccountActions.HasNpm() ? "Install & Sign in (Codex)" : "Setup Node + Codex";
                onClick = () => AccountActions.LaunchInstall(ProviderId.Codex, () => _ = _aggregator.RefreshAllAsync());
            }
            else
            {
                label = "Sign in to ChatGPT";
                onClick = () => AccountActions.LaunchSignIn(ProviderId.Codex, () => _ = _aggregator.RefreshAllAsync());
            }
        }

        var btn = new Button
        {
            Content = label,
            Style = (Style)Application.Current.FindResource("ActionButtonStyle"),
            FontSize = 10.5,
            Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(14, 7, 0, 0),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B))
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Grid BuildProgressBar(QuotaWindow w, Color accent, double height)
    {
        var track = new Grid
        {
            Height = height,
            ClipToBounds = true
        };

        track.Children.Add(new Border
        {
            Background = new SolidColorBrush(ColorFromHex("#24FFFFFF")),
            CornerRadius = new CornerRadius(height / 2)
        });

        var fillGrid = new Grid();
        var pct = Math.Max(0, Math.Min(100, w.ClampedRemaining));
        fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct, GridUnitType.Star) });
        fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - pct, GridUnitType.Star) });

        if (pct > 0)
        {
            var fill = new Border
            {
                Background = new SolidColorBrush(GetBarColor(w, accent)),
                CornerRadius = new CornerRadius(height / 2)
            };
            Grid.SetColumn(fill, 0);
            fillGrid.Children.Add(fill);
        }

        track.Children.Add(fillGrid);
        return track;
    }

    private static Color GetProviderAccent(ProviderId id) => id switch
    {
        ProviderId.Antigravity => ColorFromHex("#60A5FA"),
        ProviderId.Codex => ColorFromHex("#34D399"),
        ProviderId.Claude => ColorFromHex("#F59E0B"),
        _ => ColorFromHex("#9CA3AF")
    };

    private static Color GetBarColor(QuotaWindow w, Color accent)
    {
        if (w.IsStale) return ColorFromHex("#64748B");
        if (w.ClampedRemaining <= 15) return ColorFromHex("#F87171");
        if (w.ClampedRemaining <= 40) return ColorFromHex("#FBBF24");
        return accent;
    }

    private static Color ColorFromHex(string hex)
        => (Color)ColorConverter.ConvertFromString(hex);

    private static bool IsOnScreen(double left, double top)
    {
        var screenLeft = SystemParameters.VirtualScreenLeft;
        var screenTop = SystemParameters.VirtualScreenTop;
        var screenRight = screenLeft + SystemParameters.VirtualScreenWidth;
        var screenBottom = screenTop + SystemParameters.VirtualScreenHeight;
        return left >= screenLeft - 100 && left <= screenRight - 60 &&
               top >= screenTop - 20 && top <= screenBottom - 60;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not Button)
        {
            DragMove();
            PersistPosition();
        }
    }

    private void SetRefreshAnimation(bool isRefreshing)
    {
        if (isRefreshing == _isRefreshAnimating) return;
        _isRefreshAnimating = isRefreshing;

        if (!isRefreshing)
        {
            RefreshRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            RefreshRotation.Angle = 0;
            return;
        }

        RefreshRotation.BeginAnimation(
            RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(700)))
            {
                RepeatBehavior = RepeatBehavior.Forever
            });
    }

    public void ShowAvailableUpdate(UpdateInfo? info)
    {
        _availableUpdate = info;
        if (info is null || string.Equals(_aggregator.Config.SkippedUpdateVersion, info.Version, StringComparison.OrdinalIgnoreCase))
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateBannerTitle.Text = $"Update v{info.Version} available";
        UpdateBannerSub.Visibility = Visibility.Collapsed;
        UpdateNowBtn.Content = "Update";
        UpdateNowBtn.IsEnabled = true;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    public async Task InstallAvailableUpdateAsync(UpdateInfo info)
    {
        if (_isUpdating) return;
        if (!UpdateService.IsRunningPortableExecutable())
        {
            MessageBox.Show(
                this,
                "Running a development build — self-update is disabled so build outputs aren't overwritten.\n\nUse the GitHub Release link to inspect the new version.",
                "AI Usage Widget",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _isUpdating = true;
        UpdateBanner.Visibility = Visibility.Visible;
        UpdateNowBtn.IsEnabled = false;
        UpdateNowBtn.Content = "Downloading…";
        UpdateBannerSub.Visibility = Visibility.Visible;
        UpdateBannerSub.Text = "0%";

        try
        {
            var progress = new Progress<double>(pct =>
            {
                Dispatcher.Invoke(() =>
                {
                    UpdateBannerSub.Text = pct < 100 ? $"{Math.Round(pct)}%" : "Verifying SHA-256…";
                });
            });

            var downloadedPath = await _updateService.DownloadAndVerifyAsync(info, progress);
            UpdateBannerSub.Text = "Restarting…";
            UpdateService.ApplyUpdateAndRestart(downloadedPath);
            _exitApp();
        }
        catch (Exception ex)
        {
            _isUpdating = false;
            UpdateNowBtn.IsEnabled = true;
            UpdateNowBtn.Content = "Retry";
            UpdateBannerSub.Text = "Update failed";
            MessageBox.Show(
                this,
                $"Could not install update v{info.Version}:\n\n{ex.Message}",
                "AI Usage Widget Update",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => _ = _aggregator.RefreshAllAsync();
    private void RefreshMenu_Click(object sender, RoutedEventArgs e) => _ = _aggregator.RefreshAllAsync();
    private void CompactBtn_Click(object sender, RoutedEventArgs e) => ToggleCompactMode();
    private void CompactMenu_Click(object sender, RoutedEventArgs e) => ToggleCompactMode();
    private void PinBtn_Click(object sender, RoutedEventArgs e) => ToggleAlwaysOnTop();
    private void PinMenu_Click(object sender, RoutedEventArgs e) => ToggleAlwaysOnTop();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => _openSettings();
    private void SettingsMenu_Click(object sender, RoutedEventArgs e) => _openSettings();
    private void CheckUpdatesMenu_Click(object sender, RoutedEventArgs e) => _ = _checkUpdatesNow();
    private void UpdateNowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not null) _ = InstallAvailableUpdateAsync(_availableUpdate);
    }
    private void UpdateNotesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(_availableUpdate.ReleasePageUrl) { UseShellExecute = true });
        }
        catch { }
    }
    private void UpdateDismissBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not null)
        {
            var cfg = _aggregator.Config;
            cfg.SkippedUpdateVersion = _availableUpdate.Version;
            _configStore.Save(cfg);
        }
        UpdateBanner.Visibility = Visibility.Collapsed;
    }
    private void HideBtn_Click(object sender, RoutedEventArgs e) => HideWidget();
    private void HideMenu_Click(object sender, RoutedEventArgs e) => HideWidget();
    private void QuitMenu_Click(object sender, RoutedEventArgs e) => _exitApp();

    private void StartupMenu_Click(object sender, RoutedEventArgs e)
    {
        StartupShortcutHelper.SetEnabled(StartupMenuItem.IsChecked);
        SyncMenuChecks();
    }
}
