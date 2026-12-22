param([string]$Destination=(Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path $framework 'csc.exe'
$refs=@('System.dll','System.Core.dll','System.Drawing.dll','System.Xaml.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','System.Management.dll','System.Xml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll') | ForEach-Object { '/r:'+(Join-Path $framework $_) }
Push-Location $PSScriptRoot
try{
    $temp=Join-Path $env:TEMP ('AgBuild-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($temp)
    $icon=Join-Path $temp 'Launcher.ico'
    $tool=Join-Path $temp 'MakeIcon.exe'
    & $compiler /nologo /utf8output /codepage:65001 @refs "/out:$tool" Artwork.cs MakeIcon.cs
    if($LASTEXITCODE){throw 'Icon tool compilation failed'}
    & $tool $icon
    if($LASTEXITCODE){throw 'Icon creation failed'}
    $output=Join-Path $Destination 'AntigravityLauncher.exe'
    & $compiler /nologo /codepage:65001 /utf8output /optimize+ /target:winexe /platform:anycpu /resource:Main.xaml,Main.xaml "/win32icon:$icon" "/out:$output" @refs Artwork.cs Bridge.cs Launcher.cs
    if($LASTEXITCODE){throw 'Compilation failed'}
    Get-Item -LiteralPath $output | Select-Object FullName,Length
} finally {
    Pop-Location
    foreach($f in @($icon,$tool)){if($f -and (Test-Path -LiteralPath $f)){Remove-Item -LiteralPath $f}}
    if($temp -and (Test-Path -LiteralPath $temp) -and !(Get-ChildItem -Force -LiteralPath $temp)){[IO.Directory]::Delete($temp)}
}
