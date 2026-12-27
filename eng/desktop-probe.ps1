param([string]$Arch,[string]$Mode)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {throw 'Disposable runner required'}
function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if($LASTEXITCODE){throw "$Program failed with $LASTEXITCODE"}
}
$rid="win-$Arch"
$out=Join-Path $env:RUNNER_TEMP 'desktop'
$install=Join-Path $env:LOCALAPPDATA 'Programs\MirrorPulse'
$root=Join-Path $env:USERPROFILE MirrorPulse
if((Test-Path $install) -or (Test-Path $root)){throw 'Unexpected previous installation'}
Write-Host "OS=$([Environment]::OSVersion.Version) Arch=$Arch mode=$Mode"
Invoke-Checked dotnet @('restore','MirrorPulse.sln','--locked-mode')
Invoke-Checked dotnet @('build','tests/MirrorPulse.CfSharp.CrashProbe','-c','Release','--no-restore','-o','artifacts/probe')
$opts=@('-c','Release','--no-restore','-r',$rid,'--self-contained','true')
Invoke-Checked dotnet (@('publish','src/MirrorPulse.App')+$opts+@('-p:WindowsPackageType=None','-p:EnableMsixTooling=false','-p:WindowsAppSDKSelfContained=true','-p:EnableWinAppRunSupport=false','-o',$out))
Invoke-Checked dotnet (@('publish','src/MirrorPulse.Cli')+$opts+@('-o',$out))
Invoke-Checked dotnet (@('publish','src/MirrorPulse.Host')+$opts+@('-o',"$out\host"))
foreach($item in 'MirrorPulse.App.exe','mp.exe','host\MirrorPulse.Host.exe','Assets\AppIcon.ico','Microsoft.UI.Xaml.dll','coreclr.dll','host\coreclr.dll'){
    if(!(Test-Path "$out\$item")){throw "Missing $item"}
}
if($Mode -ne 'folder'){
    Invoke-Checked dotnet @('tool','install','wix','--version','7.0.1','--tool-path','artifacts/wix')
    @"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
  <Package Name="MirrorPulse Desktop Test" Manufacturer="MirrorPulse" Version="1.0.1" Scope="perUser" UpgradeCode="502C1511-C744-4EE7-909C-AE530EA88C78">
    <MediaTemplate EmbedCab="yes" />
    <StandardDirectory Id="LocalAppDataFolder">
      <Directory Id="ProgramsDir" Name="Programs">
        <Directory Id="INSTALLFOLDER" Name="MirrorPulse" />
      </Directory>
    </StandardDirectory>
    <Feature Id="Desktop">
      <Files Directory="INSTALLFOLDER" Include="$out\**" />
    </Feature>
  </Package>
</Wix>
"@ | Set-Content artifacts/desktop.wxs
    Invoke-Checked ./artifacts/wix/wix.exe @('build','-acceptEula','wix7','-arch',$Arch,'artifacts/desktop.wxs','-o','artifacts/desktop.msi')
    Get-FileHash artifacts/desktop.msi | Select-Object -ExpandProperty Hash
    if($Mode -eq 'build'){return}
    $p=Start-Process msiexec.exe -ArgumentList '/i artifacts\desktop.msi /qn /norestart /L*v artifacts\setup.log' -Wait -PassThru
    if($p.ExitCode){Get-Content artifacts/setup.log -Tail 15;throw "msi=$($p.ExitCode)"}
}else{
    New-Item -ItemType Directory -Path $install -Force | Out-Null
    Copy-Item "$out\*" $install -Recurse
}
$probe='artifacts/probe/MirrorPulse.CfSharp.CrashProbe.dll'
function Read-Shell([string]$Action){
    Invoke-Checked dotnet @($probe,'--edition-shell-registration','standard',$Action)
}
function Invoke-Client([string[]]$Arguments){
    $result=& "$install\mp.exe" --json @Arguments 2>&1
    if($LASTEXITCODE){throw "CLI $($Arguments[0]) failed: $result"}
    ($result | Out-String | ConvertFrom-Json).data
}
if((Read-Shell read) -ne 'Absent'){throw 'Stale registration'}
$env:DOTNET_MULTILEVEL_LOOKUP='0'
$app=Start-Process "$install\MirrorPulse.App.exe" -PassThru
for($i=0; $i -lt 60 -and !$app.HasExited; $i++){
    $app.Refresh()
    if($app.MainWindowHandle){break}
    Start-Sleep -Milliseconds 500
}
Write-Host "WinUI window=$($app.MainWindowHandle) exit=$($app.ExitCode)"
$info=Invoke-Client @('host','start')
Write-Host "Shell: $(Read-Shell read)"
Write-Host "Icon: $(Read-Shell icon)"
$package=@(Get-ChildItem artifacts/edition-local -Recurse -Filter *.mpadapter)
if($package.Count -ne 1){throw 'Expected signed Local'}
$job=Invoke-Client @('adapter','install','--package',$package[0].FullName,'--wait')
$source=New-Item -ItemType Directory "$env:RUNNER_TEMP\remote"
Set-Content "$source\sample.txt" 'synchronization'
$instance=Invoke-Client @('instance','create','--install-id',$job.resultReference,'--name','Photos','--root','local=Photos','--config',"sourceDirectory=$source")
for($i=0;$i -lt 60 -and !(Test-Path "$root\Photos\sample.txt");$i++){Start-Sleep 1}
if((Get-FileHash "$root\Photos\sample.txt").Hash -ne (Get-FileHash "$source\sample.txt").Hash){throw 'Bytes changed'}
if(!$app.MainWindowHandle -or $app.HasExited){throw 'WinUI did not start'}
Write-Host 'Local hydration verified'
