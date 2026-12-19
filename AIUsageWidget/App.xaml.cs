using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using AIUsageWidget.Services;
using AIUsageWidget.Views;
using Forms = System.Windows.Forms;

namespace AIUsageWidget;

public partial class App : Application
{
    private const string MutexName = "Local\\AIUsageWidget.SingleInstance.v1";

    private Mutex? _singleInstanceMutex;
    private ConfigStore _configStore = null!;
    private UsageAggregator _aggregator = null!;
    private UpdateService _updateService = null!;
    private MainWindow _mainWindow = null!;
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _generatedIcon;
    private SettingsWindow? _settingsWindow;
    private CancellationTokenSource? _updateCts;
    private string? _notifiedUpdateVersion;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            MessageBox.Show(
                $"AI Usage Widget hit an error:\n\n{args.Exception.Message}\n\nDetails saved to %LOCALAPPDATA%\\AIUsageWidget\\crash.log",
                "AI Usage Widget",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash(ex);
        };

        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        _configStore = new ConfigStore();
        _aggregator = new UsageAggregator(_configStore);
        _updateService = new UpdateService();
        _mainWindow = new MainWindow(
            _aggregator,
            _configStore,
            _updateService,
            OpenSettings,
            () => ExitApp(),
            () => CheckForUpdatesAsync(manual: true));

        SetupTrayIcon();

        _aggregator.LowQuotaAlert += (title, body) =>
        {
            Dispatcher.Invoke(() =>
            {
                _trayIcon?.ShowBalloonTip(5000, title, body, Forms.ToolTipIcon.Warning);
            });
        };

        _mainWindow.Show();
        _aggregator.Start();
        StartUpdateLoop();
    }

    private void StartUpdateLoop()
    {
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(8), ct);
                while (!ct.IsCancellationRequested)
                {
                    if (_aggregator.Config.AutoCheckUpdates)
                    {
                        await CheckForUpdatesAsync(manual: false);
                    }
                    await Task.Delay(TimeSpan.FromHours(6), ct);
                }
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        var ct = _updateCts?.Token ?? CancellationToken.None;
        var (update, error) = await _updateService.CheckForUpdateAsync(ct, silentOnFailure: !manual);

        var cfg = _aggregator.Config;
        cfg.LastUpdateCheck = DateTimeOffset.UtcNow;
        _configStore.Save(cfg);

        Dispatcher.Invoke(() =>
        {
            if (update is not null)
            {
                if (manual)
                {
                    cfg.SkippedUpdateVersion = null;
                    _configStore.Save(cfg);
                    _mainWindow.Show();
                }

                _mainWindow.ShowAvailableUpdate(update);
                if (!string.Equals(_notifiedUpdateVersion, update.Version, StringComparison.OrdinalIgnoreCase))
                {
                    _notifiedUpdateVersion = update.Version;
                    _trayIcon?.ShowBalloonTip(
                        6000,
                        $"AI Usage Widget v{update.Version} available",
                        "Click Update on the widget card to install automatically.",
                        Forms.ToolTipIcon.Info);
                }
            }
            else if (manual)
            {
                var msg = !string.IsNullOrWhiteSpace(error)
                    ? error
                    : $"You're up to date (v{UpdateService.CurrentVersion}).";
                MessageBox.Show(msg, "AI Usage Widget — Updates", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        });
    }

    private void SetupTrayIcon()
    {
        _generatedIcon = LoadTrayIcon();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show / Hide Widget", null, (_, _) => ToggleWidgetVisibility());
        menu.Items.Add("Refresh Now", null, (_, _) => _ = _aggregator.RefreshAllAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Always on Top", null, (_, _) => _mainWindow.ToggleAlwaysOnTop());
        menu.Items.Add("Compact Mode", null, (_, _) => _mainWindow.ToggleCompactMode());
        menu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        menu.Items.Add("Check for Updates…", null, (_, _) => _ = CheckForUpdatesAsync(manual: true));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => ExitApp());

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _generatedIcon,
            Text = "AI Usage Widget",
            Visible = true,
            ContextMenuStrip = menu
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleWidgetVisibility();
            }
        };
    }

    private void ToggleWidgetVisibility()
    {
        if (_mainWindow.IsVisible)
        {
            _mainWindow.Hide();
        }
        else
        {
            _mainWindow.Show();
            _mainWindow.Activate();
        }
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null && _settingsWindow.IsVisible)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _aggregator,
            _updateService,
            () => _mainWindow.ApplyConfigAppearance(),
            () => ExitApp(persistPosition: false),
            info => _mainWindow.InstallAvailableUpdateAsync(info))
        {
            Owner = _mainWindow.IsVisible ? _mainWindow : null
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void ExitApp(bool persistPosition = true)
    {
        if (persistPosition)
        {
            _mainWindow.PersistPosition();
        }
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _generatedIcon?.Dispose();
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _aggregator.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown(0);
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/app.ico");
            var streamInfo = GetResourceStream(uri);
            if (streamInfo is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream, new System.Drawing.Size(32, 32));
            }
        }
        catch
        {
            // Fallback to EXE associated icon below.
        }

        if (!string.IsNullOrEmpty(Environment.ProcessPath))
        {
            var exeIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            if (exeIcon is not null) return exeIcon;
        }

        return SystemIcons.Application;
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var logPath = Path.Combine(AppPaths.DataDirectory, "crash.log");
            File.AppendAllText(logPath, $"[{DateTimeOffset.Now:O}]\n{ex}\n\n");
        }
        catch
        {
            // Best effort only.
        }
    }
}
