param([switch]$Child,[string]$ExpectedSid)
$ErrorActionPreference='Stop'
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
    Set-Location $PSScriptRoot
    $install=Join-Path $env:LOCALAPPDATA 'Programs\MirrorPulse'
    . ./desktop-lifecycle.ps1
    Write-Output 'Standard user, new profile'
    Invoke-MsiTransaction i desktop '1.0.1'
    $appPath=Join-Path $install 'MirrorPulse.App.exe'
    $bad=Join-Path $install coreclr.dll
    if(!(Test-Path $appPath)){throw 'Installation path'}
    Rename-Item -LiteralPath $bad -NewName 'coreclr.disabled'
    try {
        $negative=[Diagnostics.Process]::Start($appPath)
        if(!$negative.WaitForExit(20000) -or !$negative.ExitCode){throw 'Missing runtime did not prevent launch'}
        Write-Output "Missing app-local runtime rejected $($negative.ExitCode)"
    } finally {Rename-Item -LiteralPath "$install\coreclr.disabled" -NewName 'coreclr.dll'}
    $app=[Diagnostics.Process]::Start($appPath)
    for($i=0;$i -lt 80;$i++){
        Start-Sleep -Milliseconds 500
        $app.Refresh()
        if($app.HasExited){throw "Window failed $($app.ExitCode)"}
        if($app.MainWindowHandle -ne [IntPtr]::Zero){break}
    }
    if($app.MainWindowHandle -eq [IntPtr]::Zero){
        Get-Content "$env:TEMP\desktop-probe-startup.txt" -ErrorAction SilentlyContinue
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
    $package=Get-ChildItem artifacts -Recurse -Filter *.mpadapter
    $job=Invoke-Client @('adapter','install','--package',$package.FullName,'--wait')
    $folder=New-Item -ItemType Directory "$env:USERPROFILE\Source"
    Set-Content "$folder\test.txt" 'Offline signed Local'
    $null=Invoke-Client @('instance','create','--install-id',$job.resultReference,'--name','Photos','--root','local=Photos','--config',"sourceDirectory=$folder")
    $file="$env:USERPROFILE\MirrorPulse\Photos\test.txt"
    for($i=0;$i -lt 60 -and !(Test-Path $file);$i++){Start-Sleep 1}
    if((Get-FileHash $file).Hash -ne (Get-FileHash "$folder\test.txt").Hash){throw 'Worker read mismatch'}
    Write-Output 'Offline Local hydration verified'
    Stop-Process -InputObject $app
    $null=Invoke-Client @('host','stop')
    if(!$owner.WaitForExit(30000)){throw 'Host still running'}
    Invoke-MsiTransaction i upgraded '1.0.2'
    $null=Invoke-Client @('host','start')
    $summary=(Invoke-Client @('config','--preview-removal')).removalPreview
    $null=Invoke-Client @('--timeout','180','config','--remove-placeholders',$summary.inventorySha256,'--confirm')
    Invoke-MsiTransaction x upgraded ''
    if((Get-FileHash $file).Hash -ne (Get-FileHash "$folder\test.txt").Hash){throw 'Uninstall lost bytes'}
    Write-Output 'Verified standard-user upgrade and removal'
    return
}
if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REF -ne 'refs/heads/codex/desktop-deployment-probe' -or $env:RUNNER_ARCH -ne 'ARM64'){throw 'Disposable ARM64 VM required'}
$test='MpTestUser'
if((Get-LocalUser -Name $test -ErrorAction SilentlyContinue) -or (Test-Path 'C:\Users\MpTestUser')){throw 'Existing user'}
$stage=Join-Path $env:PUBLIC 'DesktopComparison'
$null=New-Item -ItemType Directory "$stage\artifacts"
Copy-Item ./eng/desktop-account.ps1,./eng/desktop-lifecycle.ps1 $stage
Copy-Item artifacts/desktop.msi,artifacts/upgraded.msi,artifacts/edition-local "$stage\artifacts" -Recurse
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
    $runnerProcess=Start-Process -FilePath "$PSHOME\pwsh.exe" -ArgumentList "-NoProfile -NonInteractive -File $stage\desktop-account.ps1 -Child -ExpectedSid $($user.SID.Value)" -WorkingDirectory $stage -Credential $credential -LoadUserProfile -WindowStyle Hidden -RedirectStandardOutput "$env:TEMP\standard-output.txt" -RedirectStandardError "$env:TEMP\standard-errors.txt" -PassThru
    $done=$runnerProcess.WaitForExit(300000)
    Get-Content "$env:TEMP\standard-output.txt"
    if(!$done -or $runnerProcess.ExitCode -ne 0){Get-Content "$env:TEMP\standard-errors.txt" -TotalCount 12;throw 'Standard account test failed'}
} finally {
    foreach($rule in $rules){Remove-NetFirewallRule -Name $rule.Name}
    Remove-LocalUser -SID $user.SID
}
