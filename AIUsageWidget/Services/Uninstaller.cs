using System.Diagnostics;
using System.IO;

namespace AIUsageWidget.Services;

public static class Uninstaller
{
    public static (bool Ok, string? Warning) PerformUninstall(bool deleteExecutable)
    {
        var warnings = new List<string>();

        // 1. Safely remove Claude statusLine hook (backs up ~/.claude/settings.json first).
        try
        {
            var (ok, msg) = ClaudeHookInstaller.Remove();
            if (!ok) warnings.Add($"Claude hook: {msg}");
        }
        catch (Exception ex)
        {
            warnings.Add($"Claude hook: {ex.Message}");
        }

        // 2. Remove Startup shortcut if enabled.
        try
        {
            StartupShortcutHelper.SetEnabled(false);
        }
        catch (Exception ex)
        {
            warnings.Add($"Startup shortcut: {ex.Message}");
        }

        // 3. Remove Start Menu shortcut and Settings > Apps entry.
        try
        {
            AppInstaller.RemoveRegistration();
        }
        catch (Exception ex)
        {
            warnings.Add($"App registration: {ex.Message}");
        }

        // 4. Delete %LOCALAPPDATA%\AIUsageWidget data folder.
        try
        {
            if (Directory.Exists(AppPaths.DataDirectory))
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"App data folder: {ex.Message}");
        }

        // 5. Schedule self-delete of AIUsageWidget.exe after process exits.
        if (deleteExecutable)
        {
            try
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath) &&
                    File.Exists(exePath) &&
                    string.Equals(Path.GetFileName(exePath), "AIUsageWidget.exe", StringComparison.OrdinalIgnoreCase))
                {
                    // Only the dedicated install folder is removed, never a portable copy's folder.
                    var removeDir = AppInstaller.IsInstalledPath(exePath)
                        ? $" & rmdir /s /q \"{AppInstaller.InstallDirectory}\""
                        : string.Empty;
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c ping -n 3 127.0.0.1 >nul & del /f /q \"{exePath}\"{removeDir}",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Executable cleanup: {ex.Message}");
            }
        }

        return (warnings.Count == 0, warnings.Count > 0 ? string.Join("\n", warnings) : null);
    }
}
