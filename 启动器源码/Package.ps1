param([Parameter(Mandatory=$true)][string]$PythonArchive,[string]$Destination='',[string]$LauncherPath='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing,System.IO.Compression,System.IO.Compression.FileSystem
$root=Split-Path -Parent $PSScriptRoot
if(!$Destination){$Destination=Split-Path -Parent $root}
if((Get-FileHash -LiteralPath $PythonArchive -Algorithm SHA256).Hash -ne '4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3'){throw 'Use official python-3.12.10-embed-amd64.zip'}
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$stage=Join-Path $env:TEMP ('AgRelease-'+[guid]::NewGuid().ToString('N'))
$bundle=Join-Path $stage 'Antigravity网络辅助'
$payload=Join-Path $stage 'payload.zip'
$icon=Join-Path $stage 'Launcher.ico'
$installer=Join-Path $stage 'AntigravityLauncher-Setup.exe'
$archive=Join-Path $stage 'Antigravity网络辅助.zip'
$names=@('AntigravityLauncher.exe','使用说明.txt','创建桌面入口.ps1','桌面启动入口.ps1','Application-Lifetime.ps1','google_ipv6_proxy.py','ipv4_proxy.py','ipv4_worker.py','auto_proxy.py','Start-Antigravity-IPv4.ps1','Start-Antigravity-Proxied.ps1','selected-node.cjs','Sync-CockpitBridge.ps1','sync_cockpit_config.py','clash_route_guard.py','Clash线路守护.ps1')
[void][IO.Directory]::CreateDirectory($bundle)
try{
    foreach($name in $names){
        $item=Join-Path $root $name
        if($name -eq 'AntigravityLauncher.exe' -and $LauncherPath){$item=$LauncherPath}
        if($name -notlike '*.exe' -and (Select-String -LiteralPath $item -Pattern '[a-z]:\\Users\\[^\\\s]+\\|gh[pousr]_|github_pat_|BEGIN [A-Z ]*PRIVATE KEY' -Quiet)){throw ('Private data: '+$name)}
        Copy-Item -LiteralPath $item -Destination $bundle
    }
    [IO.File]::WriteAllText((Join-Path $bundle 'ipv4-policy.json'),'{"expected_ipv4":null}')
    $runtime=Join-Path $bundle 'runtime'
    [IO.Compression.ZipFile]::ExtractToDirectory($PythonArchive,$runtime)
    [IO.File]::WriteAllLines((Join-Path $runtime 'python312._pth'),[string[]]@('python312.zip','.','..'),[Text.Encoding]::ASCII)
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$payload,[IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$archive,[IO.Compression.CompressionLevel]::Optimal,$true,[Text.Encoding]::UTF8)
    $ico=[Drawing.Icon]::ExtractAssociatedIcon((Join-Path $bundle 'AntigravityLauncher.exe'))
    $file=[IO.File]::Create($icon)
    try{$ico.Save($file)}finally{$file.Dispose();$ico.Dispose()}
    & $compiler /nologo /target:winexe /optimize+ /codepage:65001 /utf8output /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Core.dll /r:Microsoft.CSharp.dll "/resource:$payload,payload.zip" "/win32icon:$icon" "/out:$installer" (Join-Path $PSScriptRoot 'Setup.cs')
    if($LASTEXITCODE){throw 'Setup compilation failed'}
    foreach($path in @($installer,$archive)){Copy-Item -LiteralPath $path -Destination $Destination -Force -PassThru | Select-Object FullName,Length}
}finally{
    $absolute=[IO.Path]::GetFullPath($stage)
    if($absolute -eq $stage -and [IO.Path]::GetDirectoryName($absolute) -eq [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') -and [IO.Path]::GetFileName($absolute) -match '^AgRelease-[a-f0-9]{32}$'){
        Remove-Item -LiteralPath $absolute -Recurse -Force
    }
}
