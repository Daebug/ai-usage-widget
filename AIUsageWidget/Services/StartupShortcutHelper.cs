using System.Diagnostics;
using System.IO;

namespace AIUsageWidget.Services;

public static class StartupShortcutHelper
{
    public static bool IsEnabled() => File.Exists(AppPaths.StartupShortcutPath);

    public static void SetEnabled(bool enabled)
    {
        var linkPath = AppPaths.StartupShortcutPath;
        if (!enabled)
        {
            if (File.Exists(linkPath)) File.Delete(linkPath);
            return;
        }

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;

        var workDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var escapedLink = linkPath.Replace("'", "''");
        var escapedExe = exePath.Replace("'", "''");
        var escapedDir = workDir.Replace("'", "''");

        var ps = $"$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{escapedLink}');" +
                 $"$s.TargetPath='{escapedExe}';" +
                 $"$s.WorkingDirectory='{escapedDir}';" +
                 $"$s.Description='AI Usage Limits Desktop Widget';" +
                 $"$s.Save()";

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{ps}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        };

        using var p = Process.Start(psi);
        p?.WaitForExit(5000);
    }
}
