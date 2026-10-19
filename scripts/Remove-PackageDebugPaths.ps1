[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Path)
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $workspaceRoot 'artifacts')) + [IO.Path]::DirectorySeparatorChar
$assemblyPath = [IO.Path]::GetFullPath($Path)
if (!$assemblyPath.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($assemblyPath) -ne 'Assembly-CSharp.dll') { throw 'Only staged Home assemblies may be processed.' }
[byte[]]$assemblyBytes = [IO.File]::ReadAllBytes($assemblyPath)
function Read-UInt16([int]$Offset) {
    if ($Offset -lt 0 -or $Offset + 2 -gt $assemblyBytes.Length) { throw 'Invalid PE offset.' }
    return [BitConverter]::ToUInt16($assemblyBytes, $Offset)
}
function Read-UInt32([int]$Offset) {
    if ($Offset -lt 0 -or $Offset + 4 -gt $assemblyBytes.Length) { throw 'Invalid PE offset.' }
    return [BitConverter]::ToUInt32($assemblyBytes, $Offset)
}
if ((Read-UInt16 0) -ne 0x5A4D) { throw 'Expected a PE image.' }
$peOffset = [int](Read-UInt32 0x3C)
if ((Read-UInt32 $peOffset) -ne 0x00004550) { throw 'Invalid PE signature.' }
$sectionCount = Read-UInt16 ($peOffset + 6)
$optionalOffset = $peOffset + 24
$optionalSize = Read-UInt16 ($peOffset + 20)
$sectionOffset = $optionalOffset + $optionalSize
$magic = Read-UInt16 $optionalOffset
if ($magic -eq 0x10B) { $directoryOffset = $optionalOffset + 96 }
elseif ($magic -eq 0x20B) { $directoryOffset = $optionalOffset + 112 }
else { throw 'Unsupported PE optional header.' }
if ((Read-UInt32 ($directoryOffset - 4)) -lt 15 -or $directoryOffset + 120 -gt $sectionOffset) { throw 'Missing PE data directories.' }
if ((Read-UInt32 ($directoryOffset + 32)) -ne 0 -or (Read-UInt32 ($directoryOffset + 36)) -ne 0) { throw 'Signed images must not be edited.' }
if ((Read-UInt32 ($optionalOffset + 64)) -ne 0) { throw 'Images with a PE checksum require a separate signing workflow.' }
function Get-RawOffset([long]$Rva, [long]$Size) {
    for ($index = 0; $index -lt $sectionCount; $index++) {
        $header = $sectionOffset + 40 * $index
        $address = Read-UInt32 ($header + 12)
        $rawSize = Read-UInt32 ($header + 16)
        $rawPointer = Read-UInt32 ($header + 20)
        if ($Rva -ge $address -and $Rva + $Size -le [long]$address + $rawSize) {
            $offset = [long]$rawPointer + $Rva - $address
            if ($offset + $Size -gt $assemblyBytes.Length) { throw 'PE section exceeds file size.' }
            return [int]$offset
        }
    }
    throw 'PE directory is not contained in a file section.'
}
$cliOffset = Get-RawOffset (Read-UInt32 ($directoryOffset + 112)) 40
if (((Read-UInt32 ($cliOffset + 16)) -band 8) -ne 0 -or (Read-UInt32 ($cliOffset + 36)) -ne 0) { throw 'Strong-named assemblies must not be edited.' }
$debugSize = Read-UInt32 ($directoryOffset + 52)
if ($debugSize -eq 0) { return }
if ($debugSize % 28 -ne 0) { throw 'Invalid debug directory size.' }
$debugOffset = Get-RawOffset (Read-UInt32 ($directoryOffset + 48)) $debugSize
$updatedCount = 0
# PE debug directory layout: https://learn.microsoft.com/windows/win32/debug/pe-format
# Retain the CodeView signature, GUID, age and allocation; change only the PDB path to its basename.
for ($entry = $debugOffset; $entry -lt $debugOffset + $debugSize; $entry += 28) {
    if ((Read-UInt32 ($entry + 12)) -ne 2) { continue }
    $size = Read-UInt32 ($entry + 16)
    $pointer = Read-UInt32 ($entry + 24)
    if ($size -le 24 -or [long]$pointer + $size -gt $assemblyBytes.Length -or (Read-UInt32 $pointer) -ne 0x53445352) { throw 'Unsupported CodeView record.' }
    $pathOffset = [int]$pointer + 24
    $pathSize = [int]$size - 24
    $terminator = [Array]::IndexOf($assemblyBytes, [byte]0, $pathOffset, $pathSize)
    if ($terminator -lt 0) { throw 'Unterminated CodeView path.' }
    $oldPath = [Text.Encoding]::UTF8.GetString($assemblyBytes, $pathOffset, $terminator - $pathOffset)
    $fileName = [IO.Path]::GetFileName($oldPath.Replace('/', '\'))
    if (!$fileName.EndsWith('.pdb', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected debug document type.' }
    if ($oldPath -eq $fileName) { continue }
    $replacement = [Text.Encoding]::UTF8.GetBytes($fileName)
    if ($replacement.Length -ge $pathSize) { throw 'Debug filename exceeds its allocation.' }
    [Array]::Clear($assemblyBytes, $pathOffset, $pathSize)
    [Array]::Copy($replacement, 0, $assemblyBytes, $pathOffset, $replacement.Length)
    $updatedCount++
}
if ($updatedCount -gt 0) { [IO.File]::WriteAllBytes($assemblyPath, $assemblyBytes) }
Write-Output "Sanitized $updatedCount staged CodeView path(s)."
