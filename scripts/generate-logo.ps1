param(
    [string]$OutDir = 'C:\Users\Daebug\Desktop\projects\ai-usage-widget\AIUsageWidget\Assets'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    if ($d -le 0) {
        $path.AddRectangle([System.Drawing.RectangleF]::new($x, $y, $w, $h))
        return $path
    }
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-LogoBitmap([int]$size, [bool]$isTiny) {
    # Render at 2x or 4x for silky anti-aliasing
    $scale = if ($size -le 64) { 4 } else { 2 }
    $s = $size * $scale

    $hi = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($hi)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $u = $s / 512.0
    $pad = if ($isTiny) { 12.0 * $u } else { 24.0 * $u }
    $box = $s - ($pad * 2)
    $radius = $box * 0.24

    # Squircle body gradient
    $bgPath = New-RoundedRectPath $pad $pad $box $box $radius
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new($pad, $pad),
        [System.Drawing.PointF]::new($pad + $box * 0.85, $pad + $box),
        [System.Drawing.Color]::FromArgb(255, 36, 42, 58),
        [System.Drawing.Color]::FromArgb(255, 13, 15, 22))
    $cb = New-Object System.Drawing.Drawing2D.ColorBlend
    $cb.Colors = @(
        [System.Drawing.Color]::FromArgb(255, 38, 44, 62),
        [System.Drawing.Color]::FromArgb(255, 21, 24, 34),
        [System.Drawing.Color]::FromArgb(255, 12, 14, 20)
    )
    $cb.Positions = @(0.0, 0.55, 1.0)
    $bgBrush.InterpolationColors = $cb
    $g.FillPath($bgBrush, $bgPath)

    # Subtle ambient top-left glow inside squircle
    $g.SetClip($bgPath)
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse(-90 * $u, -110 * $u, 520 * $u, 440 * $u)
    $glowBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(30, 96, 165, 250)
    $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 21, 24, 34))
    $g.FillPath($glowBrush, $glowPath)

    # Subtle inner luminous glass rim (clipped inside squircle for crisp edge)
    $rimWidth = [Math]::Max(1.0 * $scale, 5.0 * $u)
    $rimPath = New-RoundedRectPath ($pad + $rimWidth/2) ($pad + $rimWidth/2) ($box - $rimWidth) ($box - $rimWidth) ($radius - $rimWidth/2)
    $rimBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new(0, $pad),
        [System.Drawing.PointF]::new(0, $pad + $box),
        [System.Drawing.Color]::FromArgb(72, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(18, 255, 255, 255))
    $rimPen = New-Object System.Drawing.Pen($rimBrush, $rimWidth)
    $g.DrawPath($rimPen, $rimPath)
    $g.ResetClip()

    # Three usage-meter bars
    $barX = if ($isTiny) { 82.0 * $u } else { 96.0 * $u }
    $trackW = if ($isTiny) { 348.0 * $u } else { 320.0 * $u }
    $barH = if ($isTiny) { 68.0 * $u } else { 58.0 * $u }
    $gap = if ($isTiny) { 32.0 * $u } else { 31.0 * $u }
    $totalH = ($barH * 3) + ($gap * 2)
    $startY = ($s - $totalH) / 2.0

    $bars = @(
        @{ Ratio = 0.73; C1 = [System.Drawing.Color]::FromArgb(255, 59, 130, 246); C2 = [System.Drawing.Color]::FromArgb(255, 125, 211, 252); Glow = [System.Drawing.Color]::FromArgb(40, 96, 165, 250) },
        @{ Ratio = 0.91; C1 = [System.Drawing.Color]::FromArgb(255, 5, 150, 105);  C2 = [System.Drawing.Color]::FromArgb(255, 110, 231, 183); Glow = [System.Drawing.Color]::FromArgb(40, 52, 211, 153) },
        @{ Ratio = 0.52; C1 = [System.Drawing.Color]::FromArgb(255, 217, 119, 6); C2 = [System.Drawing.Color]::FromArgb(255, 252, 211, 77);  Glow = [System.Drawing.Color]::FromArgb(40, 245, 158, 11) }
    )

    for ($i = 0; $i -lt 3; $i++) {
        $b = $bars[$i]
        $y = $startY + $i * ($barH + $gap)
        $r = $barH / 2.0

        # Track
        $trackPath = New-RoundedRectPath $barX $y $trackW $barH $r
        $trackBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(230, 9, 11, 18))
        $g.FillPath($trackBrush, $trackPath)
        $trackBrush.Dispose()

        # Soft outer glow under bar fill (skip for tiny icons for maximum crispness)
        $fillW = $trackW * $b.Ratio
        if (-not $isTiny) {
            $gPad = 6.0 * $u
            $gp = New-RoundedRectPath ($barX - $gPad/2) ($y - $gPad/2) ($fillW + $gPad) ($barH + $gPad) (($barH + $gPad)/2)
            $gb = New-Object System.Drawing.SolidBrush($b.Glow)
            $g.FillPath($gb, $gp)
            $gb.Dispose()
            $gp.Dispose()
        }

        # Gradient fill bar
        $fillPath = New-RoundedRectPath $barX $y $fillW $barH $r
        $fillBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new($barX, $y),
            [System.Drawing.PointF]::new($barX + $fillW, $y),
            $b.C1, $b.C2)
        $g.FillPath($fillBrush, $fillPath)
        $fillBrush.Dispose()

        # Leading subtle highlight dot
        if (-not $isTiny) {
            $dotR = 9.0 * $u
            $dotX = $barX + $fillW - ($barH / 2.0) - $dotR
            $dotY = $y + ($barH / 2.0) - $dotR
            $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(140, 255, 255, 255))
            $g.FillEllipse($dotBrush, $dotX, $dotY, $dotR * 2, $dotR * 2)
            $dotBrush.Dispose()
        }

        $fillPath.Dispose()
        $trackPath.Dispose()
    }

    $rimPen.Dispose()
    $rimBrush.Dispose()
    $rimPath.Dispose()
    $glowBrush.Dispose()
    $glowPath.Dispose()
    $bgBrush.Dispose()
    $bgPath.Dispose()
    $g.Dispose()

    # Downsample to exact target size
    $out = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $og = [System.Drawing.Graphics]::FromImage($out)
    $og.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $og.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $og.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $og.DrawImage($hi, 0, 0, $size, $size)
    $og.Dispose()
    $hi.Dispose()
    return $out
}

