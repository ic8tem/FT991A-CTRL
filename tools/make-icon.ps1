# Genera src/FT991A.Ctrl/app.ico (16, 24, 32, 48, 64, 128, 256 px) con i colori del tema.
# Fondo scuro arrotondato, bordo verde, scritta «991» e un'onda verde; a 16/24 px solo l'onda.
# Uso:  powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'src\FT991A.Ctrl\app.ico'
$bg = [System.Drawing.ColorTranslator]::FromHtml('#151B22')
$accent = [System.Drawing.ColorTranslator]::FromHtml('#55C7A5')
$text = [System.Drawing.ColorTranslator]::FromHtml('#E8EEF2')

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function New-Png([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)

    $border = [Math]::Max(1, $s / 32)
    $rect = New-RoundRect ($border / 2) ($border / 2) ($s - $border) ($s - $border) ($s * 0.18)
    $g.FillPath((New-Object System.Drawing.SolidBrush $bg), $rect)
    $g.DrawPath((New-Object System.Drawing.Pen $accent, $border), $rect)

    $small = $s -lt 32
    # Onda: un periodo e mezzo di sinusoide.
    $waveY = if ($small) { $s * 0.5 } else { $s * 0.72 }
    $amp = if ($small) { $s * 0.22 } else { $s * 0.11 }
    $x0 = $s * 0.16; $x1 = $s * 0.84
    $pts = for ($i = 0; $i -le 60; $i++) {
        $t = $i / 60
        New-Object System.Drawing.PointF ([float]($x0 + ($x1 - $x0) * $t)), ([float]($waveY - $amp * [Math]::Sin($t * 3 * [Math]::PI)))
    }
    $pen = New-Object System.Drawing.Pen $accent, ([Math]::Max(1.6, $s / 14))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLines($pen, [System.Drawing.PointF[]]$pts)

    if (-not $small) {
        $font = New-Object System.Drawing.Font 'Segoe UI', ([float]($s * 0.34)), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
        $fmt = New-Object System.Drawing.StringFormat
        $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
        $area = New-Object System.Drawing.RectangleF 0, ([float]($s * 0.10)), $s, ([float]($s * 0.42))
        $g.DrawString('991', $font, (New-Object System.Drawing.SolidBrush $text), $area, $fmt)
    }

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) {
        # 256 px: PNG compresso (standard da Windows Vista).
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Dimensioni piccole: DIB 32 bit BGRA dal basso verso l'alto + maschera AND vuota (massima compatibilità).
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
        $bw.Write([UInt32]0); $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $s - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $s; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
        $bw.Write((New-Object byte[] ($maskRow * $s)))
        $bw.Flush()
    }
    $bmp.Dispose()
    , $ms.ToArray()
}

# File ICO: DIB 32 bit fino a 128 px, PNG a 256 px.
$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($s in $sizes) { , (New-Png $s) }
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $w.Write([byte[]]$data) }
$w.Close()
"Creato $out"
