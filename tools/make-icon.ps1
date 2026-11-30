#requires -Version 5.1
<#
    Generates src/TwitchStreamRecorder.App/Assets/app.ico (16-256 px, PNG-compressed) and app.png
    without external tools. Run: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
#>
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$outDir = Join-Path $root "src\TwitchStreamRecorder.App\Assets"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # rounded purple background
    $rect = New-Object System.Drawing.RectangleF((8 * $s), (8 * $s), (240 * $s), (240 * $s))
    $d = 112 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect,
        [System.Drawing.Color]::FromArgb(255, 164, 104, 255),
        [System.Drawing.Color]::FromArgb(255, 100, 40, 210), 90.0)
    $g.FillPath($bg, $path)

    # white ring
    $ringPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, (22 * $s))
    $g.DrawEllipse($ringPen, (58 * $s), (58 * $s), (140 * $s), (140 * $s))

    # red "recording" dot
    $dot = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 64, 82))
    $g.FillEllipse($dot, (93 * $s), (93 * $s), (70 * $s), (70 * $s))

    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = @()
foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $images += , @($size, $ms.ToArray())
    if ($size -eq 256) { $bmp.Save((Join-Path $outDir "app.png"), [System.Drawing.Imaging.ImageFormat]::Png) }
    $ms.Dispose(); $bmp.Dispose()
}

$fs = [System.IO.File]::Create((Join-Path $outDir "app.ico"))
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $dim = if ($img[0] -ge 256) { 0 } else { $img[0] }
    $bw.Write([Byte]$dim); $bw.Write([Byte]$dim); $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$img[1].Length); $bw.Write([UInt32]$offset)
    $offset += $img[1].Length
}
foreach ($img in $images) { $bw.Write($img[1]) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

Write-Host "Icon written to $outDir"