function Write-PngIco([string]$icoPath, [int[]]$sizes) {
    $frames = @()
    foreach ($sz in $sizes) {
        $bmp = Render-LogoBitmap -size $sz -isTiny ($sz -le 32)
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames += [PSCustomObject]@{ Size = $sz; Bytes = $ms.ToArray() }
        $ms.Dispose()
        $bmp.Dispose()
    }

    $fs = [System.IO.File]::Create($icoPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    # ICONDIR header
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$frames.Count)

    $offset = 6 + (16 * $frames.Count)
    foreach ($f in $frames) {
        $dim = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
        $bw.Write($dim)
        $bw.Write($dim)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$f.Bytes.Length)
        $bw.Write([uint32]$offset)
        $offset += $f.Bytes.Length
    }

    foreach ($f in $frames) {
        $bw.Write($f.Bytes)
    }

    $bw.Flush()
    $bw.Dispose()
    $fs.Dispose()
}

# Save 512x512 logo.png
$logo512 = Render-LogoBitmap -size 512 -isTiny $false
$logoPath = Join-Path $OutDir 'logo.png'
$logo512.Save($logoPath, [System.Drawing.Imaging.ImageFormat]::Png)
$logo512.Dispose()

# Save multi-res app.ico (16..256)
$icoPath = Join-Path $OutDir 'app.ico'
Write-PngIco -icoPath $icoPath -sizes @(16, 24, 32, 48, 64, 128, 256)

Write-Host "LOGO: $logoPath ($((Get-Item $logoPath).Length) bytes)"
Write-Host "ICO:  $icoPath ($((Get-Item $icoPath).Length) bytes)"
