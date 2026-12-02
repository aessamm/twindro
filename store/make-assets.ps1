#requires -Version 7.0
<#
.SYNOPSIS
    Generates the Microsoft Store / MSIX visual assets from design\icons\a-1024.png into src\Assets\Store.
.DESCRIPTION
    The source icon is a 1024x1024 RGBA PNG with a transparent background (soft drop shadow, no plate).
    It is cropped to its visible bounds, then centred on a transparent canvas per asset with a per-asset fill ratio.
    Scales 100/125/150/200/400 are written for each logo, plus targetsize and altform-unplated variants for Square44x44Logo.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$Root = Split-Path -Parent $PSScriptRoot
$Src  = Join-Path $Root 'design\icons\a-1024.png'
$Out  = Join-Path $Root 'src\Assets\Store'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
Get-ChildItem -LiteralPath $Out -Filter '*.png' | Remove-Item -Force

$img = [System.Drawing.Bitmap]::FromFile($Src)
try {
    # Bounding box of clearly visible pixels (alpha > 24), ignoring the faint shadow tail.
    $minX = $img.Width; $minY = $img.Height; $maxX = 0; $maxY = 0
    for ($y = 0; $y -lt $img.Height; $y++) {
        for ($x = 0; $x -lt $img.Width; $x++) {
            if ($img.GetPixel($x, $y).A -gt 24) {
                if ($x -lt $minX) { $minX = $x }; if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }; if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    $crop = [System.Drawing.Rectangle]::new($minX, $minY, $maxX - $minX + 1, $maxY - $minY + 1)
    Write-Host "Source $($img.Width)x$($img.Height), visible bounds $($crop.Width)x$($crop.Height) at ($minX,$minY)"

    # Draw the cropped icon, scaled to fit within (fill * min(W,H)) square-ish box, centred on a transparent WxH canvas.
    function Save-Asset([string]$Name, [int]$W, [int]$H, [double]$Fill) {
        $bmp = [System.Drawing.Bitmap]::new($W, $H, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.Clear([System.Drawing.Color]::Transparent)
            $g.InterpolationMode  = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.SmoothingMode      = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.PixelOffsetMode    = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
            $box   = [Math]::Min($W, $H) * $Fill
            $scale = $box / [Math]::Max($crop.Width, $crop.Height)
            $dw = $crop.Width * $scale; $dh = $crop.Height * $scale
            $dest = [System.Drawing.RectangleF]::new(($W - $dw) / 2, ($H - $dh) / 2, $dw, $dh)
            $g.DrawImage($img, $dest, [System.Drawing.RectangleF]::new($crop.X, $crop.Y, $crop.Width, $crop.Height), [System.Drawing.GraphicsUnit]::Pixel)
        } finally { $g.Dispose() }
        $bmp.Save((Join-Path $Out "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }

    $scales = @{ 100 = 1.0; 125 = 1.25; 150 = 1.5; 200 = 2.0; 400 = 4.0 }

    # name, base width, base height, fill ratio of the shorter side
    $logos = @(
        @{ N = 'Square44x44Logo';   W = 44;  H = 44;  F = 0.92 },
        @{ N = 'Square150x150Logo'; W = 150; H = 150; F = 0.72 },
        @{ N = 'Wide310x150Logo';   W = 310; H = 150; F = 0.78 },
        @{ N = 'StoreLogo';         W = 50;  H = 50;  F = 0.92 },
        @{ N = 'SplashScreen';      W = 620; H = 300; F = 0.50 }
    )
    foreach ($l in $logos) {
        foreach ($k in $scales.Keys) {
            Save-Asset "$($l.N).scale-$k" ([int][Math]::Round($l.W * $scales[$k])) ([int][Math]::Round($l.H * $scales[$k])) $l.F
        }
    }

    # Taskbar / Start list / title-bar sizes; the unplated variants have no tile plate behind them.
    foreach ($t in 16, 24, 32, 48, 256) {
        Save-Asset "Square44x44Logo.targetsize-$t" $t $t 0.96
        Save-Asset "Square44x44Logo.targetsize-${t}_altform-unplated" $t $t 0.96
        Save-Asset "Square44x44Logo.targetsize-${t}_altform-lightunplated" $t $t 0.96
    }
}
finally { $img.Dispose() }

Write-Host "Wrote $((Get-ChildItem -LiteralPath $Out -Filter '*.png').Count) assets to $Out"
