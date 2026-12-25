param(
    [string]$OutPath = (Join-Path $PSScriptRoot "..\src\ClipStudio.App\app.ico")
)

Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($size * 0.055)
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, [float]($size - 2 * $pad), [float]($size - 2 * $pad))
    $r2 = [float]($size * 0.54)
    if ($r2 -gt $rect.Width) { $r2 = $rect.Width }
    if ($r2 -gt $rect.Height) { $r2 = $rect.Height }
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($rect.X, $rect.Y, $r2, $r2, 180, 90)
    $path.AddArc($rect.Right - $r2, $rect.Y, $r2, $r2, 270, 90)
    $path.AddArc($rect.Right - $r2, $rect.Bottom - $r2, $r2, $r2, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $r2, $r2, $r2, 90, 90)
    $path.CloseFigure()

    $c1 = [System.Drawing.Color]::FromArgb(255, 38, 220, 198)
    $c2 = [System.Drawing.Color]::FromArgb(255, 79, 124, 255)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $c1, $c2, 45.0)
    $g.FillPath($brush, $path)
    $brush.Dispose()

    $penW = [Math]::Max(1.0, $size * 0.022)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(64, 255, 255, 255), [float]$penW)
    $g.DrawPath($pen, $path)
    $pen.Dispose()

    $heights = @(0.30, 0.52, 0.78, 0.48, 0.28)
    $barW = [float]($size * 0.095)
    $gap = [float]($size * 0.062)
    $totalW = $heights.Count * $barW + ($heights.Count - 1) * $gap
    $startX = [float](($size - $totalW) / 2.0)
    $centerY = [float]($size / 2.0)
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 255, 255, 255))
    for ($i = 0; $i -lt $heights.Count; $i++) {
        $h = [float]($size * 0.56 * $heights[$i])
        $x = [float]($startX + $i * ($barW + $gap))
        $y = [float]($centerY - $h / 2.0)
        $c = [float][Math]::Min($barW * 0.38, $h * 0.38)
        $c2d = $c * 2
        $barPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $barPath.AddArc($x, $y, $c2d, $c2d, 180, 90)
        $barPath.AddArc($x + $barW - $c2d, $y, $c2d, $c2d, 270, 90)
        $barPath.AddArc($x + $barW - $c2d, $y + $h - $c2d, $c2d, $c2d, 0, 90)
        $barPath.AddArc($x, $y + $h - $c2d, $c2d, $c2d, 90, 90)
        $barPath.CloseFigure()
        $g.FillPath($white, $barPath)
        $barPath.Dispose()
    }
    $white.Dispose()
    $path.Dispose()
    $g.Dispose()
    return $bmp
}

function ConvertTo-IconDib([System.Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $rect = New-Object System.Drawing.Rectangle(0, 0, $s, $s)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $pixels = New-Object byte[] ($stride * $s)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
    $bmp.UnlockBits($data)

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
    $xorSize = $s * $s * 4
    $andSize = $maskStride * $s
    $bw.Write([uint32]40)
    $bw.Write([int32]$s)
    $bw.Write([int32]($s * 2))
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]0)
    $bw.Write([uint32]($xorSize + $andSize))
    $bw.Write([int32]0)
    $bw.Write([int32]0)
    $bw.Write([uint32]0)
    $bw.Write([uint32]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        $bw.Write($pixels, $y * $stride, $s * 4)
    }
    $mask = New-Object byte[] $andSize
    $bw.Write($mask)
    $bw.Flush()
    $result = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return ,$result
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$entries = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $dib = ConvertTo-IconDib $bmp
    $entries += ,@($s, $dib)
    $bmp.Dispose()
}

$outDir = Split-Path -Parent $OutPath
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

$fs = [System.IO.File]::Create($OutPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($entry in $entries) {
    $s = [int]$entry[0]; $bytes = [byte[]]$entry[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim)
    $bw.Write([byte]$dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($entry in $entries) {
    $bytes = [byte[]]$entry[1]
    $bw.Write($bytes)
}
$bw.Flush(); $bw.Dispose(); $fs.Dispose()
Write-Output "Icon geschrieben: $OutPath ($((Get-Item $OutPath).Length) Bytes)"
