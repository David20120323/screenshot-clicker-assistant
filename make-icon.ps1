Add-Type -AssemblyName System.Drawing

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$assets = Join-Path $root 'Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function Add-RoundedRect([System.Drawing.Drawing2D.GraphicsPath]$path, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r)
{
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
}

function SolidBrush([int]$r, [int]$g, [int]$b, [int]$a = 255)
{
    New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb($a, $r, $g, $b))
}

function Draw-Icon([int]$iconSize)
{
    $bmp = New-Object System.Drawing.Bitmap($iconSize, $iconSize)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    $size = [float]$iconSize
    $margin = [float][Math]::Round($size * 0.055, 2)
    $bgSide = $size - 2 * $margin
    $bgRect = [System.Drawing.RectangleF]::new($margin, $margin, $bgSide, $bgSide)
    $bgPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-RoundedRect $bgPath $bgRect.X $bgRect.Y $bgRect.Width $bgRect.Height ($size * 0.23)

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $bgRect,
        [System.Drawing.Color]::FromArgb(28, 92, 230),
        [System.Drawing.Color]::FromArgb(14, 165, 233),
        45)
    $g.FillPath($bgBrush, $bgPath)

    # Screenshot card
    $cardX = $size * 0.23
    $cardY = $size * 0.27
    $cardW = $size * 0.54
    $cardH = $size * 0.48
    $cardPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-RoundedRect $cardPath $cardX $cardY $cardW $cardH ($size * 0.055)
    $white = [System.Drawing.Brushes]::White
    $g.FillPath($white, $cardPath)

    # Title bar
    $barH = $cardH * 0.16
    $barRect = New-Object System.Drawing.RectangleF($cardX, $cardY, $cardW, $barH)
    $g.FillRectangle((SolidBrush 226 232 240), $barRect)
    $dotR = [Math]::Max(1.0, $size * 0.018)
    for ($i = 0; $i -lt 3; $i++)
    {
        $dx = $cardX + $cardW * 0.12 + $i * $size * 0.045
        $dy = $cardY + $barH / 2
        $g.FillEllipse((SolidBrush 148 163 184), $dx - $dotR, $dy - $dotR, $dotR * 2, $dotR * 2)
    }

    # Inner dark screen
    $screenX = $cardX + $cardW * 0.10
    $screenY = $cardY + $cardH * 0.27
    $screenW = $cardW * 0.80
    $screenH = $cardH * 0.55
    $screenRect = New-Object System.Drawing.RectangleF($screenX, $screenY, $screenW, $screenH)
    $g.FillRectangle((SolidBrush 15 23 42), $screenRect)

    # Crosshair
    $cx = $size * 0.5
    $cy = $size * 0.51
    $linePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 99, 70), [Math]::Max(1.0, $size * 0.025))
    $half = $screenW * 0.34
    $g.DrawLine($linePen, $cx - $half, $cy, $cx + $half, $cy)
    $g.DrawLine($linePen, $cx, $cy - $half, $cx, $cy + $half)

    $ringR = $size * 0.105
    $ringPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 235, 230), [Math]::Max(1.2, $size * 0.022))
    $g.DrawEllipse($ringPen, $cx - $ringR, $cy - $ringR, $ringR * 2, $ringR * 2)
    $g.FillEllipse((SolidBrush 255 99 70), $cx - $size * 0.025, $cy - $size * 0.025, $size * 0.05, $size * 0.05)

    # Corner selection handles
    $handleR = [Math]::Max(1.2, $size * 0.028)
    $handleBrush = SolidBrush 14 165 233
    $rightX = $cardX + $cardW
    $bottomY = $cardY + $cardH
    $corners = @(
        @($cardX, $cardY),
        @($rightX, $cardY),
        @($cardX, $bottomY),
        @($rightX, $bottomY)
    )
    foreach ($c in $corners)
    {
        $g.FillEllipse($handleBrush, $c[0] - $handleR, $c[1] - $handleR, $handleR * 2, $handleR * 2)
    }

    $g.Dispose()
    return $bmp
}

# Preview PNG
$preview = Draw-Icon 256
$preview.Save((Join-Path $assets 'icon-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$preview.Dispose()

# Build ICO with PNG-encoded sizes
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngStreams = @()
$imageData = @()

foreach ($s in $sizes)
{
    $bmp = Draw-Icon $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $pngStreams += ,$ms
    $imageData += ,$ms.ToArray()
}

$icoPath = Join-Path $assets 'app.ico'
$fs = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)

$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$sizes.Count)

$headerSize = 6
$entrySize = 16
$offset = $headerSize + $entrySize * $sizes.Count

for ($i = 0; $i -lt $sizes.Count; $i++)
{
    $s = $sizes[$i]
    $data = $imageData[$i]
    $w = if ($s -ge 256) { 0 } else { $s }
    $h = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$w)
    $bw.Write([Byte]$h)
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}

foreach ($data in $imageData)
{
    $bw.Write($data)
}

$bw.Dispose()
$fs.Dispose()
foreach ($ms in $pngStreams) { $ms.Dispose() }

Write-Output "Created: $icoPath"
