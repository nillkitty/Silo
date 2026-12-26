<#
    Make-SiloIcon.ps1 - regenerates every form of the Silo mark (a cube in front of a cylinder) from one definition.

    Writes, next to this script:
      Silo.ico   the app icon (exe, window title bars, taskbar, the Silo root node): white body, black lines,
                 16/20/24/32/40/48/64 as 32-bit DIBs and 256 as PNG
      Silo.svg   the master drawing (stroked, 24x24)
    And prints the two derived forms that live in source, to paste in when the drawing changes:
      - the filled-outline geometry for the "SiloCube" key in Resources/NavIcons.xaml (one colour, no stroke)
      - the SVG for the '#silo' icon in Drawio/Plugin/silo-plugin.js

    Run with Windows PowerShell (needs WPF):  powershell -NoProfile -File Silo\Assets\Make-SiloIcon.ps1
#>
Add-Type -AssemblyName PresentationCore, WindowsBase
$ErrorActionPreference = 'Stop'
$inv = [Globalization.CultureInfo]::InvariantCulture
function N([double]$v) { [Math]::Round($v, 2).ToString('0.##', $inv) }

# ---- the drawing, on a 24x24 grid ----
$stroke = 2.0
$gap    = 1.1          # clear space kept around the cube where it overlaps the cylinder

# cylinder (behind, upper right)
$cx = 16.5; $rx = 5.0; $ry = 2.0; $top = 3.8; $bottom = 15.2
# cube (in front, lower left): an isometric hexagon around (qx, qy) with circumradius a
$qx = 8.6; $qy = 15.4; $a = 6.8
$h  = $a * [Math]::Cos([Math]::PI / 6)

$cube = @{
    T  = "$(N $qx),$(N ($qy - $a))";      B  = "$(N $qx),$(N ($qy + $a))"
    UR = "$(N ($qx + $h)),$(N ($qy - $a/2))"; LR = "$(N ($qx + $h)),$(N ($qy + $a/2))"
    UL = "$(N ($qx - $h)),$(N ($qy - $a/2))"; LL = "$(N ($qx - $h)),$(N ($qy + $a/2))"
    C  = "$(N $qx),$(N $qy)"
}
$L = $cx - $rx; $R = $cx + $rx
$cylSide  = "M$(N $L),$(N $top) V$(N $bottom) A$(N $rx),$(N $ry) 0 0 0 $(N $R),$(N $bottom) V$(N $top)"
$cylTop   = "M$(N $L),$(N $top) A$(N $rx),$(N $ry) 0 1 1 $(N $R),$(N $top) A$(N $rx),$(N $ry) 0 1 1 $(N $L),$(N $top) Z"
$cubeHex  = "M$($cube.T) L$($cube.UR) L$($cube.LR) L$($cube.B) L$($cube.LL) L$($cube.UL) Z"
$cubeEdge = "M$($cube.UL) L$($cube.C) L$($cube.UR) M$($cube.C) L$($cube.B)"
$cylBody  = "M$(N $L),$(N $top) A$(N $rx),$(N $ry) 0 0 1 $(N $R),$(N $top) V$(N $bottom) A$(N $rx),$(N $ry) 0 0 1 $(N $L),$(N $bottom) Z"

function G([string]$d) { [Windows.Media.Geometry]::Parse($d) }
$pen = New-Object Windows.Media.Pen ([Windows.Media.Brushes]::Black), $stroke
$pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'; $pen.LineJoin = 'Round'
$tol = 0.01; $tt = [Windows.Media.ToleranceType]::Absolute
function Widen($g, [double]$w) { $p = $pen.Clone(); $p.Thickness = $w; $g.GetWidenedPathGeometry($p, $tol, $tt) }
function Union($x, $y)    { [Windows.Media.Geometry]::Combine($x, $y, 'Union', $null, $tol, $tt) }
function Minus($x, $y)    { [Windows.Media.Geometry]::Combine($x, $y, 'Exclude', $null, $tol, $tt) }

