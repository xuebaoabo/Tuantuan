param(
    [string]$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path,
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$assetDirectory = Join-Path $ProjectRoot 'src\Tuantuan\Resources\Pet'
$stateDictionary = [ordered]@{}

function Add-PetState([string]$Name, [string]$Label, [string[]]$Files, [int[]]$Durations, [bool]$Loop, [string]$Category) {
    $frameList = @()
    for ($index = 0; $index -lt $Files.Length; $index++) {
        if (!(Test-Path -LiteralPath (Join-Path $assetDirectory $Files[$index]))) { throw "Missing frame: $($Files[$index])" }
        $frameList += [ordered]@{ file=$Files[$index]; durationMs=$Durations[$index] }
    }
    $stateDictionary[$Name] = [ordered]@{ label=$Label; category=$Category; frames=$frameList; loop=$Loop }
}

$idleFrameList = @(
    'idle.png','blink.png','idle.png','blink.png','idle.png','blink.png','idle.png',
    'turn-01.png','turn-02.png','turn-03.png','turn-04.png','turn-03.png','turn-02.png','turn-01.png',
    'idle.png','blink.png','idle.png','sit.png','idle.png','blink.png','drowsy.png','lying.png','drowsy.png','idle.png'
)
$idleDurations = @(8000,150,8000,150,7000,150,6500,240,240,240,600,240,240,240,8500,150,7000,3000,6500,150,1200,3000,1000,7510)
Add-PetState 'idle' '默认 / 自然待机' $idleFrameList $idleDurations $true 'expression'
Add-PetState 'blink' '眨眼' @('blink.png','idle.png') @(160,140) $false 'expression'
Add-PetState 'happy' '开心' @('happy.png','idle.png') @(1250,200) $false 'expression'
Add-PetState 'confused' '疑惑' @('confused.png') @(1700) $false 'expression'
Add-PetState 'surprised' '惊讶' @('surprised.png') @(1200) $false 'expression'
Add-PetState 'angry' '生气' @('angry.png') @(1400) $false 'expression'
Add-PetState 'sad' '委屈' @('sad.png') @(1800) $false 'expression'
Add-PetState 'thinking' '思考' @('thinking.png','idle.png') @(1500,350) $true 'expression'
Add-PetState 'drowsy' '困倦' @('drowsy.png','blink.png') @(2200,500) $false 'expression'
Add-PetState 'talking' '聊天表情（仅预览）' @('talking.png','idle.png','talking.png') @(420,250,420) $false 'expression'
Add-PetState 'sit' '坐下 / 抱瓜子' @('sit.png') @(2600) $false 'pose'
Add-PetState 'lying' '趴着' @('lying.png') @(3200) $false 'pose'
Add-PetState 'sleep' '睡觉' @('sleep.png') @(5000) $true 'pose'
Add-PetState 'jump' '跳跃' @('jump-01.png','jump-02.png','jump-03.png','jump-04.png','idle.png') @(120,120,190,150,180) $false 'motion'
Add-PetState 'run' '奔跑' @('run-01.png','run-02.png','run-03.png','run-04.png','run-01.png','run-02.png','run-03.png','run-04.png','idle.png') @(110,110,110,110,110,110,110,110,150) $false 'motion'
Add-PetState 'turn' '转身' @('turn-01.png','turn-02.png','turn-03.png','turn-04.png','turn-03.png','turn-02.png','turn-01.png','idle.png') @(130,130,150,480,150,130,130,150) $false 'motion'
Add-PetState 'hold-note' '读备忘本' @('hold-note.png') @(2400) $false 'prop'
Add-PetState 'hold-list' '指向清单' @('hold-list.png') @(2400) $false 'prop'
Add-PetState 'reminder' '扶闹钟提示 / 待确认提醒' @('reminder.png') @(1600) $true 'prop'
Add-PetState 'hold-book' '抱词典（仅预览）' @('hold-book.png') @(2400) $false 'prop'
Add-PetState 'error' '保存或操作失败' @('error.png') @(2200) $false 'feedback'

$symbolMap = [ordered]@{
    happy='star'; confused='question'; surprised='exclamation'; angry='exclamation'; sad='sweat'
    thinking='ellipsis'; sit='heart'; talking='bubble'; 'hold-note'='note'; reminder='clock'
    'hold-book'='translation'; error='question'
}
foreach ($state in $symbolMap.Keys) { $stateDictionary[$state]['symbol'] = $symbolMap[$state] }

$manifest = [ordered]@{
    version=1
    character='Tuantuan'
    created='2026-10-07'
    canvas=[ordered]@{width=384;height=384;format='PNG RGBA'}
    anchor=[ordered]@{x=0.5;y=(353.0/384.0)}
    propAnchor=[ordered]@{x=0.5;y=0.66;description='道具与前爪遮挡分别绘入各姿态帧；本锚点仅作位置参考，不是统一的道具贴图点。'}
    source=[ordered]@{
        method='OpenAI built-in image_gen; identity-preserving redraw'
        reference='references/01-approved-design.png'
        characterOnlyReference='references/03-character-reference.png'
        masters='docs/visual/assets'
        processing='System.Drawing deterministic atlas splitting for original frames; revised individual masters cropped and downscaled proportionally to 384x384 with alpha retained, never enlarged'
        prompts='docs/visual/assets/generation-prompts.md'
        revisions=@(
            [ordered]@{release='0.1.4';date='2026-10-07';file='hold-note.png';master='hold-note-v2-master.png';originalWidth=1254;originalHeight=1254;generatedFile='exec-462391d0-1f4f-4fd5-9bef-cddd19793c32.png';pose='Three-quarter seated pose holding an open blue notebook';maxWidth=336;maxHeight=320;baseline=353},
            [ordered]@{release='0.1.4';date='2026-10-07';file='hold-list.png';master='hold-list-v2-master.png';originalWidth=1254;originalHeight=1254;generatedFile='exec-dabef3b0-b321-4653-8913-8a08baaecca2.png';pose='Three-quarter standing pose holding a mint checklist to one side';maxWidth=336;maxHeight=320;baseline=353},
            [ordered]@{release='0.1.4';date='2026-10-07';file='reminder.png';master='reminder-v2-master.png';originalWidth=1254;originalHeight=1254;generatedFile='exec-6a4afaac-690a-4365-9ba3-9cabff19603a.png';pose='Tilted seated pose with a blue alarm clock beside the body';maxWidth=336;maxHeight=320;baseline=353},
            [ordered]@{release='0.1.4';date='2026-10-07';file='lying.png';master='lying-v2-master.png';originalWidth=1254;originalHeight=1254;generatedFile='exec-f27bf699-2b86-481a-ab5e-acbcd2d0b2f5.png';pose='Low horizontal body with head resting on forepaws';maxWidth=348;maxHeight=190;baseline=353}
        )
    }
    playback=[ordered]@{singleMainAction=$true;priorityOrder=@('drag','reminder','feedback','preview','idle');hidePausesAnimation=$true;missingFrameFallback='idle';timerIndependentOfReminderScheduling=$true;idleCycleMs=70000;idleSequence='Mostly idle and blink; a brief turn sequence near the middle, then short seated and lying rests without changing window position'}
    states=$stateDictionary
    emotionSymbols=[ordered]@{
        source='Resources/EmotionSymbols.xaml'
        format='WPF DrawingImage; original vector artwork'
        canvas='32x32 logical units, resolution independent'
        composition='Separate top-right vector layer; symbols are not baked into character PNGs; pointer input disabled'
        preview='Settings independent symbol preview; bubble and translation are resources only'
    }
}
if ([string]::IsNullOrWhiteSpace($OutputPath)) { $OutputPath = Join-Path $assetDirectory 'manifest.json' }
$manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $OutputPath -Encoding utf8
Write-Output "Wrote $($stateDictionary.Count) states."
