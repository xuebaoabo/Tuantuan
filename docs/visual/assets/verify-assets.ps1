param([string]$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
/// <summary>Counts alpha coverage of BGRA sprite pixels without changing the image.</summary>
public static class PetAlphaMetrics
{
    /// <summary>Returns transparent, partial, opaque, visible-border and visible pixel counts.</summary>
    public static long[] CountPixels(byte[] pixels, int width, int height, int stride)
    {
        var counts = new long[5];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte alpha = pixels[y * stride + x * 4 + 3];
                if (alpha == 0) counts[0]++;
                else if (alpha == 255) counts[2]++;
                else counts[1]++;
                if (alpha > 24)
                {
                    counts[4]++;
                    if (x == 0 || y == 0 || x == width - 1 || y == height - 1) counts[3]++;
                }
            }
        }
        return counts;
    }
}
'@

$assetDirectory = Join-Path $ProjectRoot 'src\Tuantuan\Resources\Pet'
$evidenceDirectory = Join-Path $ProjectRoot 'docs\visual\assets'
$frameFiles = @(Get-ChildItem -LiteralPath $assetDirectory -Filter '*.png' | Sort-Object Name)
$reportList = @()
$preview = [System.Drawing.Bitmap]::new(980, ([int][Math]::Ceiling($frameFiles.Count / 7) * 170))
$drawing = [System.Drawing.Graphics]::FromImage($preview)
$font = [System.Drawing.Font]::new('Segoe UI',10)
try {
    $drawing.Clear([System.Drawing.Color]::FromArgb(255,249,245,240))
    $drawing.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    for ($index = 0; $index -lt $frameFiles.Count; $index++) {
        $source = [System.Drawing.Bitmap]::new($frameFiles[$index].FullName)
        try {
            if ($source.Width -ne 384 -or $source.Height -ne 384) { throw "Invalid runtime canvas: $($frameFiles[$index].Name)" }
            $rectangle = [System.Drawing.Rectangle]::new(0,0,$source.Width,$source.Height)
            $pixelBuffer = $source.LockBits($rectangle, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            try {
                $bytes = [byte[]]::new($pixelBuffer.Stride * $source.Height)
                [System.Runtime.InteropServices.Marshal]::Copy($pixelBuffer.Scan0,$bytes,0,$bytes.Length)
                $counts = [PetAlphaMetrics]::CountPixels($bytes,$source.Width,$source.Height,$pixelBuffer.Stride)
            }
            finally { $source.UnlockBits($pixelBuffer) }
            if ($counts[0] -lt 20000 -or $counts[4] -lt 10000 -or $counts[3] -gt 0) { throw "Invalid transparency or clipped border: $($frameFiles[$index].Name)" }
            $reportList += [ordered]@{ file=$frameFiles[$index].Name; width=$source.Width; height=$source.Height; transparentPixels=$counts[0]; partialAlphaPixels=$counts[1]; opaquePixels=$counts[2]; visibleBorderPixels=$counts[3]; visiblePixels=$counts[4]; bytes=$frameFiles[$index].Length; sha256=(Get-FileHash -LiteralPath $frameFiles[$index].FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
            $x = ($index % 7) * 140
            $y = [int][Math]::Floor($index / 7) * 170
            $drawing.DrawImage($source,$x,$y,140,140)
            $drawing.DrawString($frameFiles[$index].BaseName,$font,[System.Drawing.Brushes]::SaddleBrown,$x+9,$y+145)
        }
        finally { $source.Dispose() }
    }
    $preview.Save((Join-Path $evidenceDirectory 'runtime-contact-sheet.png'),[System.Drawing.Imaging.ImageFormat]::Png)
}
finally { $font.Dispose(); $drawing.Dispose(); $preview.Dispose() }

$manifest = Get-Content -LiteralPath (Join-Path $assetDirectory 'manifest.json') -Raw | ConvertFrom-Json
$expectedSymbolNames = @('ellipsis','question','exclamation','heart','sweat','star','clock','note','bubble','translation')
[xml]$symbolDocument = Get-Content -LiteralPath (Join-Path $ProjectRoot 'src\Tuantuan\Resources\EmotionSymbols.xaml') -Raw
$symbolNodes = $symbolDocument.SelectNodes("/*[local-name()='ResourceDictionary']/*[local-name()='DrawingImage']")
$symbolNames = @($symbolNodes | ForEach-Object { $_.GetAttribute('Key','http://schemas.microsoft.com/winfx/2006/xaml') })
if ($symbolNames.Count -ne 10 -or @(Compare-Object ($expectedSymbolNames | Sort-Object) ($symbolNames | Sort-Object)).Count -gt 0) {
    throw 'Emotion symbol library must contain exactly the ten approved keys.'
}
$symbolMappingCount = 0
foreach ($state in $manifest.states.PSObject.Properties) {
    foreach ($frame in $state.Value.frames) {
        if (!(Test-Path -LiteralPath (Join-Path $assetDirectory $frame.file))) { throw "Missing frame $($frame.file) in $($state.Name)." }
        if ($frame.durationMs -lt 50) { throw "Unreasonable duration in $($state.Name)." }
    }
    if ($state.Value.symbol) {
        if ($symbolNames -notcontains $state.Value.symbol) { throw "Unknown symbol $($state.Value.symbol) in $($state.Name)." }
        $symbolMappingCount++
    }
}
$requiredSymbols = @{happy='star';error='question';surprised='exclamation';reminder='clock';'hold-note'='note'}
foreach ($state in $requiredSymbols.Keys) {
    if ($manifest.states.$state.symbol -ne $requiredSymbols[$state]) { throw "Incorrect offline behavior symbol for $state." }
}
if ($manifest.emotionSymbols.source -ne 'Resources/EmotionSymbols.xaml') { throw 'Symbol source metadata is missing or incorrect.' }
$report = [ordered]@{ checkedUtc=(Get-Date).ToUniversalTime().ToString('o'); method='System.Drawing RGBA decode + complete per-pixel alpha scan; each 384x384; XML DrawingImage key and manifest mapping validation'; fileCount=$frameFiles.Count; stateCount=@($manifest.states.PSObject.Properties).Count; symbolCount=$symbolNames.Count; symbolMappingCount=$symbolMappingCount; allImagesHaveRealAlpha=$true; allVisibleCanvasBordersEmpty=$true; files=$reportList }
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $evidenceDirectory 'alpha-verification.json') -Encoding utf8

$backgroundPreview = [System.Drawing.Bitmap]::new(840,320)
$backgroundDrawing = [System.Drawing.Graphics]::FromImage($backgroundPreview)
$previewNames = @('idle','blink','happy','sleep','reminder','hold-list')
try {
    $backgroundDrawing.Clear([System.Drawing.Color]::FromArgb(255,35,42,52))
    $lightBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255,247,249,247))
    $backgroundDrawing.FillRectangle($lightBrush,0,0,840,160)
    $lightBrush.Dispose()
    $backgroundDrawing.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    for ($index=0; $index -lt $previewNames.Count; $index++) {
        $source=[System.Drawing.Bitmap]::new((Join-Path $assetDirectory ($previewNames[$index]+'.png')))
        try {
            $backgroundDrawing.DrawImage($source,$index*140,10,140,140)
            $backgroundDrawing.DrawImage($source,$index*140,170,140,140)
        }
        finally { $source.Dispose() }
    }
    $backgroundPreview.Save((Join-Path $evidenceDirectory 'alpha-background-preview.png'),[System.Drawing.Imaging.ImageFormat]::Png)
}
finally { $backgroundDrawing.Dispose(); $backgroundPreview.Dispose() }
Write-Output "Asset checks succeeded: $($frameFiles.Count) sprites have real alpha and empty visible borders; $(@($manifest.states.PSObject.Properties).Count) states reference existing frames; $($symbolNames.Count) independent symbols and $symbolMappingCount state mappings are valid. This is asset validation, not user visual acceptance."
