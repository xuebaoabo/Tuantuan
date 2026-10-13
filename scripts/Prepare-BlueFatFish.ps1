param(
    [string]$SourceDirectory = (Join-Path $PSScriptRoot '../artifacts/blue-fat-fish-source'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../src/Tuantuan/Resources/Pet/BlueFatFish')
)

# 将固定版本已下载的透明图集按原始单元格拆为播放器资源；不下载、执行或重绘上游内容。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$SourceDirectory = [System.IO.Path]::GetFullPath($SourceDirectory)
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$revision = '7661c8b304c5400701f91da01b1a643a207331de'
$atlasDictionary = @{}
$frameDictionary = [ordered]@{}

function Write-PetFrame([string]$Atlas, [int]$Index, [int]$DurationMs) {
    $key = "$Atlas/$Index"
    if (-not $frameDictionary.Contains($key)) {
        if (-not $atlasDictionary.ContainsKey($Atlas)) {
            $atlasDictionary[$Atlas] = [System.Drawing.Bitmap]::new((Join-Path $SourceDirectory "$Atlas.png"))
        }
        $source = $atlasDictionary[$Atlas]
        $columns = if ($Atlas -eq 'idle-front') { 2 } else { 4 }
        if ($source.Width % $columns -ne 0) { throw "图集宽度不符合约定：$Atlas" }
        $cell = [int]($source.Width / $columns)
        $x = [int](($Index % $columns) * $cell)
        $y = [int]([Math]::Floor($Index / $columns) * $cell)
        if ($Index -lt 0 -or $y + $cell -gt $source.Height) { throw "图集帧越界：$key" }
        $file = '{0}-{1:D2}.png' -f $Atlas, $Index
        if ($Atlas -eq 'idle-front') { $file = if ($Index -eq 0) { 'idle.png' } else { 'blink.png' } }
        $rectangle = [System.Drawing.Rectangle]::new($x, $y, $cell, $cell)
        $frame = $source.Clone($rectangle, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try { $frame.Save((Join-Path $OutputDirectory $file), [System.Drawing.Imaging.ImageFormat]::Png) }
        finally { $frame.Dispose() }
        $frameDictionary[$key] = [ordered]@{ file = $file; atlas = "assets/whale/$Atlas.png"; index = $Index; cell = $cell }
    }
    return [ordered]@{ file = $frameDictionary[$key].file; durationMs = $DurationMs }
}

function New-PetAnimation([string[]]$Frames, [bool]$Loop = $false, [string]$Symbol = '') {
    $animation = [ordered]@{
        frames = @($Frames | ForEach-Object {
            $parts = $_.Split(':')
            Write-PetFrame $parts[0] ([int]$parts[1]) ([int]$parts[2])
        })
        loop = $Loop
    }
    if ($Symbol) { $animation.symbol = $Symbol }
    return $animation
}

try {
    $states = [ordered]@{
        idle = New-PetAnimation @('idle-front:0:6200','idle-front:1:120','idle-front:0:4800','idle-front:1:120','idle-front:0:180','idle-front:1:120') $true
        blink = New-PetAnimation @('idle-front:0:120','idle-front:1:140','idle-front:0:120')
        happy = New-PetAnimation (@(1,5,9,13,17,21,25,29,31) | ForEach-Object { "dense-wave:${_}:150" }) $false 'star'
        confused = New-PetAnimation @('expressions:3:320','expressions:0:320','expressions:1:320','expressions:2:320','expressions:3:320') $false 'question'
        surprised = New-PetAnimation @('actions:14:700') $false 'exclamation'
        angry = New-PetAnimation @('actions:8:420','expressions:10:700')
        sad = New-PetAnimation @('actions:9:420','expressions:11:700') $false 'sweat'
        thinking = New-PetAnimation @('actions:2:700','actions:3:700','expressions:8:900') $false 'ellipsis'
        drowsy = New-PetAnimation @('expressions:14:1300')
        talking = New-PetAnimation @('actions:5:260','actions:7:260','actions:5:260','actions:7:260') $true 'bubble'
        sit = New-PetAnimation @('inbetween-sleep:7:160','inbetween-sleep:9:160','inbetween-sleep:11:180','inbetween-sleep:13:700') $false 'heart'
        lying = New-PetAnimation @('inbetween-sleep:17:220','inbetween-sleep:19:900')
        sleep = New-PetAnimation (@(17,19,21,23,25,27,29,31) | ForEach-Object { "inbetween-sleep:${_}:180" })
        jump = New-PetAnimation (@(0,1,3,5,7,9,11,13,15,17,19,21,23,25,27,29,31) | ForEach-Object { "inbetween-jump:${_}:100" })
        run = New-PetAnimation (@(0,1,3,2,4,5,6,7,8,9,11,10,12,13,14,15) | ForEach-Object { "inbetween-walk:${_}:90" }) $true
        turn = New-PetAnimation (@(0,1,2,3,4,5,6,7,6,5,4,3,2,1,0) | ForEach-Object { "motion-turn:${_}:110" })
        'hold-note' = New-PetAnimation @('actions:2:700','actions:3:900') $false 'note'
        'hold-list' = New-PetAnimation @('actions:5:700','actions:7:900') $false 'note'
        reminder = New-PetAnimation @('actions:10:1200') $false 'clock'
        'hold-book' = New-PetAnimation @('expressions:8:1400') $false 'translation'
        error = New-PetAnimation @('expressions:9:1200') $false 'question'
    }
    $atlasSourceList = @($atlasDictionary.Keys | Sort-Object | ForEach-Object {
        [ordered]@{ path = "assets/whale/$_.png"; sha256 = (Get-FileHash -LiteralPath (Join-Path $SourceDirectory "$_.png") -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    $manifest = [ordered]@{
        version = 1
        character = '蓝色大肥鱼'
        source = [ordered]@{
            author = 'YunYueSama'
            repository = 'https://github.com/YunYueSama/codex-deepseek-pet'
            revision = $revision
            license = 'LICENSE'
            notice = 'NOTICE.txt'
            adaptation = '按原图集单元格无重绘拆帧，选择关键帧并映射为团团动作。阅读/备忘/清单使用原手势与团团独立符号，不包含实际道具。'
            atlases = $atlasSourceList
            frames = @($frameDictionary.Values)
        }
        states = $states
    }
    [System.IO.File]::WriteAllText((Join-Path $OutputDirectory 'manifest.json'), ($manifest | ConvertTo-Json -Depth 12) + "`r`n", [System.Text.UTF8Encoding]::new($false))
    foreach ($file in @('LICENSE','ASSET_LICENSE.md')) { Copy-Item -LiteralPath (Join-Path $SourceDirectory $file) -Destination (Join-Path $OutputDirectory $file) -Force }
    [pscustomobject]@{ States = $states.Count; Frames = $frameDictionary.Count; OutputDirectory = $OutputDirectory }
}
finally {
    foreach ($atlas in $atlasDictionary.Values) { $atlas.Dispose() }
}
