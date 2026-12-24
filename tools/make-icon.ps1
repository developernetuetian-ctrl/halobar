# Regenerates halobar.ico (multi-size PNG-in-ICO). Run: pwsh tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$outFile = Join-Path $PSScriptRoot "..\halobar.ico"

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return $p
}

function Render([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([System.Drawing.Color]::Transparent)

    # Squircle background with rich slate-teal to deep-indigo gradient
    $m = $s * 0.04
    $w = $s - 2 * $m
    $tile = New-RoundedPath $m $m $w $w ($s * 0.24)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(0, 0)), ([System.Drawing.PointF]::new($s, $s)), ([System.Drawing.Color]::FromArgb(255, 16, 32, 62)), ([System.Drawing.Color]::FromArgb(255, 9, 12, 26))
    $g.FillPath($bg, $tile)

    # Subtle ambient top-left glow
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse([float](-$s * 0.15), [float](-$s * 0.15), [float]($s * 0.9), [float]($s * 0.9))
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush $glowPath
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(75, 56, 189, 248)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 56, 189, 248))
    $g.SetClip($tile); $g.FillPath($pgb, $glowPath); $g.ResetClip()

    # Crisp glass inner rim
    $rimPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(55, 255, 255, 255)), ([Math]::Max(1.0, $s * 0.02))
    $g.DrawPath($rimPen, $tile)

    # Glowing cyan-to-violet halo ring
    $d = $s * 0.44; $cx = $s / 2; $cy = $s * 0.41
    $ringRect = New-Object System.Drawing.RectangleF ($cx - $d / 2), ($cy - $d / 2), $d, $d
    $haloGlow = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 56, 189, 248)), ($s * 0.14)
    $g.DrawEllipse($haloGlow, $ringRect)
    $ringBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $ringRect, ([System.Drawing.Color]::FromArgb(255, 56, 225, 255)), ([System.Drawing.Color]::FromArgb(255, 168, 85, 247)), 45
    $pen = New-Object System.Drawing.Pen $ringBrush, ($s * 0.085)
    $g.DrawEllipse($pen, $ringRect)

    # Luminous core
    $dot = $s * 0.12
    $g.FillEllipse([System.Drawing.Brushes]::White, ($cx - $dot / 2), ($cy - $dot / 2), $dot, $dot)

    # Floating glass dock pill at bottom with 3 app indicator dots
    $bw = $s * 0.62; $bh = $s * 0.14; $bx = ($s - $bw) / 2; $by = $s * 0.74
    $bar = New-RoundedPath $bx $by $bw $bh ($bh / 2)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(215, 235, 245, 255))), $bar)

    $ds = $s * 0.055
    $dy = $by + ($bh - $ds) / 2
    $c1 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 14, 165, 233))
    $c2 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 99, 102, 241))
    $c3 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 168, 85, 247))
    $g.FillEllipse($c1, [float]($cx - $ds * 2.2), [float]$dy, [float]$ds, [float]$ds)
    $g.FillEllipse($c2, [float]($cx - $ds * 0.5), [float]$dy, [float]$ds, [float]$ds)
    $g.FillEllipse($c3, [float]($cx + $ds * 1.2), [float]$dy, [float]$ds, [float]$ds)

    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = Render $s; $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , $ms.ToArray()
}

$fs = [System.IO.File]::Create($outFile); $w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close(); $fs.Close()
"wrote $outFile"
