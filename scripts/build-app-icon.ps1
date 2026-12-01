<#
.SYNOPSIS
    Generates the IrisAura Island app icon (src/IrisAura.Island/Assets/IrisAura.ico) from assets/brand/irisaura-logo.png
    without ImageMagick (owner report 2026-12-01: no icon on the desktop; KI-004, KI-073).

.DESCRIPTION
    Reads the original logo (never changes it) and writes a multi-size .ico with PNG frames:
      16, 20, 24, 32, 40  - a tight square crop around the iris and face mark, so it stays readable when small;
      48, 64, 128, 256    - a wider square crop that keeps the Aura ribbons.
    Both crops sit on the logo's own black background (dark-background-only rule, BLUEPRINT section 0.3).
    The full pipeline with the simplified mark (scripts/build-brand-assets.ps1, ImageMagick) replaces this icon
    when that tool is available and the owner approves the simplified mark (KI-003).

.EXAMPLE
    ./scripts/build-app-icon.ps1
#>
[CmdletBinding()]
param(
    [string] $Out = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\IrisAura.Island\Assets\IrisAura.ico'),
    [string] $PreviewDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName System.Drawing

$logo = [Drawing.Image]::FromFile((Join-Path $root 'assets\brand\irisaura-logo.png'))
try {
    # Iris centre of the 1536 x 1024 logo, measured on the original.
    $cx = [int]($logo.Width * 0.5); $cy = [int]($logo.Height * 0.46)
    $tight = [int]($logo.Height * 0.56)
    $wide = $logo.Height
    function Crop([int] $side) {
        $x = [Math]::Max(0, [Math]::Min($logo.Width - $side, $cx - [int]($side / 2)))
        $y = [Math]::Max(0, [Math]::Min($logo.Height - $side, $cy - [int]($side / 2)))
        New-Object Drawing.Rectangle $x, $y, $side, $side
    }

    $frames = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
        $source = if ($size -le 40) { Crop $tight } else { Crop $wide }
        $bitmap = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [Drawing.Graphics]::FromImage($bitmap)
        $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        # Rounded-square tile on the logo's black, so the icon has a clean edge on light and dark desktops.
        $radius = [Math]::Max(2, [int]($size * 0.22))
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $d = $radius * 2
        $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($size - $d - 1, 0, $d, $d, 270, 90)
        $path.AddArc($size - $d - 1, $size - $d - 1, $d, $d, 0, 90); $path.AddArc(0, $size - $d - 1, $d, $d, 90, 90)
        $path.CloseFigure()
        $g.SetClip($path)
        $g.Clear([Drawing.Color]::Black)
        $g.DrawImage($logo, (New-Object Drawing.Rectangle 0, 0, $size, $size), $source, [Drawing.GraphicsUnit]::Pixel)
        $g.Dispose(); $path.Dispose()
        $ms = New-Object IO.MemoryStream
        $bitmap.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        if ($PreviewDir) {
            New-Item -ItemType Directory -Force -Path $PreviewDir | Out-Null
            $bitmap.Save((Join-Path $PreviewDir "icon-$size.png"), [Drawing.Imaging.ImageFormat]::Png)
        }
        $bitmap.Dispose()
        [pscustomobject]@{ Size = $size; Bytes = $ms.ToArray() }
    }
}
finally {
    $logo.Dispose()
}

# ICO container: ICONDIR + ICONDIRENTRY per frame + PNG data (Windows Vista+ reads PNG frames).
New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$stream = [IO.File]::Create($Out)
$w = New-Object IO.BinaryWriter $stream
try {
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
    $offset = 6 + (16 * $frames.Count)
    foreach ($f in $frames) {
        $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$f.Bytes.Length); $w.Write([uint32]$offset)
        $offset += $f.Bytes.Length
    }
    foreach ($f in $frames) { $w.Write($f.Bytes) }
}
finally {
    $w.Dispose()
}
Write-Host "App icon: $Out ($($frames.Count) sizes)"
