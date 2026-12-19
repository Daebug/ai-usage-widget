using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIUsageWidget.Services;

public sealed record UpdateInfo(
    string Version,
    string TagName,
    string DownloadUrl,
    string? Sha256Url,
    string ReleasePageUrl,
    string? ReleaseNotes,
    long? AssetSizeBytes);

public sealed class UpdateService
{
    public const string DefaultRepo = "Daebug/ai-usage-widget";
    private const string ExeAssetName = "AIUsageWidget.exe";
    private const string ShaAssetName = "AIUsageWidget.exe.sha256";

    private static readonly HttpClient Http = CreateHttpClient();

    public static string GitHubRepo { get; } = ResolveGitHubRepo();
    public static string CurrentVersion { get; } = ResolveCurrentVersion();

    public static string UpdatesDirectory => Path.Combine(AppPaths.DataDirectory, "updates");

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"AIUsageWidget/{ResolveCurrentVersion()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string ResolveGitHubRepo()
    {
        var attrs = typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        var meta = attrs.FirstOrDefault(a => string.Equals(a.Key, "GitHubRepo", StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(meta?.Value) ? DefaultRepo : meta.Value.Trim();
    }

    private static string ResolveCurrentVersion()
    {
        var infoVer = typeof(UpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            return NormalizeVersionString(infoVer);
        }

        var asmVer = typeof(UpdateService).Assembly.GetName().Version;
        return asmVer is not null ? $"{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}" : "1.0.0";
    }

    public static string NormalizeVersionString(string raw)
    {
        var v = raw.Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            v = v[1..];
        }

        var plusIdx = v.IndexOf('+');
        if (plusIdx >= 0) v = v[..plusIdx];

        var dashIdx = v.IndexOf('-');
        if (dashIdx >= 0) v = v[..dashIdx];

        return v.Trim();
    }

    public static bool TryParseVersion(string raw, out Version version)
    {
        var normalized = NormalizeVersionString(raw);
        if (Version.TryParse(normalized, out var parsed) && parsed is not null)
        {
            version = new Version(
                Math.Max(0, parsed.Major),
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build));
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    public static bool IsNewerVersion(string candidateRaw, string currentRaw)
    {
        if (!TryParseVersion(candidateRaw, out var candidate)) return false;
        if (!TryParseVersion(currentRaw, out var current)) return false;
        return candidate > current;
    }

    public static bool IsRunningPortableExecutable()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        if (!string.Equals(Path.GetFileName(path), ExeAssetName, StringComparison.OrdinalIgnoreCase)) return false;

        var normalized = path.Replace('/', '\\');
        if (normalized.Contains("\\bin\\Debug\\", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("\\bin\\Release\\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public async Task<(UpdateInfo? Update, string? Error)> CheckForUpdateAsync(
        CancellationToken ct,
        bool silentOnFailure = true)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            var url = $"https://api.github.com/repos/{GitHubRepo}/releases/latest";
            using var resp = await Http.GetAsync(url, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                var err = resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "No published release found yet."
                    : $"GitHub returned {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                return (null, silentOnFailure ? null : err);
            }

            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            var info = ParseReleaseJson(json, CurrentVersion);
            return (info, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, silentOnFailure ? null : "Update check timed out.");
        }
        catch (Exception ex)
        {
            return (null, silentOnFailure ? null : ex.Message);
        }
    }

    public static UpdateInfo? ParseReleaseJson(string json, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                return null;

            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tagName)) return null;
            if (!IsNewerVersion(tagName, currentVersion)) return null;

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            string? exeUrl = null;
            string? shaUrl = null;
            long? exeSize = null;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;

                if (string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = dl;
                    if (asset.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var sz)) exeSize = sz;
                }
                else if (string.Equals(name, ShaAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = dl;
                }
            }

            if (string.IsNullOrWhiteSpace(exeUrl)) return null;

            var htmlUrl = root.TryGetProperty("html_url", out var hEl) ? hEl.GetString() : null;
            var body = root.TryGetProperty("body", out var bEl) ? bEl.GetString() : null;

            return new UpdateInfo(
                NormalizeVersionString(tagName),
                tagName,
                exeUrl,
                shaUrl,
                htmlUrl ?? $"https://github.com/{GitHubRepo}/releases/latest",
                body,
                exeSize);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<string> DownloadAndVerifyAsync(
        UpdateInfo info,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(UpdatesDirectory);
        var partPath = Path.Combine(UpdatesDirectory, $"AIUsageWidget-{info.Version}.exe.part");
        var finalPath = Path.Combine(UpdatesDirectory, $"AIUsageWidget-{info.Version}.exe");

        try
        {
            using (var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? info.AssetSizeBytes;

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (total is > 0)
                    {
                        progress?.Report(Math.Clamp(readTotal * 100.0 / total.Value, 0, 100));
                    }
                }
            }

            var fileInfo = new FileInfo(partPath);
            if (fileInfo.Length < 1024 * 1024)
            {
                throw new InvalidDataException("Downloaded update file is unexpectedly small.");
            }

            if (!string.IsNullOrWhiteSpace(info.Sha256Url))
            {
                var expectedText = await Http.GetStringAsync(info.Sha256Url, ct);
                var actualHash = ComputeFileSha256Hex(partPath);
                if (!VerifySha256Text(expectedText, actualHash))
                {
                    throw new InvalidDataException("Update checksum verification failed (SHA-256 mismatch).");
                }
            }

            File.Move(partPath, finalPath, overwrite: true);
            progress?.Report(100);
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            throw;
        }
    }

    public static string ComputeFileSha256Hex(string path)
    {
        using var fs = File.OpenRead(path);
        var hash = SHA256.HashData(fs);
        return Convert.ToHexStringLower(hash);
    }

    public static bool VerifySha256Text(string expectedFileContents, string actualHexLower)
    {
        if (string.IsNullOrWhiteSpace(expectedFileContents) || string.IsNullOrWhiteSpace(actualHexLower))
            return false;

        // Accept either raw "<hex>" or standard "<hex>  AIUsageWidget.exe" format.
        var token = expectedFileContents.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(token)) return false;

        return string.Equals(token.Trim(), actualHexLower.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static void ApplyUpdateAndRestart(string downloadedExePath)
    {
        var currentExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot determine current executable path.");

        var pid = Environment.ProcessId;
        var backupExe = currentExe + ".old";

        var script =
            $"$pidToWait = {pid}; " +
            $"for ($i = 0; $i -lt 30; $i++) {{ if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}; Start-Sleep -Milliseconds 500 }}; " +
            $"$src = '{EscapeSingle(downloadedExePath)}'; " +
            $"$dst = '{EscapeSingle(currentExe)}'; " +
            $"$bak = '{EscapeSingle(backupExe)}'; " +
            $"try {{ " +
            $"  if (Test-Path $bak) {{ Remove-Item $bak -Force -ErrorAction SilentlyContinue }}; " +
            $"  Move-Item -Path $dst -Destination $bak -Force; " +
            $"  Copy-Item -Path $src -Destination $dst -Force; " +
            $"  Remove-Item $bak -Force -ErrorAction SilentlyContinue; " +
            $"  Remove-Item $src -Force -ErrorAction SilentlyContinue; " +
            $"}} catch {{ " +
            $"  if ((Test-Path $bak) -and -not (Test-Path $dst)) {{ Move-Item -Path $bak -Destination $dst -Force -ErrorAction SilentlyContinue }}; " +
            $"}}; " +
            $"Start-Process -FilePath $dst";

        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}",
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        Process.Start(psi);
    }

    private static string EscapeSingle(string s) => s.Replace("'", "''");
}
