Add-Type -AssemblyName System.Drawing

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$blobs = New-Object System.Collections.ArrayList

foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap ($s, $s)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $path = New-RoundedPath 0 0 ([single]$s) ([single]$s) ([single]($s * 0.22))
    $rect = New-Object System.Drawing.RectangleF 0, 0, ([single]$s), ([single]$s)
    $c1 = [System.Drawing.Color]::FromArgb(255, 0x38, 0x76, 0xF0)
    $c2 = [System.Drawing.Color]::FromArgb(255, 0x83, 0x54, 0xF5)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $c1, $c2, ([single]48)
    $g.FillPath($brush, $path)

    $cx = $s / 2.0
    $cy = $s / 2.0
    $ringR = $s * 0.295
    $penW = [single]([Math]::Max(1.0, $s * 0.095))
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(240, 255, 255, 255)), $penW
    $g.DrawEllipse($pen, ([single]($cx - $ringR)), ([single]($cy - $ringR)), ([single]($ringR * 2)), ([single]($ringR * 2)))

    $dotR = [single]([Math]::Max(0.8, $s * 0.08))
    $wb = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillEllipse($wb, ([single]($cx - $dotR)), ([single]($cy - $dotR)), ([single]($dotR * 2)), ([single]($dotR * 2)))

    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [void]$blobs.Add($ms.ToArray())
    $ms.Dispose()
    $bmp.Dispose()
}

$target = 'C:\Users\uu\WorkBuddy\2026-11-23-22-31-23\LumenBrowser\Assets\lumen.ico'
Write-Output ("sizes: " + $sizes.Count + " blobs: " + $blobs.Count + " target=" + $target)

$stream = [System.IO.File]::Open($target, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter ($stream)

$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = 0
    if ($s -lt 256) { $dim = $s }
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$blobs[$i].Length)
    $bw.Write([UInt32]$offset)
    $offset += $blobs[$i].Length
}

foreach ($b in $blobs) { $bw.Write($b) }

$bw.Flush()
$bw.Dispose()
$stream.Dispose()

$info = Get-Item $target
Write-Output ("icon written: " + $info.FullName + " (" + $info.Length + " bytes)")
