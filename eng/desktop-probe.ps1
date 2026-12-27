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
Invoke-Checked dotnet (@('publish','src/MirrorPulse.App')+$opts+@('-p:WindowsPackageType=None','-p:EnableMsixTooling=true','-p:WindowsAppSDKSelfContained=true','-p:EnableWinAppRunSupport=false','-o',$out))
Invoke-Checked dotnet (@('publish','src/MirrorPulse.Cli')+$opts+@('-o',$out))
Invoke-Checked dotnet (@('publish','src/MirrorPulse.Host')+$opts+@('-p:WindowsPackageType=None','-p:WindowsAppSDKSelfContained=true','-o',"$out\host"))
New-Item -ItemType Directory "$out\Assets" -Force | Out-Null
Copy-Item src/MirrorPulse.App/Assets/* "$out\Assets" -Recurse -Force
foreach($item in 'MirrorPulse.App.exe','mp.exe','host\MirrorPulse.Host.exe','Assets\AppIcon.ico','Microsoft.UI.Xaml.dll','coreclr.dll','host\coreclr.dll'){
    if(!(Test-Path "$out\$item")){throw "Missing $item"}
}
. ./eng/desktop-lifecycle.ps1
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
    Set-Content "$out\revision.txt" '1.0.1'
    Invoke-Checked ./artifacts/wix/wix.exe @('build','-acceptEula','wix7','-arch',$Arch,'artifacts/desktop.wxs','-o','artifacts/desktop.msi')
    Get-FileHash artifacts/desktop.msi | Select-Object -ExpandProperty Hash
    if($Mode -eq 'build'){
        $env:MIRRORPULSE_OFFICIAL_AGGREGATE=(Resolve-Path artifacts/edition-local).Path
        $case=(Get-Content eng/test-suites.json -Raw | ConvertFrom-Json).required.signedWorkers[0]
        if($case -notlike '*SignedLocalReleaseListsHydratesAndUploadsThroughHostAndCfSharp'){throw 'Unexpected suite'}
        Invoke-Checked dotnet @('test','tests/MirrorPulse.Core.Tests','--no-restore','-c','Release','--filter',"FullyQualifiedName=$case",'--logger','trx;LogFileName=worker.trx','--results-directory','artifacts')
        [xml]$report=Get-Content artifacts/worker.trx -Raw
        if($report.TestRun.ResultSummary.Counters.passed -ne '1' -or $report.TestRun.ResultSummary.Counters.total -ne '1'){throw 'Signed x64 Worker missing'}
        return
    }
    (Get-Content artifacts/desktop.wxs -Raw).Replace('Version="1.0.1"','Version="1.0.2"') | Set-Content artifacts/upgraded.wxs
    Set-Content "$out\revision.txt" '1.0.2'
    Invoke-Checked ./artifacts/wix/wix.exe @('build','-acceptEula','wix7','-arch',$Arch,'artifacts/upgraded.wxs','-o','artifacts/upgraded.msi')
    Get-FileHash artifacts/upgraded.msi | Select-Object -ExpandProperty Hash
    if($Mode -eq 'standard'){
        ./eng/desktop-account.ps1
        return
    }
    Invoke-MsiTransaction i desktop '1.0.1'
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
$env:DESKTOP_READBACK='1'
if((Read-Shell read) -ne 'Absent'){throw 'Stale registration'}
$env:DOTNET_MULTILEVEL_LOOKUP='0'
Get-ChildItem $install -Filter *.pri -Recurse | ForEach-Object { Write-Host "PRI $($_.Name) $($_.Length)" }
$start=[Diagnostics.ProcessStartInfo]::new("$install\MirrorPulse.App.exe")
$start.WorkingDirectory=$install
$start.UseShellExecute=$false
$start.RedirectStandardError=$true
$app=[Diagnostics.Process]::Start($start)
$log=$app.StandardError.ReadToEndAsync()
for($i=0; $i -lt 60 -and !$app.HasExited; $i++){
    $app.Refresh()
    if($app.MainWindowHandle -ne [IntPtr]::Zero){break}
    Start-Sleep -Milliseconds 500
}
Write-Host "WinUI window=$($app.MainWindowHandle) exit=$($app.ExitCode)"
Get-Content "$env:TEMP\desktop-probe-startup.txt" -ErrorAction SilentlyContinue
if($app.HasExited){
    Write-Host ($log.GetAwaiter().GetResult() -split '\r?\n' | Select-Object -First 12)
    Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=(Get-Date).AddMinutes(-2);Level=2} -ErrorAction SilentlyContinue |
        Where-Object {$_.Message -like '*MirrorPulse.App*'} | ForEach-Object { ($_.Message -split '\r?\n' | Select-Object -First 14) }
}
try { $info=Invoke-Client @('host','start') } finally { $registered=Read-Shell read; Write-Host "Shell: $registered" }
if($registered -ne 'Present'){throw 'Shell missing'}
$icon=Read-Shell icon
Write-Host "Icon: $icon"
if($icon -ine "$install\Assets\AppIcon.ico,0"){throw 'Wrong icon'}
. ./eng/installed-process-images.ps1
Initialize-InstalledProcessImageReader
function Assert-Unpackaged($Process,$Relative){
    [uint32]$size=0
    $code=[MirrorPulse.InstalledProcessImageNative]::GetPackageFullName($Process.SafeHandle,[ref]$size,$null)
    if($code -ne 15700 -or $Process.Path -ine "$install\$Relative"){throw "Identity mismatch $Relative code=$code"}
    Write-Host "$Relative at installed path, no package ($code)"
}
$owner=Invoke-Client @('--no-start','host','status')
Assert-Unpackaged (Get-Process -Id $owner.processId) 'host\MirrorPulse.Host.exe'
if(!$app.HasExited){Assert-Unpackaged $app 'MirrorPulse.App.exe'}
$app.Refresh()
$launched=$app.MainWindowHandle -ne [IntPtr]::Zero -and !$app.HasExited
if($launched){
    Write-Host "Confirmed WinUI window $($app.MainWindowHandle)"
    $uiRuntime=@($app.Modules | Where-Object ModuleName -in 'coreclr.dll','Microsoft.UI.Xaml.dll','Microsoft.WindowsAppRuntime.dll')
    foreach($module in $uiRuntime){
        if($module.FileName -ine (Join-Path $install $module.ModuleName)){throw 'Wrong runtime source'}
        Write-Host "App-local $($module.ModuleName)"
    }
    if('Microsoft.UI.Xaml.dll' -notin $uiRuntime.ModuleName -or 'coreclr.dll' -notin $uiRuntime.ModuleName){throw 'Runtime proof missing'}
}
. ./eng/desktop-edition.ps1
Start-SecondEdition
. ./eng/desktop-scenario.ps1
Assert-SecondEdition
if(!$navigation){throw 'Explorer navigation missing'}
if(!$launched){throw 'WinUI did not start'}
