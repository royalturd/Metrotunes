<#
.SYNOPSIS
  Builds MetroTunes' logos from your own copy of the MixRadio XAP.

.DESCRIPTION
  The MixRadio artwork belongs to its owners and is not part of this repository
  (Assets\*.png and Assets\mr\ are gitignored). This script reads the XAP you
  already have and writes, for your personal build only:
    Assets\Square44x44Logo.png, Square71x71Logo.png, Square150x150Logo.png,
    Square310x310Logo.png, Wide310x150Logo.png, StoreLogo.png, SplashScreen.png
  from the XAP's AppTileSmall/Medium/Large.png, and copies the section icons
  (Theme\Resources\Icons\*TileIcon.png, DefaultArtwork*/DefaultArtist*.png)
  to Assets\mr\.
  Without the XAP, run with -Placeholder to restore the neutral placeholders.

.EXAMPLE
  .\tools\import-mixradio-assets.ps1 -Xap "..\mixradio-ytm\MixRadio Bridge (original).xap"
#>
param(
    [string]$Xap,
    [switch]$Placeholder
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'Assets'
$mr = Join-Path $assets 'mr'

if ($Placeholder) {
    Copy-Item (Join-Path $assets 'placeholder\*.png') $assets -Force
    if (Test-Path $mr) { Remove-Item $mr -Recurse -Force }
    Write-Host 'Placeholders restored.'
    return
}
if (-not $Xap) { throw 'Pass -Xap <path to the MixRadio .xap> or -Placeholder.' }
$Xap = (Resolve-Path $Xap).Path

Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

function Read-Image($zip, [string]$name) {
    $e = $zip.Entries | Where-Object { $_.FullName -eq $name } | Select-Object -First 1
    if (-not $e) { throw "$name not found in the XAP." }
    $ms = New-Object IO.MemoryStream
    $s = $e.Open(); $s.CopyTo($ms); $s.Close()
    $ms.Position = 0
    return [Drawing.Image]::FromStream($ms)
}

# Draws $img scaled to fit inside a $w x $h transparent canvas, centred, using
# $fill (0..1) of the canvas so the logo keeps the tile's padding.
function Save-Fit($img, [int]$w, [int]$h, [string]$path, [double]$fill = 1.0) {
    $bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([Drawing.Color]::Transparent)
    $scale = [Math]::Min($w * $fill / $img.Width, $h * $fill / $img.Height)
    $dw = [int]($img.Width * $scale); $dh = [int]($img.Height * $scale)
    $g.DrawImage($img, [int](($w - $dw) / 2), [int](($h - $dh) / 2), $dw, $dh)
    $g.Dispose()
    $bmp.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$zip = [IO.Compression.ZipFile]::OpenRead($Xap)
try {
    $small = Read-Image $zip 'AppTileSmall.png'
    $medium = Read-Image $zip 'AppTileMedium.png'
    $large = Read-Image $zip 'AppTileLarge.png'

    Save-Fit $small 44 44 (Join-Path $assets 'Square44x44Logo.png')
    Save-Fit $small 71 71 (Join-Path $assets 'Square71x71Logo.png')
    Save-Fit $small 50 50 (Join-Path $assets 'StoreLogo.png')
    Save-Fit $medium 150 150 (Join-Path $assets 'Square150x150Logo.png')
    Save-Fit $medium 310 310 (Join-Path $assets 'Square310x310Logo.png')
    Save-Fit $large 310 150 (Join-Path $assets 'Wide310x150Logo.png')
    Save-Fit $medium 620 300 (Join-Path $assets 'SplashScreen.png')
    $small.Dispose(); $medium.Dispose(); $large.Dispose()

    New-Item -ItemType Directory -Force $mr | Out-Null
    $icons = $zip.Entries | Where-Object {
        $_.FullName -match '^Theme\\Resources\\Icons\\(\w+TileIcon|DefaultArtwork\d+|DefaultArtist\d+)\.png$' -or
        $_.FullName -match '^Theme/Resources/Icons/(\w+TileIcon|DefaultArtwork\d+|DefaultArtist\d+)\.png$'
    }
    foreach ($e in $icons) {
        $out = Join-Path $mr ([IO.Path]::GetFileName($e.FullName.Replace('\', '/')))
        $s = $e.Open(); $f = [IO.File]::Create($out); $s.CopyTo($f); $f.Close(); $s.Close()
    }
    Write-Host "Logos written to $assets; $($icons.Count) icons to $mr."
}
finally { $zip.Dispose() }
