$ErrorActionPreference = 'Stop'
$soundDirectory = Join-Path $PSScriptRoot '..\src\Tuantuan\Resources\Sounds'
[IO.Directory]::CreateDirectory($soundDirectory) | Out-Null
$sounds = @{ welcome = @(523.25,659.25,783.99); reminder = @(659.25,523.25,659.25); complete = @(783.99,1046.5) }
foreach ($sound in $sounds.GetEnumerator()) {
    $sampleRate = 22050
    $noteLength = 0.16
    $count = [int]($sampleRate * $noteLength * $sound.Value.Count)
    $file = [IO.File]::Create((Join-Path $soundDirectory ($sound.Key + '.wav')))
    $writer = [IO.BinaryWriter]::new($file)
    try {
        $writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
        $writer.Write([int](36 + 2 * $count))
        $writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
        $writer.Write([int]16); $writer.Write([int16]1); $writer.Write([int16]1)
        $writer.Write([int]$sampleRate); $writer.Write([int]($sampleRate*2))
        $writer.Write([int16]2); $writer.Write([int16]16)
        $writer.Write([Text.Encoding]::ASCII.GetBytes('data')); $writer.Write([int]($count*2))
        for ($i=0; $i -lt $count; $i++) {
            $t=$i/$sampleRate
            $index=[Math]::Min($sound.Value.Count-1,[int][Math]::Floor($t/$noteLength))
            $local=$t-$index*$noteLength
            $envelope=[Math]::Sin([Math]::PI*$local/$noteLength) * [Math]::Exp(-8*$local)
            $wave=[Math]::Sin(2*[Math]::PI*$sound.Value[$index]*$local)
            $writer.Write([int16](9000*$envelope*$wave))
        }
    } finally { $writer.Dispose() }
}
