using System.Diagnostics;
using System.IO;
using AIUsageWidget.Models;

namespace AIUsageWidget.Services;

public static class AccountActions
{
    public static string? FindClaudeExecutable()
    {
        var found = CliLocator.FindExecutable("claude.exe", "claude.cmd");
        if (found is not null) return found;

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "claude", "claude.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static string? FindAgyExecutable()
    {
        var found = CliLocator.FindExecutable("agy.exe");
        if (found is not null) return found;

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "agy", "bin", "agy.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    public static string? FindCodexExecutable()
    {
        var found = CliLocator.FindExecutable("codex.exe", "codex.cmd");
        if (found is not null) return found;

        var npmDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        foreach (var name in new[] { "codex.exe", "codex.cmd" })
        {
            var candidate = Path.Combine(npmDir, name);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    public static bool HasNpm() => CliLocator.FindExecutable("npm.cmd", "npm.exe") is not null;

    public static bool HasWinget() => CliLocator.FindExecutable("winget.exe") is not null;

    public static void LaunchInstall(ProviderId provider, Action? onClosed = null)
    {
        var script = provider switch
        {
            ProviderId.Antigravity =>
                "Write-Host '=== Installing Antigravity CLI (agy) ===' -ForegroundColor Cyan; " +
                "irm https://antigravity.google/cli/install.ps1 | iex; " +
                "Write-Host ''; Write-Host 'Starting agy so you can sign in with Google...' -ForegroundColor Green; " +
                "$agy = Join-Path $env:LOCALAPPDATA 'agy\\bin\\agy.exe'; " +
                "if (Test-Path $agy) { & $agy } elseif (Get-Command agy -ErrorAction SilentlyContinue) { agy } " +
                "else { Write-Host 'Restart your terminal and run: agy' -ForegroundColor Yellow }",

            ProviderId.Codex => BuildCodexInstallScript(),

            ProviderId.Claude =>
                "Write-Host '=== Installing Claude Code CLI ===' -ForegroundColor Cyan; " +
                "irm https://claude.ai/install.ps1 | iex; " +
                "Write-Host ''; Write-Host 'Starting Claude Code so you can sign in and send 1 message...' -ForegroundColor Green; " +
                "$cl = Join-Path $env:USERPROFILE '.local\\bin\\claude.exe'; " +
                "if (Test-Path $cl) { & $cl } elseif (Get-Command claude -ErrorAction SilentlyContinue) { claude } " +
                "else { Write-Host 'Restart your terminal and run: claude' -ForegroundColor Yellow }",

            _ => string.Empty
        };

        if (string.IsNullOrEmpty(script)) return;
        LaunchTerminalScript(script, onClosed);
    }

    public static void LaunchSignIn(ProviderId provider, Action? onClosed = null)
    {
        string script;
        switch (provider)
        {
            case ProviderId.Antigravity:
                var agy = FindAgyExecutable() ?? "agy";
                script =
                    "Write-Host '=== Sign in to Antigravity ===' -ForegroundColor Cyan; " +
                    "Write-Host 'Complete the browser sign-in prompt, then exit (Ctrl+D twice) or close this window.' -ForegroundColor Gray; " +
                    $"& '{EscapeSingle(agy)}'";
                break;

            case ProviderId.Codex:
                var codex = FindCodexExecutable() ?? "codex";
                script =
                    "Write-Host '=== Sign in to ChatGPT / Codex ===' -ForegroundColor Cyan; " +
                    "Write-Host 'Choose Sign in with ChatGPT in your browser, then close this window.' -ForegroundColor Gray; " +
                    $"& '{EscapeSingle(codex)}' login; " +
                    "if ($LASTEXITCODE -ne 0) { Write-Host 'Trying interactive login...' -ForegroundColor Yellow; & '" + EscapeSingle(codex) + "' }";
                break;

            case ProviderId.Claude:
                var claude = FindClaudeExecutable() ?? "claude";
                script =
                    "Write-Host '=== Sign in to Claude Code ===' -ForegroundColor Cyan; " +
                    "Write-Host 'Sign in and send one quick message (e.g. \"hi\") so the widget updates automatically.' -ForegroundColor Gray; " +
                    $"& '{EscapeSingle(claude)}'";
                break;

            default:
                return;
        }

        LaunchTerminalScript(script, onClosed);
    }

    private static string BuildCodexInstallScript()
    {
        if (HasNpm())
        {
            return
                "Write-Host '=== Installing OpenAI Codex CLI ===' -ForegroundColor Cyan; " +
                "npm install -g @openai/codex; " +
                "Write-Host ''; Write-Host 'Starting Codex sign-in...' -ForegroundColor Green; " +
                "codex login";
        }

        if (HasWinget())
        {
            return
                "Write-Host '=== Installing Node.js LTS (needed for Codex CLI) ===' -ForegroundColor Cyan; " +
                "winget install OpenJS.NodeJS.LTS --accept-source-agreements --accept-package-agreements; " +
                "$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User'); " +
                "Write-Host ''; Write-Host '=== Installing OpenAI Codex CLI ===' -ForegroundColor Cyan; " +
                "npm install -g @openai/codex; " +
                "Write-Host ''; Write-Host 'Starting Codex sign-in...' -ForegroundColor Green; " +
                "codex login";
        }

        return
            "Write-Host 'Node.js / npm is required to install OpenAI Codex CLI.' -ForegroundColor Yellow; " +
            "Write-Host '1. Download Node.js LTS from https://nodejs.org' -ForegroundColor White; " +
            "Write-Host '2. Then run: npm install -g @openai/codex' -ForegroundColor White; " +
            "Write-Host '3. Then run: codex login' -ForegroundColor White; " +
            "Start-Process 'https://nodejs.org'";
    }

    private static void LaunchTerminalScript(string script, Action? onClosed)
    {
        try
        {
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -NoExit -EncodedCommand {encoded}",
                UseShellExecute = true
            };

            var process = Process.Start(psi);
            if (process is not null && onClosed is not null)
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) =>
                {
                    process.Dispose();
                    onClosed();
                };
            }
        }
        catch
        {
            // Ignore terminal launch failure.
        }
    }

    private static string EscapeSingle(string s) => s.Replace("'", "''");
}