$hex       = G $cubeHex
$cubeLines = Union (Widen $hex $stroke) (Widen (G $cubeEdge) $stroke)
$cylLines  = Union (Widen (G $cylSide) $stroke) (Widen (G $cylTop) $stroke)
$cubeArea  = Union $hex (Widen $hex ($stroke + 2 * $gap))
$glyph     = Union (Minus $cylLines $cubeArea) $cubeLines                                # the black lines
$body      = Union (Union (G $cylBody) $hex) (Union (Widen (G $cylBody) $stroke) (Widen $hex $stroke))  # the white behind them

function PathData($geometry) {
    $flat = $geometry.GetFlattenedPathGeometry(0.02, $tt)
    $sb = New-Object Text.StringBuilder
    [void]$sb.Append($(if ($flat.FillRule -eq 'Nonzero') { 'F1' } else { 'F0' }))
    foreach ($f in $flat.Figures) {
        $pts = New-Object Collections.ArrayList
        [void]$pts.Add($f.StartPoint)
        foreach ($s in $f.Segments) {
            if ($s -is [Windows.Media.LineSegment]) { [void]$pts.Add($s.Point) }
            elseif ($s -is [Windows.Media.PolyLineSegment]) { foreach ($p in $s.Points) { [void]$pts.Add($p) } }
            else { throw "Unexpected segment $($s.GetType().Name)" }
        }
        $last = $null; $first = $true
        foreach ($p in $pts) {
            $t = "$(N $p.X),$(N $p.Y)"
            if ($t -eq $last) { continue }
            [void]$sb.Append($(if ($first) { " M$t" } else { " L$t" })); $last = $t; $first = $false
        }
        if ($f.IsClosed) { [void]$sb.Append(' Z') }
    }
    $sb.ToString()
}

# ---- Silo.svg (the master) ----
# painted back to front: cylinder (white body, black lines), a white halo that cuts the gap, then the cube
$sw = N $stroke
$svg = "<svg xmlns=`"http://www.w3.org/2000/svg`" viewBox=`"0 0 24 24`" stroke-linecap=`"round`" stroke-linejoin=`"round`">" +
       "<path d=`"$cylBody`" fill=`"#fff`"/>" +
       "<g fill=`"none`" stroke=`"#000`" stroke-width=`"$sw`"><path d=`"$cylSide`"/><path d=`"$cylTop`"/></g>" +
       "<path d=`"$cubeHex`" fill=`"#fff`" stroke=`"#fff`" stroke-width=`"$(N ($stroke + 2 * $gap))`"/>" +
       "<g fill=`"none`" stroke=`"#000`" stroke-width=`"$sw`"><path d=`"$cubeHex`"/><path d=`"$cubeEdge`"/></g></svg>"
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'Silo.svg'), $svg + "`n")

# ---- Silo.ico ----
function Render([int]$size) {
    $dv = New-Object Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $k = $size / 24.0
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform $k, $k))
    $dc.DrawGeometry([Windows.Media.Brushes]::White, $null, $body)
    $dc.DrawGeometry([Windows.Media.Brushes]::Black, $null, $glyph)
    $dc.Pop(); $dc.Close()
    $rtb = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($dv)
    New-Object Windows.Media.Imaging.FormatConvertedBitmap $rtb, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
}
function Dib([int]$size) {
    $bmp = Render $size
    $stride = $size * 4
    $px = New-Object byte[] ($stride * $size)
    $bmp.CopyPixels($px, $stride, 0)
    $ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $size - 1; $y -ge 0; $y--) { $w.Write($px, $y * $stride, $stride) }       # bottom-up colour
    $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskStride * $size)))                                   # AND mask: alpha decides
    $w.Flush(); $ms.ToArray()
}
function Png([int]$size) {
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create((Render $size)))
    $ms = New-Object IO.MemoryStream; $enc.Save($ms); $ms.ToArray()
}
$sizes  = 16, 20, 24, 32, 40, 48, 64, 256
$images = New-Object Collections.ArrayList
foreach ($s in $sizes) { [void]$images.Add([byte[]]$(if ($s -ge 256) { Png $s } else { Dib $s })) }
$ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = [byte]$(if ($s -ge 256) { 0 } else { $s })
    $w.Write($dim); $w.Write($dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$images[$i].Length); $w.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'Silo.ico'), $ms.ToArray())

"SiloCube (NavIcons.xaml):"
PathData $glyph
""
"#silo (silo-plugin.js):"
$svg
