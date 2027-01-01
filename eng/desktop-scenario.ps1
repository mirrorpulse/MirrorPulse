$package=@(Get-ChildItem artifacts/edition-local -Recurse -Filter *.mpadapter)
if($package.Count -ne 1){throw 'Expected signed Local'}
Write-Host "Signed Local SHA256=$((Get-FileHash $package[0].FullName).Hash)"
$job=Invoke-Client @('adapter','install','--package',$package[0].FullName,'--wait')
$source=New-Item -ItemType Directory "$env:RUNNER_TEMP\remote"
Set-Content "$source\sample.txt" 'synchronization'
$instance=Invoke-Client @('instance','create','--install-id',$job.resultReference,'--name','Photos','--root','local=Photos','--config',"sourceDirectory=$source")
for($i=0;$i -lt 60 -and !(Test-Path "$root\Photos\sample.txt");$i++){Start-Sleep 1}
if((Get-FileHash "$root\Photos\sample.txt").Hash -ne (Get-FileHash "$source\sample.txt").Hash){throw 'Bytes changed'}
Write-Host 'Local hydration verified'
function Wait-Until([string]$Name,[scriptblock]$Condition){
    $until=[DateTime]::UtcNow.AddSeconds(65)
    do{
        if(& $Condition){Write-Host "Verified $Name";return}
        Start-Sleep -Milliseconds 500
    }while([DateTime]::UtcNow -lt $until)
    throw "Timeout: $Name"
}
function Assert-Content([string]$Local,[string]$Remote,[string]$Digest){
    if((Get-FileHash -LiteralPath $Local).Hash -cne $Digest -or (Get-FileHash -LiteralPath $Remote).Hash -cne $Digest){throw 'File mismatch'}
}
function Get-Sample { Invoke-Client @('--no-start','namespace','member','inspect','Photos/sample.txt') }
function Assert-Root {
    if((Read-Shell read) -ne 'Present' -or (Read-Shell icon) -ine "$install\Assets\AppIcon.ico,0"){throw 'Registration changed'}
}
$source2=New-Item -ItemType Directory "$env:RUNNER_TEMP\second"
Set-Content "$source2\sample.txt" 'other deployment'
$instance2=Invoke-Client @('instance','create','--install-id',$job.resultReference,'--name','Archive','--root','local=Archive','--config',"sourceDirectory=$source2")
$localFile="$root\Photos\sample.txt"
$otherFile="$root\Archive\sample.txt"
$original=(Get-FileHash "$source\sample.txt").Hash
$other=(Get-FileHash "$source2\sample.txt").Hash
Wait-Until 'two signed Local workers' {
    $state=Invoke-Client @('--no-start','status')
    @($state.instances | Where-Object workerConnected).Count -eq 2 -and (Test-Path $otherFile)
}
Assert-Content $otherFile "$source2\sample.txt" $other
Wait-Until 'clean pending uploads' { (Invoke-Client @('--no-start','status')).pendingUploads -eq 0 }
function Test-Availability {
foreach($action in 'free-space','pin'){
    $change=Invoke-Client @('--no-start','sync',$action,'--path','Photos/sample.txt','--wait','--operation-id',[guid]::NewGuid().ToString('D'))
    $member=Get-Sample
    Write-Host "$action $($change.state) $($member.contentAvailability) $($member.pinState) attributes=$((Get-Item $localFile).Attributes)"
    if($change.state -ne 'completed'){throw $action}
    if($action -eq 'free-space' -and ($member.contentAvailability -ne 'OnlineOnly' -or $member.pinState -ne 'Unpinned')){throw 'Eviction'}
    if($action -eq 'pin' -and ($member.contentAvailability -ne 'FullyAvailable' -or $member.pinState -ne 'Pinned')){throw 'Pin'}
}
Assert-Content $localFile "$source\sample.txt" $original
}
Test-Availability
$member=Get-Sample
if(!$member.memberId){throw 'Missing member identity'}
Write-Host "Local and source verified SHA256=$original second=$other"
Assert-Root
$old=(Invoke-Client @('--no-start','host','status')).processId
$null=Invoke-Client @('--no-start','host','stop')
Wait-Until 'original Host stopped before editing' { !(Get-Process -Id $old -ErrorAction SilentlyContinue) }
[IO.File]::AppendAllText($localFile,' offline before startup')
$loose=Join-Path "$root\Photos" 'unregistered.txt'
[IO.File]::WriteAllText($loose,'local only')
# Preserve the same access rights but make the test file explicitly
# permissioned. Ordinary inherited offline files should now upload.
$acl=Get-Acl -LiteralPath $loose
$acl.SetAccessRuleProtection($true,$true)
Set-Acl -LiteralPath $loose -AclObject $acl
$protectedAcl=(Get-Acl -LiteralPath $loose).Sddl
$ordinary=Join-Path "$root\Photos" 'offline-new.txt'
[IO.File]::WriteAllText($ordinary,'ordinary offline creation')
$ordinaryHash=(Get-FileHash $ordinary).Hash
$looseHash=(Get-FileHash $loose).Hash
$offlineHash=(Get-FileHash $localFile).Hash
if($original -eq $offlineHash -or (Get-FileHash "$source\sample.txt").Hash -ne $original){throw 'Invalid offline edit fixture'}
$null=Invoke-Client @('host','start')
Wait-Until 'retained edit synchronized after Host shutdown' {
    (Test-Path "$source\offline-new.txt") -and (Get-FileHash "$source\offline-new.txt").Hash -eq $ordinaryHash -and
        (Get-FileHash "$source\sample.txt").Hash -eq $offlineHash -and (Invoke-Client @('--no-start','status')).pendingUploads -eq 0
}
Assert-Content $ordinary "$source\offline-new.txt" $ordinaryHash
if((Get-Acl -LiteralPath $loose).Sddl -cne $protectedAcl){throw 'Offline file permissions changed'}
$reviews=(Invoke-Client @('--no-start','sync','blocked','--limit','100')).items
if(@($reviews | Where-Object { $_.relativePath -eq 'Photos/unregistered.txt' -and $_.reason -eq 'NamespaceIdentityReviewRequired' }).Count -ne 1 -or
    (Test-Path "$source\unregistered.txt") -or (Get-FileHash $loose).Hash -ne $looseHash){throw 'Unregistered file was not isolated'}
