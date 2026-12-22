function Sync-CockpitBridge {
    param($Status, [int]$ExpectedWorkerId, [string]$Python, [string[]]$AppPaths = @())
    $cfg = Join-Path $env:USERPROFILE '.cockpit_tools\config.json'
    if (!(Test-Path -LiteralPath $cfg -PathType Leaf)) { return }
    $port = [int]$Status.port
    if ($Status.state -ne 'active' -or $Status.worker_pid -ne $ExpectedWorkerId -or $port -lt 1 -or $port -gt 65535) { throw 'Invalid bridge status.' }
    $listener = Get-NetTCPConnection -State Listen -LocalAddress '127.0.0.1' -LocalPort $port -ErrorAction Stop
    if ($listener.OwningProcess -ne $ExpectedWorkerId) { throw 'Bridge listener owner mismatch.' }
    $sync = Join-Path $PSScriptRoot 'sync_cockpit_config.py'
    & $Python $sync $cfg $port check @AppPaths
    if ($LASTEXITCODE -eq 0) { return }
    if ($LASTEXITCODE -ne 3) { throw 'Could not read Cockpit settings.' }
    # Cockpit caches settings. Only close it when a change is actually needed.
    foreach ($app in @(Get-Process -Name cockpit-tools -ErrorAction SilentlyContinue)) {
        if ($app.MainWindowHandle) { [void]$app.CloseMainWindow() }
        if (!$app.WaitForExit(4000)) { $app.Kill(); $app.WaitForExit() }
    }
    if (Get-Process -Name cockpit-tools -ErrorAction SilentlyContinue) { throw 'Exit Cockpit and retry.' }
    & $Python $sync $cfg $port write @AppPaths
    if ($LASTEXITCODE -ne 0) { throw 'Cockpit settings update failed.' }
    Write-Host "Cockpit settings synced to verified bridge port $port. Open Cockpit when needed."
}