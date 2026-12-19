# AI Usage Widget (Windows)

A **100% free, local-first** `.NET 10 WPF` floating desktop widget and system tray app showing your remaining usage limits and reset countdowns for:

- **Antigravity** (`agy usage --json`)
- **ChatGPT / Codex** (`codex app-server` JSON-RPC `account/rateLimits/read`, with `~/.codex/sessions/*.jsonl` fallback)
- **Claude** (Claude Code `statusLine` JSON hook writing snapshots to `%LOCALAPPDATA%\AIUsageWidget\claude_snapshot.json`)

No paid API keys, no external servers, no telemetry, and no reading of raw credentials or cookies.

## Features

- Draggable dark translucent floating desktop card (position persists across restarts)
- System tray icon with left-click show/hide and quick right-click menu
- Compact mode, Always-on-Top toggle, opacity slider, and optional Start with Windows shortcut
- Low-quota balloon notifications (configurable threshold)
- Immediate live updates for Claude via `FileSystemWatcher` when Claude Code responds
- Built-in Settings button to install or remove the Claude `statusLine` hook (always backs up `~/.claude/settings.json` first)

## Install

1. Download `AIUsageWidget.exe` from the [latest release](https://github.com/Daebug/ai-usage-widget/releases/latest).
2. Run it and click **Yes** when asked to install. It copies itself to `%LOCALAPPDATA%\Programs\AIUsageWidget`, adds a Start Menu shortcut and appears in **Settings > Apps**. No admin rights are needed. Click **No** to keep running it as a portable EXE instead.
3. To uninstall, use **Settings > Apps > AI Usage Widget > Uninstall**, or **Settings → Uninstall** on the widget.

## Auto-Updates (GitHub Releases)

The widget automatically checks [`Daebug/ai-usage-widget`](https://github.com/Daebug/ai-usage-widget/releases) on startup and every 6 hours when online. When a new version is published, an **Update** banner appears on the card (plus a tray notification). Clicking **Update** downloads the new EXE, verifies its SHA-256 checksum, swaps binaries safely, and relaunches.

To publish a new release:

```powershell
git add .
git commit -m "Describe your change"
git tag v1.0.1
git push origin main --tags
```

GitHub Actions (`.github/workflows/release.yml`) automatically runs tests, builds the single-file `win-x64` EXE, computes `AIUsageWidget.exe.sha256`, and publishes the release.

## Build & Run

```powershell
dotnet build AIUsageWidget.slnx
dotnet test AIUsageWidget.slnx
dotnet run --project AIUsageWidget\AIUsageWidget.csproj
```

To build a standalone **framework-dependent** build in `publish\`:

```powershell
dotnet publish AIUsageWidget\AIUsageWidget.csproj -c Release -o publish
```

To build a **single-file portable EXE** for any other Windows x64 PC (no .NET runtime or extra files needed):

```powershell
dotnet publish AIUsageWidget\AIUsageWidget.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist\win-x64
```

Copy `dist\win-x64\AIUsageWidget.exe` to the other Windows PC and run it; it offers to install itself on first launch. The Claude hook script is embedded inside the EXE, so clicking **Settings → Install Hook** works with zero extra files.

> **Other PC prerequisites:** For each provider's live limits to appear, that PC needs the corresponding CLI installed and signed in (`agy`, `codex`, and/or `claude`). If Windows SmartScreen warns on an unsigned EXE copied between PCs, click **More info → Run anyway** (or right-click → **Properties → Unblock**).
>
> **OS support:** This WPF build runs on **Windows 10/11**. Let me know if you need a cross-platform version (e.g., Tauri v2) for macOS or Linux.

## Notes

- **Claude idle updates:** Anthropic doesn't expose a documented public endpoint for consumer Pro/Max quotas. The `statusLine` hook receives real `rate_limits.five_hour` and `rate_limits.seven_day` values after each Claude Code turn with zero extra network calls. When idle, the card shows when it was last updated.
- **Data stored locally:** `%LOCALAPPDATA%\AIUsageWidget\config.json` and `claude_snapshot.json`.
