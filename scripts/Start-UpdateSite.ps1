[CmdletBinding()]
param(
    [ValidateRange(1, 65535)][int]$Port = 18765,
    [switch]$Lan
)
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET SDK is required to run the update site from source.' }
$listenAddress = '127.0.0.1'
if ($Lan) { $listenAddress = '0.0.0.0' }
& dotnet run --project (Join-Path $workspaceRoot 'src\Tuantuan.UpdateSite\Tuantuan.UpdateSite.csproj') --launch-profile Tuantuan.UpdateSite -- --urls "http://${listenAddress}:$Port"
if ($LASTEXITCODE -ne 0) { throw "Update site exited with code $LASTEXITCODE." }
