[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('arm64','x64')][string]$Architecture,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Version,
    [string[]]$BuildProperties = @(),
    [switch]$AcceptWix7
)
$ErrorActionPreference = 'Stop'
if (!$AcceptWix7) { throw 'Review the WiX v7 license before building. Use -AcceptWix7 only if accepted.' }
. (Join-Path $PSScriptRoot desktop-version.ps1)
$release = $Version
$msiVersion = ConvertTo-DesktopMsiVersion $release
$Architecture = $Architecture.ToLowerInvariant()
$nativeMachine = if ($Architecture -eq 'arm64') { 'ARM64' } else { 'AMD64' }
$destination = [IO.Path]::GetFullPath($Destination)
$payload = Join-Path $destination payload
if (Test-Path $payload) { throw 'Use a fresh staging directory for each edition and version.' }
New-Item -ItemType Directory $payload | Out-Null
function Invoke-DesktopBuild([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments | Out-Host
    if ($LASTEXITCODE) { throw "$Program exited with $LASTEXITCODE." }
}
$fields = 'MirrorPulseEditionId,MirrorPulseEditionName,MirrorPulseEditionCommand,MirrorPulseEditionProviderId,MirrorPulseEditionPublisherName'
$values = dotnet msbuild src/MirrorPulse.App "-getProperty:$fields" @BuildProperties
if ($LASTEXITCODE) { throw 'Cannot resolve the edition profile.' }
$profile = ($values | Out-String | ConvertFrom-Json).Properties
$id = $profile.MirrorPulseEditionId
$name = $profile.MirrorPulseEditionName
$command = $profile.MirrorPulseEditionCommand
$provider = [guid]$profile.MirrorPulseEditionProviderId
$publisher = $profile.MirrorPulseEditionPublisherName
if ($id -ceq 'standard') { $publisher = 'MirrorPulse Team' }
if (!$publisher -or !$name -or $name.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
    $name -match '[\[\]$]' -or $publisher -match '[\[\]$]' -or $provider -eq [guid]::Empty -or
    ($id -ceq 'standard') -ne ($provider -eq [guid]'d194eacd-c38c-49df-a238-49871f9c8d1b')) {
    throw 'Invalid desktop identity, publisher or display name.'
}
$prefix = if ($id -ceq 'standard') { 'MirrorPulse' } else { "MirrorPulse.$id" }
$options = @('-c','Release','-r',"win-$Architecture",'--self-contained','true','--no-restore',"-p:Version=$release","-p:FileVersion=$msiVersion.0") + $BuildProperties
foreach ($project in 'App','Cli','Host') {
    $target = if ($project -eq 'Host') { Join-Path $payload host } else { $payload }
    Invoke-DesktopBuild dotnet (@('publish',"src/MirrorPulse.$project",'-o',$target) + $options)
}
foreach ($file in 'MirrorPulse.App.exe','MirrorPulse.App.pri',"$command.exe",'host\MirrorPulse.Host.exe',
    'Assets\AppIcon.ico','Microsoft.UI.Xaml.dll','coreclr.dll','host\coreclr.dll','ThirdParty\LICENSE','ThirdParty\NOTICE') {
    if (!(Test-Path (Join-Path $payload $file) -PathType Leaf)) { throw "Missing desktop payload $file." }
}
# Unpackaged XAML lookup must work without the embedded PRI fallback.
foreach ($view in Get-ChildItem src/MirrorPulse.App -File -Filter '*.xaml') {
    $binary = Get-Item -LiteralPath (Join-Path $payload ($view.BaseName + '.xbf'))
    if (!$binary.Length) { throw "Empty compiled view $($view.Name)." }
}
if ((Get-ChildItem $payload -Recurse).Name -match '^(draft|AGENTS\.md|ROADMAP\d*\.md|.*\.pfx|AppxManifest\.xml)$') {
    throw 'Unexpected desktop payload.'
}
$entry = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$payload\MirrorPulse.App.dll")).EntryPoint
if ($entry.GetCustomAttributesData().AttributeType.FullName -notcontains 'System.STAThreadAttribute') {
    throw 'The WinUI entry point must carry STAThread.'
}
$tools = Join-Path $PSScriptRoot '../artifacts/wix-7.0.1'
$wix = Join-Path $tools wix.exe
if (!(Test-Path $wix)) {
    Invoke-DesktopBuild dotnet @('tool','install','wix','--version','7.0.1','--tool-path',$tools)
}
$msi = Join-Path $destination "$prefix-$release-$Architecture.msi"
Invoke-DesktopBuild $wix @('build','-acceptEula','wix7','-arch',$Architecture,
    '-d',"Payload=$payload",'-d',"Provider=$provider",'-d',"Edition=$id",'-d',"Prefix=$prefix",
    '-d',"Publisher=$publisher",'-d',"Name=$name",'-d',"Version=$msiVersion",'-d',"NativeMachine=$nativeMachine",
    (Join-Path $PSScriptRoot desktop.wxs),'-o',$msi)
Get-Item -LiteralPath $msi
