param()

$ErrorActionPreference = 'SilentlyContinue'

$raw = [Console]::In.ReadToEnd()
if ([string]::IsNullOrWhiteSpace($raw)) {
    exit 0
}

try {
    $data = $raw | ConvertFrom-Json
} catch {
    exit 0
}

$dataDir = Join-Path $env:LOCALAPPDATA 'AIUsageWidget'
if (-not (Test-Path $dataDir)) {
    New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
}

$fiveHour = $null
$sevenDay = $null
if ($null -ne $data.rate_limits) {
    $fiveHour = $data.rate_limits.five_hour
    $sevenDay = $data.rate_limits.seven_day
}

$snapshot = [ordered]@{
    updated_at = (Get-Date).ToUniversalTime().ToString('o')
    five_hour  = if ($null -ne $fiveHour) {
        [ordered]@{
            used_percentage = $fiveHour.used_percentage
            resets_at       = $fiveHour.resets_at
        }
    } else { $null }
    seven_day  = if ($null -ne $sevenDay) {
        [ordered]@{
            used_percentage = $sevenDay.used_percentage
            resets_at       = $sevenDay.resets_at
        }
    } else { $null }
    model      = if ($null -ne $data.model -and $null -ne $data.model.display_name) {
        $data.model.display_name
    } else { $null }
}

$target = Join-Path $dataDir 'claude_snapshot.json'
$tmp = "$target.tmp"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($tmp, ($snapshot | ConvertTo-Json -Depth 5), $utf8NoBom)
Move-Item -Path $tmp -Destination $target -Force

$parts = @()
if ($null -ne $fiveHour -and $null -ne $fiveHour.used_percentage) {
    $left5 = [Math]::Max(0, [Math]::Round(100 - [double]$fiveHour.used_percentage))
    $parts += "5h: $left5% left"
}
if ($null -ne $sevenDay -and $null -ne $sevenDay.used_percentage) {
    $left7 = [Math]::Max(0, [Math]::Round(100 - [double]$sevenDay.used_percentage))
    $parts += "7d: $left7% left"
}
if ($null -ne $data.model -and -not [string]::IsNullOrWhiteSpace($data.model.display_name)) {
    $parts = @($data.model.display_name) + $parts
}

if ($parts.Count -gt 0) {
    Write-Output ($parts -join ' | ')
}
