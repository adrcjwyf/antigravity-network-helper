param([ValidateSet('Home','VSCode','Desktop','Models')][string]$Target='VSCode')
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'AntigravityLauncher.exe'
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw '请先完整解压安装包，未找到 AntigravityLauncher.exe。'}
[void][Diagnostics.Process]::Start($exe,$Target)
