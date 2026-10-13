param(
    [string]$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path,
    [switch]$RevisedOnly
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sourceDirectory = Join-Path $ProjectRoot 'docs\visual\assets'
$outputDirectory = Join-Path $ProjectRoot 'src\Tuantuan\Resources\Pet'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null

function Get-VisibleBounds([System.Drawing.Bitmap]$Bitmap) {
    $left = $Bitmap.Width; $top = $Bitmap.Height; $right = -1; $bottom = -1
    for ($y = 0; $y -lt $Bitmap.Height; $y++) {
        for ($x = 0; $x -lt $Bitmap.Width; $x++) {
            if ($Bitmap.GetPixel($x, $y).A -gt 24) {
                $left = [Math]::Min($left, $x); $right = [Math]::Max($right, $x)
                $top = [Math]::Min($top, $y); $bottom = [Math]::Max($bottom, $y)
            }
        }
    }
    if ($right -lt 0) { throw 'Sprite has no visible pixels.' }
    $left = [Math]::Max(0, $left - 2); $top = [Math]::Max(0, $top - 2)
    $right = [Math]::Min($Bitmap.Width - 1, $right + 2)
    $bottom = [Math]::Min($Bitmap.Height - 1, $bottom + 2)
    return [System.Drawing.Rectangle]::new($left, $top, $right - $left + 1, $bottom - $top + 1)
}

function Export-Atlas([string]$File, [string[]]$Names, [int]$Columns, [int]$Rows, [double]$Scale) {
    $atlas = [System.Drawing.Bitmap]::new((Join-Path $sourceDirectory $File))
    try {
        for ($index = 0; $index -lt $Names.Length; $index++) {
            $left = [int][Math]::Round(($index % $Columns) * $atlas.Width / $Columns)
            $top = [int][Math]::Round([Math]::Floor($index / $Columns) * $atlas.Height / $Rows)
            $right = [int][Math]::Round((($index % $Columns) + 1) * $atlas.Width / $Columns)
            $bottom = [int][Math]::Round(([Math]::Floor($index / $Columns) + 1) * $atlas.Height / $Rows)
            # The generated atlas has a stray fragment from jump-04 at the very top of run-04's cell.
            # Its actual running character starts lower; use the empty gutter as the crop boundary.
            if ($Names[$index] -eq 'run-04') { $top += 24 }
            $cell = $atlas.Clone([System.Drawing.Rectangle]::new($left, $top, $right - $left, $bottom - $top), [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $sprite = [System.Drawing.Bitmap]::new(384, 384, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $drawing = [System.Drawing.Graphics]::FromImage($sprite)
            try {
                $bounds = Get-VisibleBounds $cell
                $width = [int][Math]::Round($bounds.Width * $Scale)
                $height = [int][Math]::Round($bounds.Height * $Scale)
                $factor = [Math]::Min(1, [Math]::Min(356.0 / $width, 338.0 / $height))
                $width = [int][Math]::Round($width * $factor)
                $height = [int][Math]::Round($height * $factor)
                $baseline = 353
                if ($Names[$index] -eq 'jump-02') { $baseline = 332 }
                if ($Names[$index] -eq 'jump-03') { $baseline = 304 }
                $target = [System.Drawing.Rectangle]::new([int][Math]::Round((384 - $width) / 2), $baseline - $height, $width, $height)
                $drawing.Clear([System.Drawing.Color]::Transparent)
                $drawing.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
                $drawing.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $drawing.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $drawing.DrawImage($cell, $target, $bounds, [System.Drawing.GraphicsUnit]::Pixel)
                $sprite.Save((Join-Path $outputDirectory ($Names[$index] + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
                Write-Output "$($Names[$index]): source $bounds => $target"
            }
            finally { $drawing.Dispose(); $sprite.Dispose(); $cell.Dispose() }
        }
    }
    finally { $atlas.Dispose() }
}

function Export-RevisedSprite([string]$Name, [int]$MaxWidth, [int]$MaxHeight) {
    $master = [System.Drawing.Bitmap]::new((Join-Path $sourceDirectory ($Name + '-v2-master.png')))
    $sprite = [System.Drawing.Bitmap]::new(384, 384, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $drawing = [System.Drawing.Graphics]::FromImage($sprite)
    try {
        $bounds = Get-VisibleBounds $master
        # 原始透明母版完整保留；运行图只裁掉留白、等比缩小并按足底对齐，不重绘或放大。
        $factor = [Math]::Min(1.0, [Math]::Min($MaxWidth / [double]$bounds.Width, $MaxHeight / [double]$bounds.Height))
        $width = [int][Math]::Round($bounds.Width * $factor)
        $height = [int][Math]::Round($bounds.Height * $factor)
        $target = [System.Drawing.Rectangle]::new([int][Math]::Round((384 - $width) / 2), 353 - $height, $width, $height)
        $drawing.Clear([System.Drawing.Color]::Transparent)
        $drawing.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $drawing.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $drawing.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $drawing.DrawImage($master, $target, $bounds, [System.Drawing.GraphicsUnit]::Pixel)
        $sprite.Save((Join-Path $outputDirectory ($Name + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Output "${Name}: original $($master.Width)x$($master.Height); crop $bounds => $target"
    }
    finally { $drawing.Dispose(); $sprite.Dispose(); $master.Dispose() }
}

if (!$RevisedOnly) {
    Export-Atlas 'expressions-atlas.png' @('idle','blink','happy','confused','surprised','angry','sad','thinking','drowsy','talking','sleep','lying') 4 3 1.02
    Export-Atlas 'motions-atlas.png' @('jump-01','jump-02','jump-03','jump-04','run-01','run-02','run-03','run-04','turn-01','turn-02','turn-03','turn-04','sit','hold-note','reminder','hold-book') 4 4 1.20
    Copy-Item -LiteralPath (Join-Path $outputDirectory 'confused.png') -Destination (Join-Path $outputDirectory 'error.png')
    Export-Atlas 'checklist-master.png' @('hold-list') 1 1 0.30
}
Export-RevisedSprite 'hold-note' 336 320
Export-RevisedSprite 'hold-list' 336 320
Export-RevisedSprite 'reminder' 336 320
Export-RevisedSprite 'lying' 348 190
