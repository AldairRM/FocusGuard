# Gera os ícones .ico do FocusGuard (escudo) sem ferramentas externas.
# Uso: powershell -ExecutionPolicy Bypass -File tools\generate-icons.ps1
# Entradas 16/24/32/48 em DIB 32 bpp (compatível com qualquer API de ícone) e 256 em PNG.
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\src\FocusGuard.Desktop\Assets')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-ShieldBitmap([int]$size, [System.Drawing.Color]$fill, [bool]$locked) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = $size / 32.0
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddBezier((16*$s), (1.5*$s), (21*$s), (4.5*$s), (25*$s), (5*$s), (29*$s), (5*$s))
    $path.AddLine((29*$s), (5*$s), (29*$s), (15*$s))
    $path.AddBezier((29*$s), (15*$s), (29*$s), (23*$s), (23*$s), (28*$s), (16*$s), (30.5*$s))
    $path.AddBezier((16*$s), (30.5*$s), (9*$s), (28*$s), (3*$s), (23*$s), (3*$s), (15*$s))
    $path.AddLine((3*$s), (15*$s), (3*$s), (5*$s))
    $path.AddBezier((3*$s), (5*$s), (7*$s), (5*$s), (11*$s), (4.5*$s), (16*$s), (1.5*$s))
    $path.CloseFigure()

    $brush = New-Object System.Drawing.SolidBrush $fill
    $g.FillPath($brush, $path)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)

    if ($locked) {
        # Cadeado: arco + corpo.
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(1.5, 2.2*$s))
        $g.DrawArc($pen, (11.5*$s), (8*$s), (9*$s), (9*$s), 180, 180)
        $g.DrawLine($pen, (11.5*$s), (12.5*$s), (11.5*$s), (15*$s))
        $g.DrawLine($pen, (20.5*$s), (12.5*$s), (20.5*$s), (15*$s))
        $g.FillRectangle($white, (9.5*$s), (14.5*$s), (13*$s), (9.5*$s))
        $pen.Dispose()
    } else {
        # Ponto central: "pronto".
        $g.FillEllipse($white, (11*$s), (10.5*$s), (10*$s), (10*$s))
    }

    $white.Dispose(); $brush.Dispose(); $path.Dispose(); $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    # BITMAPINFOHEADER: altura dobrada (XOR + AND).
    $bw.Write([int]40); $bw.Write([int]$w); $bw.Write([int]($h*2)); $bw.Write([int16]1); $bw.Write([int16]32)
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($w / 32.0) * 4)
    $bw.Write((New-Object byte[] ($maskRow * $h)))
    $bw.Flush()
    return $ms.ToArray()
}

function Write-Icon([string]$file, [System.Drawing.Color]$fill, [bool]$locked) {
    $sizes = 16, 24, 32, 48, 256
    $images = foreach ($size in $sizes) {
        $bmp = New-ShieldBitmap $size $fill $locked
        if ($size -eq 256) {
            $ms = New-Object System.IO.MemoryStream
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            , $ms.ToArray()
        } else {
            , (Get-DibBytes $bmp)
        }
        $bmp.Dispose()
    }

    $out = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $out
    $bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]$images[$i].Length); $bw.Write([int]$offset)
        $offset += $images[$i].Length
    }
    foreach ($img in $images) { $bw.Write([byte[]]$img) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($file, $out.ToArray())
    Write-Host "Gerado: $file"
}

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
Write-Icon (Join-Path $OutputDirectory 'focusguard.ico') ([System.Drawing.Color]::FromArgb(255, 37, 99, 235)) $false
Write-Icon (Join-Path $OutputDirectory 'focusguard-active.ico') ([System.Drawing.Color]::FromArgb(255, 220, 38, 38)) $true
