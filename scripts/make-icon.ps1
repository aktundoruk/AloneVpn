# Draws the program icon and writes it as a Windows .ico with the usual sizes:
#   scripts\make-icon.ps1    -> src\AloneVpn.App\Assets\alonevpn.ico
# The picture: a green rounded square, a white ring (the tunnel) and one white
# dot inside it (the one program that goes through). Kept as a script so the
# icon can be changed without a drawing program. Windows only (System.Drawing).

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root "src\AloneVpn.App\Assets\alonevpn.ico"
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-IconBitmap([int] $size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [double] $size
    $margin = $s * 0.04
    $side = $s - 2 * $margin
    $radius = $side * 0.24

    # rounded square
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [single] (2 * $radius)
    $x = [single] $margin; $y = [single] $margin; $w = [single] $side
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $w - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF $x, $y, $w, $w
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(255, 0x3A, 0xB5, 0x6C)),
        ([System.Drawing.Color]::FromArgb(255, 0x1F, 0x7A, 0x45)), 90.0
    $g.FillPath($fill, $path)

    # ring and dot
    $white = [System.Drawing.Color]::White
    $center = [single] ($s / 2)
    $ringRadius = [single] ($side * 0.29)
    $ringWidth = [single] [Math]::Max(1.6, $side * 0.105)
    $pen = New-Object System.Drawing.Pen $white, $ringWidth
    $g.DrawEllipse($pen, $center - $ringRadius, $center - $ringRadius, 2 * $ringRadius, 2 * $ringRadius)
    $dot = [single] [Math]::Max(1.2, $side * 0.105)
    $brush = New-Object System.Drawing.SolidBrush $white
    $g.FillEllipse($brush, $center - $dot, $center - $dot, 2 * $dot, 2 * $dot)

    $pen.Dispose(); $brush.Dispose(); $fill.Dispose(); $path.Dispose(); $g.Dispose()
    return $bitmap
}

# One image of an .ico: PNG for 256, otherwise a 32-bit bitmap with an empty mask
# (the form every Windows component accepts for the small sizes).
function Get-IconImageBytes([System.Drawing.Bitmap] $bitmap) {
    $size = $bitmap.Width
    $stream = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        return , $stream.ToArray()
    }

    $writer = New-Object System.IO.BinaryWriter $stream
    $maskRow = [int] ([Math]::Ceiling($size / 32.0) * 4)
    $writer.Write([int] 40); $writer.Write([int] $size); $writer.Write([int] ($size * 2))
    $writer.Write([int16] 1); $writer.Write([int16] 32); $writer.Write([int] 0)
    $writer.Write([int] ($size * $size * 4 + $maskRow * $size))
    $writer.Write([int] 0); $writer.Write([int] 0); $writer.Write([int] 0); $writer.Write([int] 0)

    $area = New-Object System.Drawing.Rectangle 0, 0, $size, $size
    $data = $bitmap.LockBits($area, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $row = New-Object byte[] ($size * 4)
    for ($line = $size - 1; $line -ge 0; $line--) {   # bottom row first
        $address = [IntPtr]::Add($data.Scan0, $line * $data.Stride)
        [System.Runtime.InteropServices.Marshal]::Copy($address, $row, 0, $row.Length)
        $writer.Write($row)
    }
    $bitmap.UnlockBits($data)
    $writer.Write((New-Object byte[] ($maskRow * $size)))
    $writer.Flush()
    return , $stream.ToArray()
}

$images = foreach ($size in $sizes) {
    $bitmap = New-IconBitmap $size
    [pscustomobject] @{ Size = $size; Bytes = (Get-IconImageBytes $bitmap) }
    $bitmap.Dispose()
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([int16] 0); $w.Write([int16] 1); $w.Write([int16] $images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $dimension = if ($image.Size -ge 256) { 0 } else { $image.Size }
    $w.Write([byte] $dimension); $w.Write([byte] $dimension); $w.Write([byte] 0); $w.Write([byte] 0)
    $w.Write([int16] 1); $w.Write([int16] 32)
    $w.Write([int] $image.Bytes.Length); $w.Write([int] $offset)
    $offset += $image.Bytes.Length
}
foreach ($image in $images) { $w.Write($image.Bytes) }
$w.Flush()
[System.IO.File]::WriteAllBytes($target, $out.ToArray())

# A large picture beside it, to look at.
$preview = New-IconBitmap 256
$previewPath = Join-Path $root "artifacts\icon-preview.png"
New-Item -ItemType Directory -Force (Split-Path $previewPath) | Out-Null
$preview.Save($previewPath, [System.Drawing.Imaging.ImageFormat]::Png)
$preview.Dispose()

Get-Item $target | Select-Object Name, Length
