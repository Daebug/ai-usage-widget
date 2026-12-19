using System.IO;
using Microsoft.Win32;

namespace AIUsageWidget.Services;

public static class AppInstaller
{
    public const string UninstallArg = "--uninstall";
    private const string DisplayName = "AI Usage Widget";
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AIUsageWidget";

    public static string InstallDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "AIUsageWidget");

    public static string InstalledExePath => Path.Combine(InstallDirectory, "AIUsageWidget.exe");

    public static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        DisplayName + ".lnk");

    // Single-file publishes report an empty Assembly.Location; dev/framework-dependent builds need their DLLs and cannot be copied as one EXE.
#pragma warning disable IL3000
    public static bool IsSingleFileBuild => string.IsNullOrEmpty(typeof(AppInstaller).Assembly.Location);
#pragma warning restore IL3000

    public static bool IsRunningInstalled => IsInstalledPath(Environment.ProcessPath);

    public static bool IsInstalledPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(path), Path.GetFullPath(InstalledExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void Install()
    {
        var source = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot determine current executable path.");

        Directory.CreateDirectory(InstallDirectory);
        File.Copy(source, InstalledExePath, overwrite: true);

        StartupShortcutHelper.CreateShortcut(StartMenuShortcutPath, InstalledExePath, DisplayName);
        if (StartupShortcutHelper.IsEnabled())
        {
            StartupShortcutHelper.CreateShortcut(AppPaths.StartupShortcutPath, InstalledExePath, "AI Usage Limits Desktop Widget");
        }

        Register();
    }

    public static void Register()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        key.SetValue("DisplayName", DisplayName);
        key.SetValue("DisplayVersion", UpdateService.CurrentVersion);
        key.SetValue("Publisher", "Daebug");
        key.SetValue("DisplayIcon", InstalledExePath);
        key.SetValue("InstallLocation", InstallDirectory);
        key.SetValue("UninstallString", $"\"{InstalledExePath}\" {UninstallArg}");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

        if (!File.Exists(StartMenuShortcutPath))
        {
            StartupShortcutHelper.CreateShortcut(StartMenuShortcutPath, InstalledExePath, DisplayName);
        }
    }

    public static void RemoveRegistration()
    {
        if (File.Exists(StartMenuShortcutPath)) File.Delete(StartMenuShortcutPath);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false);
    }
}
