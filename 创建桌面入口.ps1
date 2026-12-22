param([string]$DesktopDirectory=[Environment]::GetFolderPath('Desktop'))
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'AntigravityLauncher.exe'
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw '未找到 AntigravityLauncher.exe，请完整解压后再试。'}
$shell=New-Object -ComObject WScript.Shell
foreach($pair in @(@('Antigravity 启动器','Home'),@('VS Code（Antigravity代理）','VSCode'),@('Antigravity（代理辅助）','Desktop'),@('Antigravity连接检查','Models'))){
    $file=Join-Path $DesktopDirectory ($pair[0]+'.lnk')
    $link=$shell.CreateShortcut($file)
    if((Test-Path -LiteralPath $file) -and $link.TargetPath -ne $exe -and !$link.Arguments.Contains((Join-Path $PSScriptRoot '桌面启动入口.ps1'))){
        Write-Warning ('已保留其他安装位置的快捷方式 '+$file)
        continue
    }
    $link.TargetPath=$exe
    $link.Arguments=$pair[1]
    $link.WorkingDirectory=$PSScriptRoot
    $link.Description='启动 Antigravity 或 VS Code，核验 IPv4 出口并管理重启'
    $link.IconLocation=$exe+',0'
    $link.WindowStyle=1
    $link.Save()
}
