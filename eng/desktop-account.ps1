param([switch]$Child,[string]$ExpectedSid,
    [string]$Baseline='1.0.0-preview.1',[string]$TargetVersion='1.0.0')
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot desktop-version.ps1)
if ([version](ConvertTo-DesktopMsiVersion $Baseline) -ge [version](ConvertTo-DesktopMsiVersion $TargetVersion)) {
    throw 'Expected a strictly increasing MSI version pair.'
}
if ($Child) {
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    if($identity.User.Value -ne $ExpectedSid -or $identity.Name -notlike '*\MpTestUser'){throw 'Unexpected process owner'}
    if($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
        'S-1-5-32-544' -in $identity.Groups.Value){throw 'Administrative membership not permitted'}
    Write-Output 'Verified disposable account SID and absence of Administrators membership'
    $env:USERNAME='MpTestUser'
    $env:USERPROFILE=[Environment]::GetFolderPath('UserProfile')
    if($env:USERPROFILE -ine 'C:\Users\MpTestUser'){throw 'Unexpected user profile'}
    $env:HOMEPATH='\Users\MpTestUser'
    $env:APPDATA=Join-Path $env:USERPROFILE 'AppData\Roaming'
    $env:LOCALAPPDATA=Join-Path $env:USERPROFILE 'AppData\Local'
    if([Environment]::GetFolderPath('LocalApplicationData') -ine $env:LOCALAPPDATA){throw 'Mismatched known folder'}
    $env:TEMP=$env:TMP=Join-Path $env:LOCALAPPDATA Temp
    New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null
    $env:DOTNET_MULTILEVEL_LOOKUP='0'
    $env:DOTNET_DISABLE_GUI_ERRORS='1'
    $env:DOTNET_ROOT=Join-Path $env:USERPROFILE EmptyRuntime
    $env:RUNNER_TEMP=$env:TEMP
    Set-Location $PSScriptRoot
    $install=Join-Path $env:LOCALAPPDATA 'Programs\MirrorPulse'
    . ./desktop-lifecycle.ps1
    Write-Output 'Standard user, new profile'
    $priorPath=[Environment]::GetEnvironmentVariable('Path','User')
    $machine = Start-Process msiexec.exe -ArgumentList '/i artifacts\desktop.msi ALLUSERS=1 /qn /norestart' -Wait -PassThru
    if (!$machine.ExitCode -or [DesktopMsi]::Version() -or (Test-Path $install)) {
        throw 'The installer accepted a machine-wide override.'
    }
    Write-Host "Machine-wide override refused with exit $($machine.ExitCode)"
    Invoke-MsiTransaction i desktop $Baseline
    $cli = Join-Path $install 'mp.exe'
    $settings = (& $cli --json update status | ConvertFrom-Json).data
    if ($LASTEXITCODE -or !$settings.automatic -or $settings.installed -cne $Baseline -or
        $settings.source -cne 'https://github.com/mirrorpulse/MirrorPulse/releases') { throw 'Incorrect initial release settings.' }
    $manual = (& $cli --json update disable | ConvertFrom-Json).data
    if ($LASTEXITCODE -or $manual.automatic -or $manual.state -cne 'Manual') { throw 'Could not disable automatic checks.' }
    $offline = (& $cli --json update check | ConvertFrom-Json).data
    if ($LASTEXITCODE -ne 1 -or $offline.state -cne 'Offline' -or $offline.releasePage) { throw 'Offline update result was ambiguous.' }
    Write-Host 'Preview version, daily default, persisted opt-out and explicit offline check verified.'
    $appPath=Join-Path $install 'MirrorPulse.App.exe'
    $bad=Join-Path $install coreclr.dll
    if(!(Test-Path $appPath)){throw 'Installation path'}
    Rename-Item -LiteralPath $bad -NewName 'coreclr.disabled'
    try {
        $negative=[Diagnostics.Process]::Start($appPath)
        if(!$negative.WaitForExit(20000) -or !$negative.ExitCode){throw 'Missing runtime did not prevent launch'}
        Write-Output "Missing app-local runtime rejected $($negative.ExitCode)"
    } finally {Rename-Item -LiteralPath "$install\coreclr.disabled" -NewName 'coreclr.dll'}
    $originalPath=$env:Path
    $userPath=[Environment]::GetEnvironmentVariable('Path','User')
    $env:Path=[Environment]::GetEnvironmentVariable('Path','Machine')+';'+$userPath
    $fresh=& "$PSHOME\pwsh.exe" -NoProfile -NonInteractive -Command '(Get-Command mp.exe -CommandType Application).Source'
    if($LASTEXITCODE -or $fresh -ine "$install\mp.exe"){throw 'New terminal did not resolve installed CLI'}
    $env:Path=$originalPath
    $root=Join-Path $env:USERPROFILE '同步 Files'
    $env:MIRRORPULSE_TEST_SHELL_PATH=$root
    $null=& "$install\mp.exe" --json host start --sync-root "$install\host"
    if(!$LASTEXITCODE){throw 'Program directory accepted as sync root'}
    $foreign=Join-Path $PSScriptRoot 'other-owner'
    $acl=Get-Acl -LiteralPath $foreign
    if($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -eq $ExpectedSid){throw 'Expected a different owner'}
    $null=& "$install\mp.exe" --json host start --sync-root $foreign
    if(!$LASTEXITCODE -or $acl.Sddl -cne (Get-Acl -LiteralPath $foreign).Sddl){throw 'Foreign folder accepted or changed'}
    Write-Host 'Rejected a foreign empty directory with its original owner and permissions intact'
    $null=& "$install\mp.exe" --json host start --sync-root $root
    if($LASTEXITCODE){throw 'Selected root failed'}
    $null=& "$install\mp.exe" --json host start --sync-root "$env:USERPROFILE\wrong"
    if(!$LASTEXITCODE){throw 'Bound root silently changed'}
    $app=[Diagnostics.Process]::Start($appPath)
    for($i=0;$i -lt 80;$i++){
        Start-Sleep -Milliseconds 500
        $app.Refresh()
        if($app.HasExited){throw "Window failed $($app.ExitCode)"}
        if($app.MainWindowHandle -ne [IntPtr]::Zero){break}
    }
    if($app.MainWindowHandle -eq [IntPtr]::Zero){
        Get-Content "$env:LOCALAPPDATA\MirrorPulse\diagnostics\desktop-startup-status.txt" -ErrorAction SilentlyContinue
        throw 'No standard-user window'
    }
    Write-Output "Standard user WinUI $($app.MainWindowHandle)"
    function Invoke-Client([string[]]$Arguments){
        $result=& "$install\mp.exe" --json @Arguments 2>&1
        if($LASTEXITCODE){throw "Standard user CLI failed $($Arguments[0]) $LASTEXITCODE"}
        ($result | Out-String | ConvertFrom-Json).data
    }
    $null=Invoke-Client @('host','start')
    $owner=Get-Process -Id (Invoke-Client @('--no-start','host','status')).processId
    foreach($process in $app,$owner){
        $base=Split-Path $process.Path
        if($base -notin $install,"$install\host"){throw 'Unexpected process'}
        $libraries=@($process.Modules | Where-Object ModuleName -in 'coreclr.dll','Microsoft.UI.Xaml.dll','Microsoft.WindowsAppRuntime.dll','hostfxr.dll','hostpolicy.dll')
        if('coreclr.dll' -notin $libraries.ModuleName -or ($process.Id -eq $app.Id -and 'Microsoft.UI.Xaml.dll' -notin $libraries.ModuleName)){throw 'Runtime missing'}
        foreach($dll in $libraries){
            if($dll.FileName -ine "$base\$($dll.ModuleName)"){throw 'System runtime used'}
            Write-Output "$($process.Name) local $($dll.ModuleName)"
        }
    }
    . ./installed-process-images.ps1
    Initialize-InstalledProcessImageReader
    function Assert-Unpackaged($Process,$Relative){
        [uint32]$size=0
        $code=[MirrorPulse.InstalledProcessImageNative]::GetPackageFullName($Process.SafeHandle,[ref]$size,$null)
        if($code -ne 15700 -or $Process.Path -ine "$install\$Relative"){throw "Unexpected $Relative identity"}
        Write-Host "$Relative at installed path, no package ($code)"
    }
    function Read-Shell([string]$Action){
        & dotnet artifacts/probe/MirrorPulse.CfSharp.CrashProbe.dll --edition-shell-registration standard $Action
        if($LASTEXITCODE){throw 'Standard user Shell verification'}
    }
    Assert-Unpackaged $app 'MirrorPulse.App.exe'
    Assert-Unpackaged $owner 'host\MirrorPulse.Host.exe'
    $script:originalIconHash=(Get-FileHash "$install\Assets\AppIcon.ico").Hash
    $Mode='standard'
    $start=[Diagnostics.ProcessStartInfo]::new($appPath)
    $start.WorkingDirectory=$install
    . ./desktop-scenario.ps1
    $updated = Invoke-Client @('update','status')
    if ($updated.automatic -or $updated.installed -cne $TargetVersion -or $updated.state -cne 'Manual') {
        throw 'Upgrade or reinstall reset the update preference.'
    }
    if (!(Invoke-Client @('update','enable')).automatic) { throw 'Could not re-enable daily checks.' }
    Write-Output 'Standard user full data cycle verified'
    return
}
if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REPOSITORY -ine 'mirrorpulse/MirrorPulse' -or $env:RUNNER_ARCH -ne 'ARM64'){throw 'Disposable ARM64 VM required'}
$test='MpTestUser'
if((Get-LocalUser -Name $test -ErrorAction SilentlyContinue) -or (Test-Path 'C:\Users\MpTestUser')){throw 'Existing user'}
$stage=Join-Path $env:PUBLIC 'DesktopComparison'
$null=New-Item -ItemType Directory "$stage\artifacts"
$null=New-Item -ItemType Directory "$stage\other-owner"
Copy-Item ./eng/desktop-failures.ps1,./eng/desktop-version.ps1,./eng/desktop-account.ps1,./eng/desktop-lifecycle.ps1,./eng/desktop-scenario.ps1,./eng/installed-process-images.ps1 $stage
Copy-Item artifacts/desktop.msi,artifacts/upgraded.msi,artifacts/edition-local,artifacts/probe "$stage\artifacts" -Recurse
$password=ConvertTo-SecureString ([guid]::NewGuid().ToString('N')+'!qZ9') -AsPlainText -Force
$user=New-LocalUser -Name $test -Password $password -AccountExpires (Get-Date).AddHours(1)
$rules=@()
try {
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
    foreach($relative in 'MirrorPulse.App.exe','mp.exe','host\MirrorPulse.Host.exe'){
        $file="C:\Users\MpTestUser\AppData\Local\Programs\MirrorPulse\$relative"
        $rules+=New-NetFirewallRule -DisplayName "Offline test $relative" -Direction Outbound -Action Block -Program $file -Profile Any
    }
    if(!(Get-NetFirewallProfile | Where-Object Enabled) -or $rules.Count -ne 3){throw 'Offline isolation unavailable'}
    Write-Host 'Outbound blocked for installed App, CLI and Host'
    $credential=[pscredential]::new("$env:COMPUTERNAME\$test",$password)
    $runnerProcess=Start-Process -FilePath "$PSHOME\pwsh.exe" -ArgumentList "-NoProfile -NonInteractive -File $stage\desktop-account.ps1 -Child -Baseline $Baseline -TargetVersion $TargetVersion -ExpectedSid $($user.SID.Value)" -WorkingDirectory $stage -Credential $credential -LoadUserProfile -WindowStyle Hidden -RedirectStandardOutput "$env:TEMP\standard-output.txt" -RedirectStandardError "$env:TEMP\standard-errors.txt" -PassThru
    $done=$runnerProcess.WaitForExit(480000)
    Get-Content "$env:TEMP\standard-output.txt"
    Get-Content "$env:TEMP\standard-errors.txt" -Tail 15
    if(!$done -or $runnerProcess.ExitCode -ne 0){throw 'Standard account test failed'}
    if ((Test-Path 'HKCU:\Software\MirrorPulse\Editions\standard\Install') -or
        (Test-Path "$env:LOCALAPPDATA\Programs\MirrorPulse\mp.exe")) {
        throw 'The other Windows account inherited the installation.'
    }
} finally {
    foreach($rule in $rules){Remove-NetFirewallRule -Name $rule.Name}
    Remove-LocalUser -SID $user.SID
}
