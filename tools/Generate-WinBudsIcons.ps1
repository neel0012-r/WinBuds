$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$Root = Split-Path $PSScriptRoot -Parent
$AssetsDir = Join-Path $Root "assets"
$WorkerDir = Join-Path $Root "src\WinBuds.Worker"
$UiDir = Join-Path $Root "src\WinBuds.UI"
$UiAssetsDir = Join-Path $UiDir "Assets"

foreach ($d in @($AssetsDir, $WorkerDir, $UiDir, $UiAssetsDir)) {
    New-Item -ItemType Directory -Force -Path $d | Out-Null
}

function Draw-WinBudsBitmap([int]$size, [bool]$trayMode) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    if (-not $trayMode) {
        $pad = $size * 0.05
        $w = $size - 2 * $pad
        $rad = $size * 0.24
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $rad * 2
        $path.AddArc($pad, $pad, $d, $d, 180, 90)
        $path.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
        $path.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
        $path.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
        $path.CloseFigure()

        $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.PointF(0, 0)),
            (New-Object System.Drawing.PointF($size, $size)),
            [System.Drawing.Color]::FromArgb(255, 13, 27, 48),
            [System.Drawing.Color]::FromArgb(255, 10, 88, 168)
        )
        $g.FillPath($bgBrush, $path)

        $ringPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(140, 56, 189, 248)), ([Math]::Max(1.5, $size * 0.025))
        $g.DrawPath($ringPen, $path)
        $bgBrush.Dispose(); $ringPen.Dispose(); $path.Dispose()
    }

    # Draw sleek twin earbuds silhouette in bright cyan-white gradient
    $budBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, $size * 0.15)),
        (New-Object System.Drawing.PointF($size, $size * 0.85)),
        [System.Drawing.Color]::FromArgb(255, 224, 247, 255),
        [System.Drawing.Color]::FromArgb(255, 56, 189, 248)
    )

    $s = [float]$size
    # Left earbud head + stem
    $g.FillEllipse($budBrush, $s * 0.18, $s * 0.24, $s * 0.25, $s * 0.28)
    $g.FillEllipse($budBrush, $s * 0.14, $s * 0.30, $s * 0.11, $s * 0.16)
    $g.FillRectangle($budBrush, $s * 0.30, $s * 0.44, $s * 0.095, $s * 0.31)
    $g.FillEllipse($budBrush, $s * 0.30, $s * 0.70, $s * 0.095, $s * 0.095)

    # Right earbud head + stem
    $g.FillEllipse($budBrush, $s * 0.57, $s * 0.24, $s * 0.25, $s * 0.28)
    $g.FillEllipse($budBrush, $s * 0.75, $s * 0.30, $s * 0.11, $s * 0.16)
    $g.FillRectangle($budBrush, $s * 0.605, $s * 0.44, $s * 0.095, $s * 0.31)
    $g.FillEllipse($budBrush, $s * 0.605, $s * 0.70, $s * 0.095, $s * 0.095)

    # Subtle cyan acoustic wave arc above buds
    $arcPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(220, 96, 165, 250)), ([Math]::Max(1.8, $s * 0.042))
    $arcPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $arcPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($arcPen, $s * 0.33, $s * 0.12, $s * 0.34, $s * 0.18, 205, 130)

    $arcPen.Dispose(); $budBrush.Dispose(); $g.Dispose()
    return $bmp
}

function Save-Ico([string]$path, [int[]]$sizes, [bool]$trayMode) {
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $pngChunks = @()
    foreach ($sz in $sizes) {
        $bmp = Draw-WinBudsBitmap $sz $trayMode
        $pms = New-Object System.IO.MemoryStream
        $bmp.Save($pms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngChunks += ,([PSCustomObject]@{ Size = $sz; Bytes = $pms.ToArray() })
        $pms.Dispose(); $bmp.Dispose()
    }
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$pngChunks.Count)
    $offset = 6 + 16 * $pngChunks.Count
    foreach ($c in $pngChunks) {
        $dim = if ($c.Size -ge 256) { [byte]0 } else { [byte]$c.Size }
        $bw.Write($dim); $bw.Write($dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]$c.Bytes.Length); $bw.Write([UInt32]$offset)
        $offset += $c.Bytes.Length
    }
    foreach ($c in $pngChunks) { $bw.Write($c.Bytes) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($path, $ms.ToArray())
    $bw.Dispose(); $ms.Dispose()
}

Save-Ico (Join-Path $AssetsDir "WinBuds.ico") @(16, 24, 32, 48, 64, 128, 256) $false
Save-Ico (Join-Path $AssetsDir "tray.ico") @(16, 24, 32, 48) $true

$b192 = Draw-WinBudsBitmap 192 $false
$b192.Save((Join-Path $AssetsDir "icon-192.png"), [System.Drawing.Imaging.ImageFormat]::Png)
$b192.Dispose()

$b512 = Draw-WinBudsBitmap 512 $false
$b512.Save((Join-Path $AssetsDir "icon-512.png"), [System.Drawing.Imaging.ImageFormat]::Png)
$b512.Dispose()

Copy-Item (Join-Path $AssetsDir "WinBuds.ico") (Join-Path $WorkerDir "app.ico") -Force
Copy-Item (Join-Path $AssetsDir "tray.ico") (Join-Path $WorkerDir "tray.ico") -Force
Copy-Item (Join-Path $AssetsDir "WinBuds.ico") (Join-Path $UiDir "app.ico") -Force
Copy-Item (Join-Path $AssetsDir "icon-192.png") (Join-Path $UiAssetsDir "icon-192.png") -Force
Write-Host "Icons generated successfully."
