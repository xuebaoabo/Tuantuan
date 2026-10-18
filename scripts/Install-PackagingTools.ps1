[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$toolDirectory = Join-Path $workspaceRoot 'artifacts\tools\inno-6.7.3'
if (Test-Path -LiteralPath (Join-Path $toolDirectory 'ISCC.exe')) { Write-Output $toolDirectory; return }
$downloadPath = Join-Path $workspaceRoot 'artifacts\tools\innosetup-6.7.3.exe'
New-Item -ItemType Directory -Path (Split-Path -Parent $downloadPath) -Force | Out-Null
Invoke-WebRequest -Uri 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe' -OutFile $downloadPath
$signature = Get-AuthenticodeSignature -LiteralPath $downloadPath
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Pyrsys B\.V\.(,|$)') { throw 'Inno Setup 下载文件的发布者签名验证失败，未执行。' }
# Official portable mode only extracts the build tool into this repository.
$process = Start-Process -FilePath $downloadPath -ArgumentList @('/PORTABLE=1', '/CURRENTUSER', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', '/TASKS=""', ('/DIR="' + $toolDirectory + '"')) -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode -ne 0) { throw "打包工具安装失败：$($process.ExitCode)" }
Write-Output $toolDirectory
