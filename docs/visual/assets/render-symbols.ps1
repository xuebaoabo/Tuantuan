param([string]$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$resourcePath = Join-Path $ProjectRoot 'src\Tuantuan\Resources\EmotionSymbols.xaml'
$assetDirectory = Join-Path $ProjectRoot 'src\Tuantuan\Resources\Pet'
$evidenceDirectory = Join-Path $ProjectRoot 'docs\visual\assets'
$resources = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText($resourcePath))
$names = 'ellipsis','question','exclamation','heart','sweat','star','clock','note','bubble','translation'
$canvas = [Windows.Controls.Canvas]::new()
$canvas.Width = 680
$canvas.Height = 270
$canvas.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#FAFBFA')
$title = [Windows.Controls.TextBlock]::new()
$title.Text = 'OFFSCREEN vector resource check - 32 DIP and 20 DIP (not a desktop screenshot)'
$title.FontSize = 13
[Windows.Controls.Canvas]::SetLeft($title, 14)
[Windows.Controls.Canvas]::SetTop($title, 12)
$null = $canvas.Children.Add($title)
for ($i = 0; $i -lt $names.Count; $i++) {
    $x = 12 + ($i % 5) * 134
    $y = 50 + [math]::Floor($i / 5) * 110
    $large = [Windows.Controls.Image]::new()
    $large.Source = $resources[$names[$i]]
    $large.Width = 32
    $large.Height = 32
    [Windows.Controls.Canvas]::SetLeft($large, $x + 21)
    [Windows.Controls.Canvas]::SetTop($large, $y + 7)
    $null = $canvas.Children.Add($large)
    $small = [Windows.Controls.Image]::new()
    $small.Source = $resources[$names[$i]]
    $small.Width = 20
    $small.Height = 20
    [Windows.Controls.Canvas]::SetLeft($small, $x + 74)
    [Windows.Controls.Canvas]::SetTop($small, $y + 13)
    $null = $canvas.Children.Add($small)
    $label = [Windows.Controls.TextBlock]::new()
    $label.Text = $names[$i]
    $label.FontSize = 12
    $label.Width = 122
    $label.TextAlignment = 'Center'
    [Windows.Controls.Canvas]::SetLeft($label, $x)
    [Windows.Controls.Canvas]::SetTop($label, $y + 55)
    $null = $canvas.Children.Add($label)
}
$canvas.Measure([Windows.Size]::new(680,270))
$canvas.Arrange([Windows.Rect]::new(0,0,680,270))
$canvas.UpdateLayout()
$bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(680,270,96,96,[Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($canvas)
$encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$output = [IO.File]::Create((Join-Path $evidenceDirectory 'emotion-symbols-offscreen.png'))
try { $encoder.Save($output) } finally { $output.Dispose() }

# RenderTargetBitmap 的 96/144/192 DPI 是离屏采样条件，不改变系统 DPI，也不证明混合屏行为。
$frameFiles = @(Get-ChildItem -LiteralPath $assetDirectory -Filter '*.png' | Sort-Object Name)
$manifest = Get-Content -LiteralPath (Join-Path $assetDirectory 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$symbolByFrame = @{}
foreach ($state in $manifest.states.PSObject.Properties) {
    if ($state.Value.symbol) { $symbolByFrame[$state.Value.frames[0].file] = $state.Value.symbol }
}
foreach ($dpi in @(96,144,192)) {
    $percentage = [int]($dpi / 96.0 * 100)
    $sheet = [Windows.Controls.Canvas]::new()
    $sheet.Width = 960
    $sheet.Height = 1060
    $sheet.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#FAFBFA')
    $heading = [Windows.Controls.TextBlock]::new()
    $heading.Text = "OFFSCREEN $percentage% ($dpi DPI) - 140 DIP pet; 20/32 DIP symbols - NOT a desktop screenshot"
    $heading.FontSize = 14
    [Windows.Controls.Canvas]::SetLeft($heading, 14)
    [Windows.Controls.Canvas]::SetTop($heading, 12)
    $null = $sheet.Children.Add($heading)
    $note = [Windows.Controls.TextBlock]::new()
    $note.Text = 'Gray line: common foot anchor. Jump lift is intentional. Original runtime PNGs remain 384 x 384.'
    $note.FontSize = 12
    [Windows.Controls.Canvas]::SetLeft($note, 14)
    [Windows.Controls.Canvas]::SetTop($note, 33)
    $null = $sheet.Children.Add($note)
    for ($i = 0; $i -lt $frameFiles.Count; $i++) {
        $x = 10 + ($i % 6) * 158
        $y = 57 + [math]::Floor($i / 6) * 169
        $composition = [Windows.Controls.Grid]::new()
        $composition.Width = 140
        $composition.Height = 140
        $anchor = [Windows.Shapes.Line]::new()
        $anchor.X1 = 0; $anchor.X2 = 140
        $anchor.Y1 = 8 + 129 * 353.0 / 384.0; $anchor.Y2 = $anchor.Y1
        $anchor.Stroke = [Windows.Media.Brushes]::LightGray
        $anchor.StrokeThickness = 0.5
        $null = $composition.Children.Add($anchor)
        $character = [Windows.Controls.Image]::new()
        $character.Source = [Windows.Media.Imaging.BitmapImage]::new([Uri]::new($frameFiles[$i].FullName))
        $character.Stretch = 'Uniform'
        $character.Margin = [Windows.Thickness]::new(3,8,3,3)
        $null = $composition.Children.Add($character)
        $symbolName = $symbolByFrame[$frameFiles[$i].Name]
        if ($symbolName) {
            $symbol = [Windows.Controls.Image]::new()
            $symbol.Source = $resources[$symbolName]
            $symbol.Width = 30.8; $symbol.Height = 30.8
            $symbol.HorizontalAlignment = 'Right'; $symbol.VerticalAlignment = 'Top'
            $symbol.Margin = [Windows.Thickness]::new(0,1,1,0)
            $symbol.IsHitTestVisible = $false
            $null = $composition.Children.Add($symbol)
        }
        [Windows.Controls.Canvas]::SetLeft($composition, $x)
        [Windows.Controls.Canvas]::SetTop($composition, $y)
        $null = $sheet.Children.Add($composition)
        $caption = [Windows.Controls.TextBlock]::new()
        $caption.Text = $frameFiles[$i].BaseName
        $caption.FontSize = 12; $caption.Width = 140; $caption.TextAlignment = 'Center'
        [Windows.Controls.Canvas]::SetLeft($caption, $x)
        [Windows.Controls.Canvas]::SetTop($caption, $y + 141)
        $null = $sheet.Children.Add($caption)
    }
    for ($i = 0; $i -lt $names.Count; $i++) {
        $x = 10 + ($i % 5) * 190
        $y = 911 + [math]::Floor($i / 5) * 65
        foreach ($size in @(32,20)) {
            $symbol = [Windows.Controls.Image]::new()
            $symbol.Source = $resources[$names[$i]]
            $symbol.Width = $size; $symbol.Height = $size
            $offset = 28
            if ($size -eq 20) { $offset = 78 }
            [Windows.Controls.Canvas]::SetLeft($symbol, $x + $offset)
            [Windows.Controls.Canvas]::SetTop($symbol, $y + (32 - $size) / 2)
            $null = $sheet.Children.Add($symbol)
        }
        $caption = [Windows.Controls.TextBlock]::new()
        $caption.Text = $names[$i]; $caption.FontSize = 12; $caption.Width = 140; $caption.TextAlignment = 'Center'
        [Windows.Controls.Canvas]::SetLeft($caption, $x)
        [Windows.Controls.Canvas]::SetTop($caption, $y + 34)
        $null = $sheet.Children.Add($caption)
    }
    $sheet.Measure([Windows.Size]::new(960,1060))
    $sheet.Arrange([Windows.Rect]::new(0,0,960,1060))
    $sheet.UpdateLayout()
    $rendered = [Windows.Media.Imaging.RenderTargetBitmap]::new([int](960*$dpi/96),[int](1060*$dpi/96),$dpi,$dpi,[Windows.Media.PixelFormats]::Pbgra32)
    $rendered.Render($sheet)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($rendered))
    $output = [IO.File]::Create((Join-Path $evidenceDirectory "pet-symbols-dpi-$percentage-offscreen.png"))
    try { $encoder.Save($output) } finally { $output.Dispose() }
}
Write-Output 'Rendered independent symbols and 100/150/200% OFFSCREEN character/symbol sheets; system DPI was not changed.'