Assert-Content $otherFile "$source2\sample.txt" $other
Write-Host 'Unregistered offline file retained for review without blocking registered files'
Move-Item -LiteralPath $loose -Destination "$env:RUNNER_TEMP\unregistered.txt" -ErrorAction Stop
# sync blocked exposes outstanding reviews only. The catalog test separately
# verifies the durable removal disposition and replay after a lost acknowledgement.
Wait-Until 'unregistered review settled without a pending upload or remote delete' {
    $pending=Invoke-Client @('--no-start','sync','blocked','--limit','100')
    $null -ne $pending.items -and $pending.total -eq 0 -and @($pending.items).Count -eq 0 -and
        (Invoke-Client @('--no-start','status')).pendingUploads -eq 0 -and !(Test-Path "$source\unregistered.txt")
}
if((Get-FileHash "$env:RUNNER_TEMP\unregistered.txt").Hash -ne $looseHash){throw 'Moved file changed'}
$original=$offlineHash
$new=(Invoke-Client @('--no-start','host','status')).processId
if(!$new -or $old -eq $new){throw 'Host did not restart'}
Assert-Root
Assert-Content $localFile "$source\sample.txt" $original
if($Mode -in 'msi','standard'){Assert-Upgrade}
Wait-Until 'ready for explicit removal' {
    $summary=(Invoke-Client @('--no-start','config','--preview-removal')).removalPreview
    $summary.inventorySha256 -and !$summary.unsynced
}
$preview=(Invoke-Client @('--no-start','config','--preview-removal')).removalPreview
$detach=Invoke-Client @('--timeout','180','--no-start','config','--remove-placeholders',$preview.inventorySha256,'--confirm')
if($detach.removalState -ne 'Disconnected' -or (Read-Shell read) -ne 'Absent'){throw 'Incomplete removal'}
Assert-Content $localFile "$source\sample.txt" $original
Assert-Content $otherFile "$source2\sample.txt" $other
Write-Host 'Explicit unregister preserved local files and both sources'
if($Mode -in 'msi','standard'){Assert-Reinstall}
$null=Invoke-Client @('--timeout','180','config','--remount','--confirm')
Assert-Root
Assert-Content $localFile "$source\sample.txt" $original
if($Mode -in 'msi','standard'){
    $resumed=Invoke-Client @('--timeout','120','host','start')
    if($resumed.processId -le 0 -or $resumed.state -notin 'Running','Degraded'){throw 'Remount did not resume Host'}
    Assert-Unpackaged (Get-Process -Id $resumed.processId) 'host\MirrorPulse.Host.exe'
    Wait-Until 'both deployments after reinstall' {
        @((Invoke-Client @('--no-start','status')).instances | Where-Object workerConnected).Count -eq 2
    }
    if((Get-Sample).memberId -ne $member.memberId){throw 'Remount changed retained member'}
    Test-Availability
    $again=[Diagnostics.Process]::Start($start)
    Wait-Until 'reinstalled WinUI' {
        $again.Refresh()
        if($again.HasExited){throw 'Reinstalled window exited'}
        $again.MainWindowHandle -ne [IntPtr]::Zero
    }
    Assert-Unpackaged $again 'MirrorPulse.App.exe'
    Assert-Root
}
$null=Invoke-Client @('instance','disable','--instance-id',$instance.createdInstanceId)
Wait-Until 'disconnected instance' {
    $row=(Invoke-Client @('--no-start','status')).instances | Where-Object instanceId -eq $instance.createdInstanceId
    $row -and !$row.enabled -and !$row.workerConnected
}
Assert-Content $localFile "$source\sample.txt" $original
[IO.File]::WriteAllText($localFile,'local change')
Wait-Until 'offline edit queued' { (Invoke-Client @('--no-start','status')).pendingUploads -gt 0 }
if((Get-FileHash "$source\sample.txt").Hash -ne $original){throw 'Offline change leaked'}
[IO.File]::WriteAllText("$source\sample.txt",'remote change')
$null=Invoke-Client @('instance','enable','--instance-id',$instance.createdInstanceId)
Wait-Until 'source revision conflict' {
    $items=(Invoke-Client @('--no-start','conflict','list')).items
    @($items | Where-Object { $_.instanceId -eq $instance.createdInstanceId -and $_.reason -eq 'StaleRemoteRevision' -and $_.localRevision -and $_.remoteRevision }).Count -gt 0
}
if([IO.File]::ReadAllText($localFile) -cne 'local change' -or [IO.File]::ReadAllText("$source\sample.txt") -cne 'remote change'){throw 'Lost a conflicting version'}
Assert-Content $otherFile "$source2\sample.txt" $other
Write-Host 'Conflict preserved both versions and independent deployment'
