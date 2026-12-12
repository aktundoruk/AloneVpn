# Draws the program icon and writes it as a Windows .ico with the usual sizes:
#   scripts\make-icon.ps1    -> src\AloneVpn.App\Assets\alonevpn.ico
# The picture, in the manner of a transit map: two lines start side by side;
# the grey one (the ordinary connection) runs straight on and fades, the green
# one (the tunnel) turns off to a station of its own. Small sizes are drawn
# with heavier lines and without the details there is no room for.
# Kept as a script so the icon can be changed without a drawing program.
# Windows only (System.Drawing).

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root "src\AloneVpn.App\Assets\alonevpn.ico"
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

$TunnelColor = 0x34D399; $TunnelLight = 0x6EE7B7; $TunnelDeep = 0x10B981
$Ground = 0x0B1120; $GroundLight = 0x243049; $Ordinary = 0xE2E8F0

function Shade([int] $alpha, [int] $rgb) {
    [System.Drawing.Color]::FromArgb($alpha, ($rgb -shr 16) -band 255, ($rgb -shr 8) -band 255, $rgb -band 255)
}
function At([double] $x, [double] $y, [int] $s) {
    New-Object System.Drawing.PointF ([single] ($x * $s)), ([single] ($y * $s))
}
function LineWidth([double] $w, [int] $s) {
    $scale = if ($s -le 24) { 1.45 } elseif ($s -le 40) { 1.2 } else { 1.0 }
    [single] [Math]::Max(1.5, $w * $s * $scale)
}
function RoundPen($brush, [single] $width) {
    $pen = New-Object System.Drawing.Pen $brush, $width
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    return $pen
}
function Disc($g, $color, [double] $x, [double] $y, [double] $r, [int] $s) {
    $brush = New-Object System.Drawing.SolidBrush $color
    $radius = [single] [Math]::Max(0.9, $r * $s)
    $g.FillEllipse($brush, [single] ($x * $s) - $radius, [single] ($y * $s) - $radius, 2 * $radius, 2 * $radius)
    $brush.Dispose()
}

function New-IconBitmap([int] $s) {
    $bitmap = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # the tile
    $m = [single] ($s * 0.04); $w = [single] ($s - 2 * $m); $d = [single] ($w * 0.46)
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($m, $m, $d, $d, 180, 90); $tile.AddArc($m + $w - $d, $m, $d, $d, 270, 90)
    $tile.AddArc($m + $w - $d, $m + $w - $d, $d, $d, 0, 90); $tile.AddArc($m, $m + $w - $d, $d, $d, 90, 90)
    $tile.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF $m, $m, $w, $w
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (Shade 255 $GroundLight), (Shade 255 $Ground), 65.0
    $g.FillPath($fill, $tile); $fill.Dispose()
    if ($s -ge 48) {
        # a faint edge of light along the top
        $edge = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (Shade 70 0xFFFFFF), (Shade 0 0xFFFFFF), 90.0
        $pen = New-Object System.Drawing.Pen $edge, ([single] [Math]::Max(1.0, $s * 0.008))
        $g.DrawPath($pen, $tile); $pen.Dispose(); $edge.Dispose()
    }
    $g.SetClip($tile); $tile.Dispose()

    $width = 0.072
    $stationX = 0.79; $stationY = 0.35; $stationR = 0.082

    # the ordinary line: straight on, fading out. The brush reaches past both
    # ends of the line, or its colours would start over inside the round caps.
    $line = New-Object System.Drawing.Drawing2D.GraphicsPath
    $line.AddLine((At 0.19 0.665 $s), (At 0.83 0.665 $s))
    $fade = New-Object System.Drawing.Drawing2D.LinearGradientBrush (At 0.04 0 $s), (At 0.98 0 $s), (Shade 190 $Ordinary), (Shade 0 $Ordinary)
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
    $blend.Colors = @((Shade 190 $Ordinary), (Shade 190 $Ordinary), (Shade 11 $Ordinary))
    $blend.Positions = @([single] 0, [single] 0.45, [single] 1)
    $fade.InterpolationColors = $blend
    $pen = RoundPen $fade (LineWidth $width $s); $g.DrawPath($pen, $line)
    $pen.Dispose(); $fade.Dispose(); $line.Dispose()

    # a glow around the station, where there is room for one
    if ($s -ge 48) {
        $r = $stationR * 3.4
        $halo = New-Object System.Drawing.Drawing2D.GraphicsPath
        $halo.AddEllipse([single] (($stationX - $r) * $s), [single] (($stationY - $r) * $s), [single] (2 * $r * $s), [single] (2 * $r * $s))
        $glow = New-Object System.Drawing.Drawing2D.PathGradientBrush $halo
        $glow.CenterColor = Shade 85 $TunnelColor; $glow.SurroundColors = @((Shade 0 $TunnelColor))
        $g.FillPath($glow, $halo); $glow.Dispose(); $halo.Dispose()
    }

    # the tunnel: beside the ordinary line at first, then up and away
    $line = New-Object System.Drawing.Drawing2D.GraphicsPath
    $line.AddLine((At 0.19 0.565 $s), (At 0.37 0.565 $s))
    $line.AddBezier((At 0.37 0.565 $s), (At 0.43 0.565 $s), (At 0.45 0.545 $s), (At 0.49 0.505 $s))
    $line.AddLine((At 0.49 0.505 $s), (At 0.585 0.41 $s))
    $line.AddBezier((At 0.585 0.41 $s), (At 0.625 0.37 $s), (At 0.645 0.35 $s), (At 0.705 0.35 $s))
    $line.AddLine((At 0.705 0.35 $s), (At 0.77 0.35 $s))
    $colour = New-Object System.Drawing.Drawing2D.LinearGradientBrush (At 0.04 0 $s), (At 0.95 0 $s), (Shade 255 $TunnelDeep), (Shade 255 $TunnelLight)
    $pen = RoundPen $colour (LineWidth $width $s); $g.DrawPath($pen, $line)
    $pen.Dispose(); $colour.Dispose(); $line.Dispose()

    # its station: a ring, or a plain dot when a hole would not survive
    if ($s -le 24) {
        Disc $g (Shade 255 $TunnelLight) $stationX $stationY ($stationR * 1.25) $s
    }
    else {
        Disc $g (Shade 255 $TunnelLight) $stationX $stationY $stationR $s
        Disc $g (Shade 255 $Ground) $stationX $stationY ($stationR * 0.5) $s
    }

    $g.Dispose()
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
    for ($y = $size - 1; $y -ge 0; $y--) {   # bottom row first
        $address = [IntPtr]::Add($data.Scan0, $y * $data.Stride)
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

Get-Item $target | Select-Object Name, Length
