# Draws the MetroTunes headphones logo into Assets\*.png (tiles, store logo, splash screen).
# Run from the repo root: powershell -File tools\draw-logo.ps1
Add-Type -AssemblyName System.Drawing

$pink = [Drawing.Color]::FromArgb(255, 255, 46, 128)
$tilePink = [Drawing.Color]::FromArgb(221, 255, 46, 128)   # Start tiles: slightly see-through
$white = [Drawing.Brushes]::White

# The glyph, in a 100 x 100 box: a headband arc with two ear cups, two eyes and a smile.
function Draw-Glyph([Drawing.Graphics]$g, [float]$x, [float]$y, [float]$size) {
    $k = $size / 100
    function P([float]$px, [float]$py) { New-Object Drawing.PointF ($x + $px * $k), ($y + $py * $k) }

    $band = New-Object Drawing.Pen ([Drawing.Color]::White), (7 * $k)
    $band.StartCap = 'Round'; $band.EndCap = 'Round'; $band.LineJoin = 'Round'
    $arc = New-Object Drawing.Drawing2D.GraphicsPath
    $arc.AddBezier((P 16 56), (P 16 29.33), (P 27.33 16), (P 50 16))
    $arc.AddBezier((P 50 16), (P 72.67 16), (P 84 29.33), (P 84 56))
    $g.DrawPath($band, $arc)

    foreach ($cx in 10, 74) {
        $r = 6 * $k
        $cup = New-Object Drawing.Drawing2D.GraphicsPath
        $rx = $x + $cx * $k; $ry = $y + 52 * $k; $w = 16 * $k; $h = 26 * $k
        $cup.AddArc($rx, $ry, 2 * $r, 2 * $r, 180, 90)
        $cup.AddArc($rx + $w - 2 * $r, $ry, 2 * $r, 2 * $r, 270, 90)
        $cup.AddArc($rx + $w - 2 * $r, $ry + $h - 2 * $r, 2 * $r, 2 * $r, 0, 90)
        $cup.AddArc($rx, $ry + $h - 2 * $r, 2 * $r, 2 * $r, 90, 90)
        $cup.CloseFigure()
        $g.FillPath($white, $cup)
    }

    foreach ($ex in 40, 60) {
        $g.FillEllipse($white, $x + ($ex - 5) * $k, $y + 43 * $k, 10 * $k, 10 * $k)
    }

    $mouthPen = New-Object Drawing.Pen ([Drawing.Color]::White), (6 * $k)
    $mouthPen.StartCap = 'Round'; $mouthPen.EndCap = 'Round'
    $g.DrawBezier($mouthPen, (P 38 64), (P 46 70.67), (P 54 70.67), (P 62 64))
}

function New-Logo([string]$path, [int]$w, [int]$h, [scriptblock]$background, [float]$glyphBase) {
    $bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)
    & $background $g
    $size = [float]($glyphBase * 0.62)
    Draw-Glyph $g (($w - $size) / 2) (($h - $size) / 2) $size
    $g.Dispose()
    $bmp.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$assets = Join-Path (Split-Path $PSScriptRoot -Parent) 'Assets'
$fill = { param($g) $g.Clear($tilePink) }
foreach ($s in @(@('Square44x44Logo', 44), @('Square71x71Logo', 71), @('Square150x150Logo', 150),
                 @('Square310x310Logo', 310), @('StoreLogo', 50))) {
    New-Logo (Join-Path $assets "$($s[0]).png") $s[1] $s[1] $fill $s[1]
}
New-Logo (Join-Path $assets 'Wide310x150Logo.png') 310 150 { param($g) $g.Clear($pink) } 150
New-Logo (Join-Path $assets 'SplashScreen.png') 620 300 {
    param($g) $g.FillRectangle((New-Object Drawing.SolidBrush $pink), 160, 0, 300, 300)
} 300
"logos drawn in $assets"
