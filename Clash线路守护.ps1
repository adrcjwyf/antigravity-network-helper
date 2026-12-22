<#
.SYNOPSIS
安装、查看或移除当前用户的 Clash 线路守护计划任务。
.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Clash线路守护.ps1 Install
.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Clash线路守护.ps1 Status
.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Clash线路守护.ps1 Remove
.NOTES
请先完整解压到长期保留的位置，在该目录打开 PowerShell。Install 是默认动作，重复安装可更新 Python 和脚本路径。
移动目录或迁移电脑后，在新位置重新运行 Install。系统需要已登录当前用户并安装带 pythonw.exe 的 Windows Python 3。
用 Install -PreviewXml 可查看任务定义。任务每三分钟运行一次，也在登录时运行；电脑睡眠期间不会被任务唤醒。
#>
[CmdletBinding()]
param(
    [Parameter(Position=0)]
    [ValidateSet('Install','Remove','Status')]
    [string]$Action = 'Install',
    [switch]$PreviewXml
)

$ErrorActionPreference = 'Stop'
$taskName = 'Antigravity-Clash-Route-Guard'
$taskPath = '\'
$taskSource = 'Antigravity Network Helper / Clash Route Guard'
$currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$guard = Join-Path $PSScriptRoot 'clash_route_guard.py'

function Find-PythonWindowless {
    $bundled = Join-Path $PSScriptRoot 'runtime\pythonw.exe'
    if (Test-Path -LiteralPath $bundled -PathType Leaf) { return $bundled }
    $probe = "import base64,pathlib,sys;print(base64.b64encode(str(pathlib.Path(sys.executable).with_name('pythonw.exe')).encode('utf-8')).decode('ascii') if sys.version_info.major == 3 else '')"
    foreach ($name in 'python.exe','py.exe') {
        foreach ($cmd in @(Get-Command $name -CommandType Application -All -ErrorAction SilentlyContinue)) {
            # Skip the Microsoft Store install prompt; py can locate a Store Python install.
            $aliasPath = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\python.exe'
            if ($cmd.Source -eq $aliasPath) { continue }
            $switches = @('-I','-S','-B','-c',$probe)
            if ($name -eq 'py.exe') { $switches = @('-3') + $switches }
            try {
                $answer = & $cmd.Source @switches 2>$null
                if ($LASTEXITCODE -ne 0 -or !$answer) { continue }
                $exe = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([string]$answer))
                if (([IO.Path]::IsPathRooted($exe)) -and (Test-Path -LiteralPath $exe -PathType Leaf)) {
                    return (Get-Item -LiteralPath $exe).FullName
                }
            } catch { continue }
        }
    }
    throw '找不到可用的 pythonw.exe。请安装 Windows Python 3，并让 python 或 py 命令可用。'
}

function New-GuardTaskXml([string]$pythonw) {
    $cmdText = [Security.SecurityElement]::Escape($pythonw)
    $argsText = [Security.SecurityElement]::Escape(('-B "{0}"' -f $guard))
    $workDir = [Security.SecurityElement]::Escape($PSScriptRoot)
    $firstRun = (Get-Date).AddSeconds(15).ToString("yyyy-MM-dd'T'HH:mm:ss",[Globalization.CultureInfo]::InvariantCulture)
    @"
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>登录后每三分钟检查 Clash 线路。</Description><Source>$taskSource</Source></RegistrationInfo>
  <Triggers>
    <CalendarTrigger>
      <Repetition><Interval>PT3M</Interval><Duration>P1D</Duration><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
      <StartBoundary>$firstRun</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>
    <LogonTrigger><Enabled>true</Enabled><UserId>$currentSid</UserId></LogonTrigger>
  </Triggers>
  <Principals><Principal id="GuardUser"><UserId>$currentSid</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable><Hidden>true</Hidden><WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>
  </Settings>
  <Actions Context="GuardUser">
    <Exec><Command>$cmdText</Command><Arguments>$argsText</Arguments><WorkingDirectory>$workDir</WorkingDirectory></Exec>
  </Actions>
</Task>
"@
}

if ($PreviewXml) {
    if ($Action -ne 'Install') { throw 'PreviewXml 用于 Install。' }
    New-GuardTaskXml (Find-PythonWindowless)
    return
}

$existing = Get-ScheduledTask -TaskPath $taskPath | Where-Object { $_.TaskName -eq $taskName }
if ($existing) {
    $user = $existing.Principal.UserId
    if ($user -notmatch '^S-\d-') {
        $user = ([Security.Principal.NTAccount]::new($user)).Translate([Security.Principal.SecurityIdentifier]).Value
    }
    if ($user -ne $currentSid -or $existing.Source -ne $taskSource) {
        throw "同名任务已存在，所有者或来源不匹配。请在任务计划程序中检查 $taskName。"
    }
}
switch ($Action) {
    'Status' {
        if (!$existing) { Write-Output '当前用户未安装 Clash 线路守护。'; return }
        $info = Get-ScheduledTaskInfo -TaskPath $taskPath -TaskName $taskName
        [pscustomobject]@{Task=$taskName; State=$existing.State; NextRun=$info.NextRunTime; LastRun=$info.LastRunTime; LastResult=$info.LastTaskResult; Python=$existing.Actions.Execute; Arguments=$existing.Actions.Arguments}
    }
    'Remove' {
        if ($existing) { Unregister-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Confirm:$false }
        Write-Output '当前用户的 Clash 线路守护计划任务已移除。'
    }
    'Install' {
        if (!(Test-Path -LiteralPath $guard -PathType Leaf)) { throw "缺少 $guard，请完整解压部署包。" }
        $definition = New-GuardTaskXml (Find-PythonWindowless)
        Register-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Xml $definition -Force | Out-Null
        Write-Output "已安装 $taskName。可运行此脚本的 Status 查看下一次执行时间。"
    }
}
