# Actual signed-Worker conflict choices use only public CLI commands and a stopped-Host test oracle.
function Get-CliCoalescingSeedBytes {
    return ,([Text.Encoding]::UTF8.GetBytes('signed coalescing original accepted bytes'))
}

function Invoke-CliCoalescingContentConflict {
    param(
        [Parameter(Mandatory)][scriptblock]$InvokeCli,
        [Parameter(Mandatory)][scriptblock]$WaitHostStopped,
        [Parameter(Mandatory)][scriptblock]$ReadStoppedAudit,
        [Parameter(Mandatory)][scriptblock]$ReadStoppedEdit,
        [Parameter(Mandatory)][scriptblock]$InspectOnlineSeed,
        [Parameter(Mandatory)][scriptblock]$ResolveChoice,
        [Parameter(Mandatory)][scriptblock]$RecordControlledMove,
        [ValidateSet('KeepBoth','KeepRemote','KeepLocal','Retry','DeleteLocal','DeleteRemote', IgnoreCase = $false)][string]$Action = 'KeepBoth',
        [switch]$ArchiveLocal,
        [switch]$ControlledCreate,
        [switch]$EmptyCreate,
        [switch]$MovedFile,
        [switch]$MoveOnly,
        [string]$OriginOutageMarker,
        [Parameter(Mandatory)][string]$InstanceId,
        [Parameter(Mandatory)][string]$MappedRoot,
        [Parameter(Mandatory)][string]$SourceRoot,
        [Parameter(Mandatory)][string]$EvidencePath
    )
    if($ControlledCreate -and $Action -cne 'KeepRemote'){throw 'The controlled-Create fixture requires KeepRemote.'}
    if($EmptyCreate -and -not $ControlledCreate){throw 'Empty creation requires its controlled-Create fixture.'}
    $moving=$MovedFile -or $MoveOnly
    if($moving -and ($Action -cne 'KeepRemote' -or $ControlledCreate -or $EmptyCreate -or ($MovedFile -and $MoveOnly))){
        throw 'The moved-file fixture requires its independent KeepRemote choice.'
    }
    $expectedEffect=if($moving){'MoveAndUpdateFile'}elseif($ControlledCreate){'CreateFile'}else{'UpdateFile'}
    $originals=Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))) 'coalescing.originals'
    New-Item -ItemType Directory -Path $originals -Force|Out-Null
    function Invoke-CoalescingCli([string]$Name,[string[]]$Arguments) {
        $result=& $InvokeCli $Arguments
        if($result.kind -cne 'result'){throw 'The signed coalescing fixture requires an original result envelope.'}
        $result|ConvertTo-Json -Depth 12|Set-Content -LiteralPath (Join-Path $originals ($Name+'.json')) -Encoding utf8
        $result.data
    }
    function Read-CoalescingEdit([string]$Name,[bool]$Intermediate=$false) {
        $observation=& $ReadStoppedEdit $Intermediate
        Assert-CliCoalescingEditSnapshot $observation
        $observation|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals ($Name+'.json')) -Encoding utf8
        return $observation
    }
    function Confirm-CoalescingDisabled([string]$Name) {
        $status=Invoke-CoalescingCli $Name @('--json','--developer-mode','status')
        $instance=@($status.instances|Where-Object instanceId -CEQ $InstanceId)
        if($instance.Count -ne 1 -or $instance[0].enabled -ne $false -or $instance[0].workerConnected -ne $false){
            throw 'The local operations require the retained disabled instance without a connected Worker.'
        }
        return $status
    }
    function Assert-CoalescingHash([string]$Path,[string]$Expected,[bool]$Refresh) {
        $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
        do {
            if($Refresh){& $InvokeCli @('--json','--developer-mode','sync','refresh')|Out-Null}
            try{if((Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-FileHash -LiteralPath $Path).Hash -ceq $Expected){return}}
            catch [IO.IOException]{if($_.Exception.HResult -notin @(-2147024864,-2147024863)){throw}}
            Start-Sleep -Milliseconds 100
        }while([DateTimeOffset]::UtcNow -lt $deadline)
        throw 'The real signed coalescing fixture did not observe the expected complete bytes within30s.'
    }
    function Write-CoalescingEdit([byte[]]$Bytes) {
        if($Action -cne 'KeepRemote'){
            [IO.File]::WriteAllBytes($local,$Bytes)
            return
        }
        $stream=[IO.File]::Open($local,[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::Read)
        try{
            $stream.Write($Bytes,0,$Bytes.Length)
            $stream.SetLength($Bytes.Length)
            $stream.Flush($true)
        }finally{$stream.Dispose()}
    }
    function Assert-KeepRemoteResident($Observation,[string]$ExpectedIdentity) {
        if($Action -ceq 'KeepRemote' -and (-not $Observation.nativeInspected -or
            $Observation.native.isPlaceholder -ne $true -or $Observation.native.contentAvailability -cne 'FullyAvailable' -or
            $Observation.nativeIdentitySha256 -cnotmatch '^[0-9A-F]{64}$' -or
            ($ExpectedIdentity -and $Observation.nativeIdentitySha256 -cne $ExpectedIdentity))){
            throw 'The signed KeepRemote fixture requires the same fully resident native placeholder throughout its original local edits.'
        }
    }
    function Import-CoalescingFile([string]$Phase,[string]$ParentId,[string]$Operation,[byte[]]$Bytes) {
        $inputPath=Join-Path ([IO.Path]::GetDirectoryName($SourceRoot)) ($Phase+'-input.bin')
        [IO.File]::WriteAllBytes($inputPath,$Bytes)
        Invoke-CoalescingCli "prepare-$Phase" @('--json','--developer-mode','namespace','member','prepare-import',
            $ParentId,'cli-roundtrip.txt',$inputPath,'--operation-id',$Operation)|Out-Null
        $created=Invoke-CoalescingCli "execute-$Phase" @('--json','--developer-mode','namespace','member','import',$Operation)
        if($created.operationId -cne $Operation){throw 'The actual public import lost its original operation.'}
    }
    function Invoke-ControlledFixtureMove([string]$Suffix,[string]$Operation,[string]$From,[string]$Name,$Member,$Parent) {
        Invoke-CoalescingCli "prepare-local-move$Suffix" @('--json','--developer-mode','namespace','member','prepare-move',
            ([string]$Member.memberId),([string]$Parent.memberId),$Name,'--operation-id',$Operation)|Out-Null
        $moved=Invoke-CoalescingCli "execute-local-move$Suffix" @('--json','--developer-mode','namespace','member','move',$Operation)
        $current=Invoke-CoalescingCli "inspect-local-move$Suffix" @('--json','--developer-mode','namespace','member','inspect',
            ([IO.Path]::GetFileName($MappedRoot)+'/'+$Name))
        if($moved.operationId -cne $Operation -or $moved.currentNameCommitted -ne $true -or $moved.isDirectory -ne $false -or
            $current.memberId -cne $Member.memberId -or [string]::IsNullOrEmpty($Member.nativeItemId) -or
            $current.nativeItemId -cne $Member.nativeItemId -or $current.rootId -cne $Member.rootId -or
            (Test-Path -LiteralPath $From) -or (Test-Path -LiteralPath (Join-Path $SourceRoot $Name))){
            throw 'The public controlled Move lost its original member or native identity, or changed the disabled source.'
        }
        Assert-CoalescingHash (Join-Path $MappedRoot $Name) $seedHash $false
        Assert-CoalescingHash $source $seedHash $false
    }
    function Get-MoveOnlyJournal($Snapshot) {
        Assert-KeepRemoteResident $Snapshot $onlineSeedIdentity
        $target=@($Snapshot.journal|Where-Object associatedWithTarget)
        if(-not $Snapshot.targetItemId -or $Snapshot.targetItemIsTombstone -or
            @($target|Where-Object {$_.kind -cnotin @('Move','ContentUpdate','MetadataUpdate')}).Count -ne 0){
            throw 'The pure rename fixture observed an unexpected replacement or deletion.'
        }
        $target|Where-Object kind -CNE 'MetadataUpdate'|Sort-Object sequence
    }
    function Assert-BackendMoveTargetsAbsent {
        if($MoveOnly -and ((Test-Path -LiteralPath (Join-Path $SourceRoot $intermediateName)) -or
            (Test-Path -LiteralPath (Join-Path $SourceRoot $finalName)))){
            throw 'The rejected remote Move unexpectedly changed a backend destination.'
        }
    }
    function Wait-CoalescingEdit([string]$Phase,$Before,[DateTimeOffset]$WrittenAt,[byte[]]$Bytes,[long]$Baseline,[guid[]]$Required=@()) {
        $state=@{lastStatus=$null}
        $completed=Wait-CliCoalescingEditWitness -Before $Before -WrittenAt $WrittenAt -LocalPath $local -ExpectedContent $Bytes `
            -Deadline ([DateTimeOffset]::UtcNow.AddSeconds(30)) -RequiredOriginalIds $Required -ReadStoppedSnapshot {
                param($attempt)
                $state.lastStatus=Invoke-CoalescingCli ($Phase+'-edit-attempt-'+$attempt+'-status') @('--json','--developer-mode','status')
                $stop=if($attempt -eq 1){'stop-after-'+$Phase+'-edit'}else{'stop-after-'+$Phase+'-edit-attempt-'+$attempt}
                Invoke-CoalescingCli $stop @('--json','--developer-mode','host','stop')|Out-Null
                & $WaitHostStopped
                $snapshot=Read-CoalescingEdit ($Phase+'-edit-attempt-'+$attempt+'-originals')
                Assert-KeepRemoteResident $snapshot $editBaseline.nativeIdentitySha256
                $snapshot
            } -ResumeHost {
                param($attempt)
                Invoke-CoalescingCli ('resume-'+$Phase+'-edit-after-attempt-'+$attempt) @('--json','--developer-mode','host','start')|Out-Null
            }
        $state.lastStatus|ConvertTo-Json -Depth 12|Set-Content -LiteralPath (Join-Path $originals ($Phase+'-edit-status.json')) -Encoding utf8
        @{schemaVersion=1;writtenAt=$WrittenAt.ToString('o');expectedSha256=$completed.witness.localSha256;
            actualSha256=(Get-FileHash -LiteralPath $local).Hash;length=(Get-Item -LiteralPath $local).Length;
            baselinePendingUploads=$Baseline;observedPendingUploads=$state.lastStatus.pendingUploads}|
            ConvertTo-Json|Set-Content -LiteralPath (Join-Path $originals ($Phase+'-edit-bytes.json')) -Encoding utf8
        $completed.snapshot|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals ($Phase+'-edit-originals.json')) -Encoding utf8
        $completed.witness|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals ($Phase+'-edit-witness.json')) -Encoding utf8
        @{schemaVersion=1;attempts=$completed.attempts;elapsedMilliseconds=$completed.elapsedMilliseconds;
            maximumWaitSeconds=$completed.maximumWaitSeconds;globalPendingCountUsedAsProof=$false}|
            ConvertTo-Json|Set-Content -LiteralPath (Join-Path $originals ($Phase+'-edit-observation.json')) -Encoding utf8
        $completed
    }
    $source=Join-Path $SourceRoot 'cli-roundtrip.txt';$local=Join-Path $MappedRoot 'cli-roundtrip.txt'
    $finalName=if($moving){'cli-roundtrip-moved.txt'}else{'cli-roundtrip.txt'}
    $intermediateName='cli-roundtrip-intermediate.txt'
    $seed=Get-CliCoalescingSeedBytes
    if($EmptyCreate){$seed=[byte[]]::new(0)}
    $first=[Text.Encoding]::UTF8.GetBytes('signed coalescing first local edit')
    $latest=[Text.Encoding]::UTF8.GetBytes('signed coalescing final local bytes retained by KeepBoth')
    $remote=[Text.Encoding]::UTF8.GetBytes('signed coalescing independently selected remote version')
    $seedHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($seed))
    if($MoveOnly){
        $seed=[Text.Encoding]::UTF8.GetBytes('signed pure rename accepted local version')
        $seedHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($seed))
    }
    $latestHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($latest))
    if($MoveOnly){$latestHash=$seedHash}
    $remoteHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($remote))
    $onlineSeedIdentity=''
    if($ControlledCreate -or $MoveOnly){
        if((Test-Path -LiteralPath $local) -or (Test-Path -LiteralPath $source)){
            throw 'The controlled creation requires the original absence of both destinations.'
        }
    }
    if($MoveOnly){
        # The real first upload establishes the accepted bytes before either rename.
        $seedParent=Invoke-CoalescingCli 'seed-parent' @('--json','--developer-mode','namespace','member','inspect',
            ([IO.Path]::GetFileName($MappedRoot)),'--directory')
        Import-CoalescingFile 'seed' ([string]$seedParent.memberId) ([guid]::NewGuid().ToString('D')) $seed
    }
    if(-not $ControlledCreate -and $Action -ceq 'KeepRemote'){
        Assert-CoalescingHash $source $seedHash $false
        Assert-CoalescingHash $local $seedHash (-not $MoveOnly)
    }
    if($MoveOnly){
        $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
        do {
            $seedStatus=& $InvokeCli @('--json','--developer-mode','status')
            if($seedStatus.kind -ceq 'result' -and $seedStatus.data.pendingUploads -eq 0){break}
            Start-Sleep -Milliseconds 100
        }while([DateTimeOffset]::UtcNow -lt $deadline)
        if($seedStatus.kind -cne 'result' -or $seedStatus.data.pendingUploads -ne 0){
            throw 'The actual seed upload did not settle before disabling the adapter.'
        }
    }
    if(-not $ControlledCreate -and $Action -ceq 'KeepRemote'){
        $onlineSeed=& $InspectOnlineSeed
        $onlineSeed|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals 'keep-remote-seed-online.json') -Encoding utf8
        Assert-KeepRemoteResident $onlineSeed ''
        if($MoveOnly -and $onlineSeed.native.synchronizationState -cne 'InSync'){
            throw 'The uploaded seed must retain an in-sync native placeholder before the two renames.'
        }
        $onlineSeedIdentity=$onlineSeed.nativeIdentitySha256
    }elseif(-not $ControlledCreate){
        [IO.File]::WriteAllBytes($source,$seed)
        Assert-CoalescingHash $local $seedHash $true
    }
    $seedWriteTime = if ($Action -ceq 'Retry') { [IO.File]::GetLastWriteTimeUtc($source) }
    Invoke-CoalescingCli 'disable' @('--json','--developer-mode','instance','disable','--instance-id',$InstanceId)|Out-Null
    Invoke-CoalescingCli 'disabled-restart' @('--json','--developer-mode','host','restart')|Out-Null
    $disabled=Invoke-CoalescingCli 'disabled-status' @('--json','--developer-mode','status')
    $entry=@($disabled.instances|Where-Object instanceId -CEQ $InstanceId)
    if($entry.Count -ne 1 -or $entry[0].enabled -ne $false){throw 'The real instance must be disabled before edits.'}
    $baseline=[long]$disabled.pendingUploads
    $importOperation=$null
    $moveOperation=$null
    $intermediateOperation=[guid]::Empty
    $moveOnlyOriginals=@()
    $firstWitness=$null;$secondWitness=$null
    if($moving){
        $parent=Invoke-CoalescingCli 'move-parent' @('--json','--developer-mode','namespace','member','inspect',([IO.Path]::GetFileName($MappedRoot)),'--directory')
        $original=Invoke-CoalescingCli 'move-original' @('--json','--developer-mode','namespace','member','inspect',([IO.Path]::GetFileName($MappedRoot)+'/cli-roundtrip.txt'))
        $moveOperation=[guid]::NewGuid().ToString('D')
        if($MoveOnly){$intermediateOperation=[guid]::NewGuid()}
        & $RecordControlledMove $moveOperation $intermediateOperation
        if($MoveOnly){
            Confirm-CoalescingDisabled 'before-intermediate-move-status'|Out-Null
            $intermediateStartedAt=[DateTimeOffset]::UtcNow
            Invoke-ControlledFixtureMove '-intermediate' ($intermediateOperation.ToString('D')) $local $intermediateName $original $parent
            Invoke-CoalescingCli 'stop-after-intermediate-move' @('--json','--developer-mode','host','stop')|Out-Null
            & $WaitHostStopped
            $firstMoveSnapshot=Read-CoalescingEdit 'intermediate-move-originals' $true
            $firstOriginals=@(Get-MoveOnlyJournal $firstMoveSnapshot)
            $firstMoves=@($firstOriginals|Where-Object kind -CEQ 'Move')
            if($firstMoves.Count -ne 1 -or (ConvertTo-CliCoalescingEditTimestamp $firstMoves[0].createdAt) -lt $intermediateStartedAt){
                throw 'The first controlled rename requires exactly one fresh pending SDK Move.'
            }
            Invoke-CoalescingCli 'start-before-final-move' @('--json','--developer-mode','host','start')|Out-Null
            Confirm-CoalescingDisabled 'before-final-move-status'|Out-Null
            $local=Join-Path $MappedRoot $intermediateName
        }
        $finalMoveStartedAt=[DateTimeOffset]::UtcNow
        Invoke-ControlledFixtureMove '' $moveOperation $local $finalName $original $parent
        $local=Join-Path $MappedRoot $finalName
        Assert-BackendMoveTargetsAbsent
        if($MoveOnly){
            Invoke-CoalescingCli 'stop-after-final-move' @('--json','--developer-mode','host','stop')|Out-Null
            & $WaitHostStopped
            $lastMoveSnapshot=Read-CoalescingEdit 'final-move-originals'
            $lastOriginals=@(Get-MoveOnlyJournal $lastMoveSnapshot)
            $moves=@($lastOriginals|Where-Object kind -CEQ 'Move')
            if($moves.Count -ne 2 -or $lastMoveSnapshot.targetItemId -cne $firstMoveSnapshot.targetItemId -or
                $moves[0].operationId -cne $firstMoves[0].operationId -or $moves[0].sequence -ne $firstMoves[0].sequence -or
                $moves[0].payloadSha256 -cne $firstMoves[0].payloadSha256 -or $moves[0].createdAt -cne $firstMoves[0].createdAt -or
                $moves[1].sequence -le $firstMoveSnapshot.throughSequence -or
                (ConvertTo-CliCoalescingEditTimestamp $moves[1].createdAt) -lt $finalMoveStartedAt){
                throw 'Both ordered SDK Move rows must retain the same original item and first operation.'
            }
            foreach($row in $firstOriginals){
                $retained=@($lastOriginals|Where-Object operationId -CEQ $row.operationId)
                if($retained.Count -ne 1 -or $retained[0].kind -cne $row.kind -or $retained[0].sequence -ne $row.sequence -or
                    $retained[0].payloadSha256 -cne $row.payloadSha256 -or $retained[0].createdAt -cne $row.createdAt){
                    throw 'The second rename changed a pending original from the first rename.'
                }
            }
            $moveOnlyOriginals=@($lastOriginals.operationId)
            $moveOnlyMoveIds=@($moves.operationId)
            if($lastOriginals.Count -eq 2){$expectedEffect='MoveFile'}
        }
    }
    if($ControlledCreate){
        # Public creation/import runs through the default Host while its instance
        # stays disabled. No test code manufactures a journal original.
        $parent=Invoke-CoalescingCli 'create-parent' @('--json','--developer-mode','namespace','member','inspect',([IO.Path]::GetFileName($MappedRoot)),'--directory')
        $importOperation=[guid]::NewGuid().ToString('D')
        if($EmptyCreate){
            $created=Invoke-CoalescingCli 'execute-create' @('--json','--developer-mode','namespace','member','create',([string]$parent.memberId),'cli-roundtrip.txt','--operation-id',$importOperation)
            if($created.operationId -cne $importOperation){throw 'The actual public creation lost its original operation.'}
        }else{
            Import-CoalescingFile 'create' ([string]$parent.memberId) $importOperation $seed
        }
        Assert-CoalescingHash $local $seedHash $false
        if(Test-Path -LiteralPath $source){throw 'The disabled controlled Create touched the backend.'}
        Confirm-CoalescingDisabled 'after-create-status'|Out-Null
    }
    if(-not $MoveOnly){
        Invoke-CoalescingCli 'stop-before-edit-baseline' @('--json','--developer-mode','host','stop')|Out-Null
        & $WaitHostStopped
        $editBaseline=Read-CoalescingEdit 'edit-baseline'
        Assert-KeepRemoteResident $editBaseline $onlineSeedIdentity
        Invoke-CoalescingCli 'start-before-first-edit' @('--json','--developer-mode','host','start')|Out-Null
        $baseline=[long](Confirm-CoalescingDisabled 'before-first-edit-status').pendingUploads
        $firstWrittenAt=[DateTimeOffset]::UtcNow
        Write-CoalescingEdit $first
        $firstObserved=Wait-CoalescingEdit 'first' $editBaseline $firstWrittenAt $first $baseline
        $firstOriginals=$firstObserved.snapshot;$firstWitness=$firstObserved.witness
        Invoke-CoalescingCli 'start-before-second-edit' @('--json','--developer-mode','host','start')|Out-Null
        $firstCount=[long](Confirm-CoalescingDisabled 'before-second-edit-status').pendingUploads
        $secondWrittenAt=[DateTimeOffset]::UtcNow
        Write-CoalescingEdit $latest
        $secondObserved=Wait-CoalescingEdit 'second' $firstOriginals $secondWrittenAt $latest $firstCount $firstWitness.originalOperationIds
        $secondOriginals=$secondObserved.snapshot;$secondWitness=$secondObserved.witness
    }
    # Reading the last edit stopped the Host. Let its disabled startup scan
    # settle before changing the backend and enabling dispatch. Otherwise the
    # scan can observe an enabled route before the Worker is connected.
    $queued=Confirm-CoalescingDisabled 'queued-status'
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
    $quiet=[Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 200
        $current=Confirm-CoalescingDisabled 'pre-enable-status'
        if($current.pendingUploads -ne $queued.pendingUploads -or $current.pendingUploads -lt 1){
            $quiet.Restart()
        }
        $queued=$current
        if($quiet.ElapsedMilliseconds -ge 1500){break}
    }while([DateTimeOffset]::UtcNow -lt $deadline)
    if($quiet.ElapsedMilliseconds -lt 1500 -or $queued.pendingUploads -lt 1){
        throw 'The disabled Host did not retain a stable pending queue before re-enabling dispatch.'
    }
    [IO.File]::WriteAllBytes($source,$remote)
    Invoke-CoalescingCli 'enable' @('--json','--developer-mode','instance','enable','--instance-id',$InstanceId)|Out-Null
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30);$conflict=$null
    do {
        $listed=& $InvokeCli @('--json','--developer-mode','conflict','list')
        $selected=@($listed.data.items|Where-Object {$_.instanceId -ceq $InstanceId -and $_.relativePath.Replace('\','/').EndsWith('/'+$finalName,[StringComparison]::Ordinal)})
        if($selected.Count -gt 0){
            $conflict=$selected[0]
            if(($ControlledCreate -or -not [string]::IsNullOrEmpty($conflict.localRevision)) -and -not [string]::IsNullOrEmpty($conflict.remoteRevision)){break}
        }
        Start-Sleep -Milliseconds 100
    }while([DateTimeOffset]::UtcNow -lt $deadline)
    if($null -eq $conflict -or $conflict.source -cne 'Upload' -or $conflict.reason -cne 'StaleRemoteRevision'){
        throw 'The signed Worker did not expose the expected real conditional journal conflict.'
    }
    # Restart after the Worker rejection is durable. Interrupting a dispatched
    # Move before its receipt tests ambiguous execution, not conflict recovery.
    Invoke-CoalescingCli 'enabled-restart' @('--json','--developer-mode','host','restart')|Out-Null
    $reopened=Invoke-CoalescingCli 'conflicts-before-choice' @('--json','--developer-mode','conflict','list')
    $recovered=@($reopened.items|Where-Object {$_.conflictId -ceq $conflict.conflictId -and $_.instanceId -ceq $InstanceId})
    if($recovered.Count -ne 1 -or $recovered[0].source -cne 'Upload' -or
        $recovered[0].reason -cne $conflict.reason -or $recovered[0].relativePath -cne $conflict.relativePath -or
        $recovered[0].localRevision -cne $conflict.localRevision -or $recovered[0].remoteRevision -cne $conflict.remoteRevision){
        throw 'The enabled Host restart did not retain the exact rejected upload conflict.'
    }
    Invoke-CoalescingCli 'stop-before-choice' @('--json','--developer-mode','host','stop')|Out-Null
    & $WaitHostStopped
    $pending=& $ReadStoppedAudit $false
    $pending|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals 'pending-before-choice.json') -Encoding utf8
    if($MovedFile -and (@($pending.pendingMoveOriginalOperationIds).Count -lt 1 -or
        @($pending.pendingMoveOriginalOperationIds|Where-Object {$_ -cnotin $pending.originalOperationIds}).Count)){
        throw 'The actual moved-file conflict must retain its original SDK Move in the complete group.'
    }
    if($MoveOnly -and (($moveOnlyOriginals -join ',') -cne (@($pending.originalOperationIds) -join ',') -or
        ($moveOnlyMoveIds -join ',') -cne (@($pending.pendingMoveOriginalOperationIds) -join ','))){
        throw 'The rejected move-only program must retain the exact observed originals, including both SDK Move rows.'
    }
    $editOriginals=if(-not $MoveOnly){@($firstWitness.originalOperationIds)+@($secondWitness.originalOperationIds)}
    foreach($id in $editOriginals){
        if($id -cnotin @($pending.originalOperationIds)){throw 'The retained conflict group lost an actual first or second edit original.'}
    }
    if($pending.rawEffect -cne $expectedEffect -or $pending.originalCount -lt 2 -or
        $pending.pendingOriginalCount -ne $pending.originalCount -or $pending.originalExpectedRevisionPresent -ne (-not $ControlledCreate) -or
        $pending.originalEffectState -cne 'Conflict'){
        throw 'The stopped pre-choice oracle did not retain every actual original under its exact rejected effect.'
    }
    if(((-not $ControlledCreate) -and [string]::IsNullOrEmpty($conflict.localRevision)) -or [string]::IsNullOrEmpty($conflict.remoteRevision)){
        throw "The actual conflict did not expose the selected revisions required for $Action."
    }
    $observation=$pending.selectedRemoteObservation
    if($MoveOnly){
        $expectedRevisionHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($conflict.localRevision)))
        if($pending.moveOnlyExpectedRevisionSha256 -cne $expectedRevisionHash -or $conflict.localRevision -ceq $conflict.remoteRevision -or
            (@($pending.originalExecutionStepKinds) -join ',') -cne 'Move' -or
            ($expectedEffect -ceq 'MoveAndUpdateFile' -and
                (-not $pending.unchangedContentAcceptanceOperationId -or $pending.unchangedContentSha256 -cne $seedHash))){
            throw 'The pure rename conflict lost its original revision, single Move effect or accepted byte proof.'
        }
    }
    if($null -ne $observation){
        $selectedRevisionHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($conflict.remoteRevision)))
        $requestRevisionHash=if($ControlledCreate){$null}else{[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($conflict.localRevision)))}
        if($observation.version -ne 1 -or $observation.rejectedEffectId -cne $pending.rejectedEffectId -or
            $null -ne $observation.previousObservationId -or $null -ne $observation.refreshCommandId -or
            $observation.originalErrorActualRevisionPresent -ne $false -or $null -ne $observation.originalErrorActualRevisionSha256 -or
            $observation.selectedRemoteRevisionSha256 -cne $selectedRevisionHash -or
            $observation.originalRequestExpectedRevisionSha256 -cne $requestRevisionHash -or
            @($observation.originalOperationIds).Count -ne $pending.originalCount -or
            @(Compare-Object @($observation.originalOperationIds) @($pending.originalOperationIds) -CaseSensitive).Count -ne 0 -or
            @($observation.selectedConflictIds).Count -ne $pending.originalCount -or
            @($observation.selectedConflictIds|Where-Object {$_ -ceq $conflict.conflictId}).Count -ne 1){
            throw 'The selected current version did not retain its separate observation and exact original error/group provenance.'
        }
    }
    Invoke-CoalescingCli 'restart-before-choice' @('--json','--developer-mode','host','start')|Out-Null
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
    do {
        $status=& $InvokeCli @('--json','--developer-mode','status')
        $connected=@($status.data.instances|Where-Object {$_.instanceId -ceq $InstanceId -and $_.workerConnected -eq $true})
        if($connected.Count -eq 1){break}
        Start-Sleep -Milliseconds 100
    }while([DateTimeOffset]::UtcNow -lt $deadline)
    if($connected.Count -ne 1){throw 'The actual Worker did not reconnect for the retained conflict choice.'}
    $retained=Invoke-CoalescingCli 'conflicts-after-restart' @('--json','--developer-mode','conflict','list')
    if(@($retained.items|Where-Object conflictId -CEQ $conflict.conflictId).Count -ne 1){throw 'The original selected conflict did not survive the real Host restart.'}
    if($Action -ceq 'KeepLocal'){
        $retry=& $ResolveChoice $conflict.conflictId 'Retry'
        $retryId=$retry.data.conflictCommand.commandId
        $deadline=[DateTimeOffset]::UtcNow.AddSeconds(45)
        $nextChoice=$null
        do {
            $state=& $InvokeCli @('--json','--developer-mode','--no-start','operation','get','--operation-id',$retryId)
            if($state.data.state -ceq 'resolved'){throw 'Retry accepted an unexpected newer remote revision.'}
            if($state.data.state -ceq 'superseded'){
                $latestPage=& $InvokeCli @('--json','--developer-mode','conflict','list')
                $nextChoice=@($latestPage.data.items|Where-Object {
                    $_.instanceId -ceq $InstanceId -and $_.relativePath -ceq $conflict.relativePath -and
                    $_.conflictId -cne $conflict.conflictId -and $_.remoteRevision -ceq $conflict.remoteRevision
                })|Select-Object -First 1
                if($null -ne $nextChoice){break}
            }
            Start-Sleep -Milliseconds 300
        }while([DateTimeOffset]::UtcNow -lt $deadline)
        if($null -eq $nextChoice){throw 'The rejected original retry did not retain its next conflict epoch.'}
        Assert-CoalescingHash $source $remoteHash $false
        Assert-CoalescingHash $local $latestHash $false
        $state|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals 'rejected-retry.json') -Encoding utf8
        $conflict=$nextChoice
    }
    function Assert-RejectedChoice([string]$Snapshot,[string]$Reason) {
        $attempt=[guid]::NewGuid().ToString('D')
        $response=& $InvokeCli @('--json','--developer-mode','--no-start','conflict','resolve',
            '--conflict-id',$conflict.conflictId,'--action',$requested,'--operation-id',$attempt,
            '--snapshot',$Snapshot,'--confirm') 7
        $refusal=$response.data.conflictCommand
        if($response.kind -cne 'result' -or $refusal.commandId -cne $attempt -or
            $refusal.conflictId -cne $conflict.conflictId -or $refusal.state -cne 'failed' -or $refusal.errorCode -cne $Reason){
            throw "The signed CLI did not reject the independent choice with $Reason."
        }
        $refusal|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals "$Reason.json") -Encoding utf8
    }
    $requested=$Action
    $preservation=@()
    if($ArchiveLocal -or $Action -ceq 'KeepBoth'){
        if($ArchiveLocal -and $Action -cne 'KeepRemote'){throw 'A local archive requires the protected remote winner fixture.'}
        $requested='KeepBoth'
        $side=if($ArchiveLocal){'Local'}else{'Remote'}
        $saved=Join-Path (Split-Path -Parent $env:MIRRORPULSE_DATA_ROOT) 'preserved.bin'
        $preservation=@('--preserved-side',$side,'--preserved-path',$saved)
    }
    if($requested -cin @('DeleteLocal','DeleteRemote')){
        $detail=(& $InvokeCli @('--json','--developer-mode','--no-start','conflict','show','--conflict-id',$conflict.conflictId)).data
        if($detail.conflictId -cne $conflict.conflictId -or $detail.instanceId -cne $InstanceId -or
            $detail.relativePath -cne $conflict.relativePath -or $detail.snapshot -cnotmatch '^[0-9A-F]{64}$' -or
            $detail.snapshot -cne $conflict.snapshot -or $requested -cnotin $detail.actions){
            throw 'The original conflict no longer authorizes this deletion.'
        }
        $changed=if($detail.snapshot[0] -ceq '0'){'1'}else{'0'}
        Assert-RejectedChoice ($changed+$detail.snapshot.Substring(1)) 'ConflictSnapshotChanged'
        Assert-CoalescingHash $source $remoteHash $false
        Assert-CoalescingHash $local $latestHash $false
        $preservation=@('--snapshot',$detail.snapshot,'--confirm')
    }
    if ($Action -ceq 'Retry') {
        # Restore the original revision in place. The signed Local Worker includes
        # native file identity, byte length, write time and content in that revision.
        Assert-CoalescingHash $source $remoteHash $false
        $stream = [IO.File]::Open($source, 'Open', 'Write', 'Read')
        try {
            $stream.SetLength($seed.Length)
            $stream.Write($seed, 0, $seed.Length)
            $stream.Flush($true)
        } finally { $stream.Dispose() }
        [IO.File]::SetLastWriteTimeUtc($source, $seedWriteTime)
        Assert-CoalescingHash $source $seedHash $false
    }
    if ($OriginOutageMarker) { [IO.File]::WriteAllText($OriginOutageMarker, 'fixture outage') }
    $choice=& $ResolveChoice $conflict.conflictId $requested $preservation
    $choiceFile=if($Action -ceq 'KeepRemote'){'keep-remote.json'}elseif($Action -ceq 'KeepBoth'){'keep-both.json'}else{$Action+'.json'}
    $choice|ConvertTo-Json -Depth 12|Set-Content -LiteralPath (Join-Path $originals $choiceFile) -Encoding utf8
    $command=[guid]::Empty
    if($choice.kind -cne 'result' -or $choice.data.conflictCommand.conflictId -cne $conflict.conflictId -or
        -not [guid]::TryParse([string]$choice.data.conflictCommand.commandId,[ref]$command) -or $command -eq [guid]::Empty -or
        $choice.data.conflictCommand.state -cnotin @('pending','resolved')){
        throw 'The actual CLI did not return the selected conflict command identity and an accepted state.'
    }
    if ($OriginOutageMarker) {
        $deadline=[DateTimeOffset]::UtcNow.AddSeconds(45)
        $attempt="$OriginOutageMarker.observed"
        try {
            while (!(Test-Path -LiteralPath $attempt) -and [DateTimeOffset]::UtcNow -lt $deadline) {
                Start-Sleep -Milliseconds 200
            }
            if (![IO.File]::Exists($attempt)) { throw 'The exact target did not reach the unavailable WebDAV origin.' }
            $unavailableMethod=[IO.File]::ReadAllText($attempt)
            $pendingArgs=@('--json','--developer-mode','--no-start','operation','get','--operation-id',$command.ToString('D'))
            $offline=Invoke-CoalescingCli 'retry-origin-unavailable' $pendingArgs
            if ($offline.operationId -cne $command.ToString('D') -or $offline.state -cne 'pending') {
                throw 'An unavailable origin must leave the original Retry command pending.'
            }
            Assert-CoalescingHash $source $seedHash $false
            Assert-CoalescingHash $local $latestHash $false
            Invoke-CoalescingCli 'retry-stop-during-outage' @('--json','--developer-mode','host','stop') | Out-Null
            & $WaitHostStopped
            Invoke-CoalescingCli 'retry-start-during-outage' @('--json','--developer-mode','host','start') | Out-Null
            $offlineRestart=Invoke-CoalescingCli 'retry-outage-after-restart' $pendingArgs
            if ($offlineRestart.operationId -cne $command.ToString('D') -or $offlineRestart.state -cne 'pending') {
                throw 'Restart lost the pending Retry command while its origin remained unavailable.'
            }
            Assert-CoalescingHash $source $seedHash $false
            Assert-CoalescingHash $local $latestHash $false
        } finally {
            [IO.File]::Delete($OriginOutageMarker)
        }
        $deadline=[DateTimeOffset]::UtcNow.AddSeconds(45)
        $readback="$OriginOutageMarker.readback"
        while (![IO.File]::Exists($readback) -and [DateTimeOffset]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 200
        }
        if (![IO.File]::Exists($readback) -or [IO.File]::ReadAllText($readback) -cne ('"' + $seedHash + '"')) {
            throw 'Reconnection did not observe the unchanged original WebDAV revision.'
        }
        $online=Invoke-CoalescingCli 'retry-after-unchanged-origin-readback' $pendingArgs
        if ($online.operationId -cne $command.ToString('D') -or $online.state -cne 'pending') {
            throw 'An unchanged remote revision cannot settle an ambiguous Retry.'
        }
        Assert-CoalescingHash $source $seedHash $false
        Assert-CoalescingHash $local $latestHash $false
        # An independent writer supplies the exact content selected by Retry.
        # The Host must settle the existing command by observing the new bytes.
        $independentWrite = $source + '.retry-readback'
        [IO.File]::WriteAllBytes($independentWrite, [IO.File]::ReadAllBytes($local))
        [IO.File]::Move($independentWrite, $source, $true)
        Assert-CoalescingHash $source $latestHash $false
    }
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
    do {
        $operation=& $InvokeCli @('--json','--developer-mode','--no-start','operation','get','--operation-id',$command.ToString('D'))
        if($operation.data.state -cne 'pending'){break}
        Start-Sleep -Milliseconds 100
    }while([DateTimeOffset]::UtcNow -lt $deadline)
    $operation|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals 'completed-command.json') -Encoding utf8
    if($operation.data.operationId -cne $command.ToString('D') -or $operation.data.action -cne $requested.ToLowerInvariant() -or
        $operation.data.targetId -cne $conflict.conflictId -or $operation.data.state -cne 'resolved'){
        throw "The exact $Action command did not resolve within the original 30-second observation window."
    }
    $resolvedHash=if($Action -ceq 'KeepRemote'){$remoteHash}else{$latestHash}
    if($Action -cin @('DeleteLocal','DeleteRemote')){
        if(Test-Path -LiteralPath $local){throw 'Retired local conflict content reappeared.'}
        if($Action -ceq 'DeleteRemote'){
            if(Test-Path -LiteralPath $source){throw 'The conditional remote deletion did not persist.'}
        }else{Assert-CoalescingHash $source $remoteHash $false}
    }else{
        Assert-CoalescingHash $source $resolvedHash $false
        Assert-CoalescingHash $local $resolvedHash $false
    }
    Assert-BackendMoveTargetsAbsent
    Invoke-CoalescingCli 'stop-before-audit' @('--json','--developer-mode','host','stop')|Out-Null
    & $WaitHostStopped
    $before=& $ReadStoppedAudit $true
    if($before.rawEffect -cne $expectedEffect -or $before.originalCount -lt 2 -or
        $before.acknowledgedOriginalCount -ne $before.originalCount -or ($Action -cnotin @('DeleteLocal','DeleteRemote') -and $before.localSha256 -cne $resolvedHash) -or
        ($Action -cin @('DeleteLocal','DeleteRemote') -and $before.preservedLocalSha256 -cne $latestHash) -or
        ($Action -cin @('KeepBoth','KeepRemote') -and $before.preservedRemoteSha256 -cne $remoteHash) -or $before.actualNativeConfirmation -ne $true -or
        $before.planId -cne $pending.planId -or $before.commandId -cne $command.ToString('D') -or
        (@($before.originalOperationIds) -join ',') -cne (@($pending.originalOperationIds) -join ',') -or
        ($Action -ceq 'KeepRemote' -and ($before.preservedLocalSha256 -cne $latestHash -or -not $before.acknowledgementId))){
        throw "The stopped original oracle did not prove the complete signed $expectedEffect/$Action boundary."
    }
    if($ControlledCreate -and ($before.originalBirthOperationId -cne $importOperation -or
        $before.originalBirthSha256 -cnotmatch '^[A-F0-9]{64}$' -or $before.backendAddressDiffersFromOriginalBirth -ne $true -or
        $before.currentNativeIdentitySha256 -cnotmatch '^[A-F0-9]{64}$' -or $before.currentNativeOriginalBindingVerified -ne $true -or
        $before.originalExpectedRevisionPresent -ne $false)){
        throw 'The default Host choice lost the original unaccepted local birth or adopted the backend address.'
    }
    if($ControlledCreate){
        $expectedBirthOrigin=if($EmptyCreate){'ControlledCreation'}else{'Import'}
        if($before.originalBirthOrigin -cne $expectedBirthOrigin){throw 'The public Host operation lost its exact original local birth origin.'}
    }
    $before|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals 'stopped-before-restart.json') -Encoding utf8
    Invoke-CoalescingCli 'start-after-choice' @('--json','--developer-mode','host','start')|Out-Null
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
    do {
        $status=& $InvokeCli @('--json','--developer-mode','status')
        $connected=@($status.data.instances|Where-Object {$_.instanceId -ceq $InstanceId -and $_.workerConnected -eq $true})
        if($connected.Count -eq 1){break}
        Start-Sleep -Milliseconds 100
    }while([DateTimeOffset]::UtcNow -lt $deadline)
    if($connected.Count -ne 1){throw 'The actual signed Worker did not reconnect after the choice.'}
    if($requested -cin @('DeleteLocal','DeleteRemote')){
        Assert-RejectedChoice $conflict.snapshot 'ConflictNoLongerPending'
    }
    if($Action -ceq 'KeepLocal'){
        $retired=& $InvokeCli @('--json','--developer-mode','--no-start','operation','get','--operation-id',$retryId)
        if($retired.data.operationId -cne $retryId -or $retired.data.state -cne 'superseded' -or
            $retired.data.targetId -cne $retry.data.conflictCommand.conflictId -or $retired.data.action -cne 'retry'){
            throw 'Restart lost the exact superseded Retry receipt.'
        }
    }
    $replayed=& $InvokeCli (@('--json','--developer-mode','--no-start','conflict','resolve','--conflict-id',$conflict.conflictId,'--action',$requested,'--operation-id',$command.ToString('D'))+$preservation)
    $history=& $InvokeCli @('--json','--developer-mode','--no-start','conflict','list','--history','--limit','10')
    $record=@($history.data.items|Where-Object {$_.operation.commandId -ceq $command.ToString('D')})
    if($record.Count -ne 1 -or $record[0].operationAction -cne $requested -or $record[0].status -cne 'resolved'){
        throw 'The exact resolved command disappeared from operation history.'
    }
    if($requested -ceq 'KeepBoth'){
        $detail=& $InvokeCli @('--json','--developer-mode','--no-start','conflict','show','--conflict-id',$conflict.conflictId,'--operation-id',$command.ToString('D'))
        $expectedCopy=if($ArchiveLocal){$latestHash}else{$remoteHash}
        Assert-CoalescingHash $saved $expectedCopy $false
        if($detail.data.operation.preservedPath -cne $saved -or $replayed.data.conflictCommand.preservedPath -cne $saved -or
            @($detail.data.copies|Where-Object {$_.side -ceq $side -and $_.sha256 -ceq $expectedCopy}).Count -ne 1){
            throw 'The recovered export and the private copy must match the original side and hash.'
        }
    }
    if($replayed.data.conflictCommand.commandId -cne $command.ToString('D') -or
        $replayed.data.conflictCommand.conflictId -cne $conflict.conflictId -or $replayed.data.conflictCommand.state -cne 'resolved'){
        throw 'The restarted Host did not replay the same terminal choice.'
    }
    if($Action -cin @('DeleteLocal','DeleteRemote')){
        if(Test-Path -LiteralPath $local){throw 'Retired local conflict content reappeared.'}
        if($Action -ceq 'DeleteRemote'){
            if(Test-Path -LiteralPath $source){throw 'The conditional remote deletion did not persist.'}
        }else{Assert-CoalescingHash $source $remoteHash $false}
    }else{
        Assert-CoalescingHash $source $resolvedHash $false
        Assert-CoalescingHash $local $resolvedHash $false
    }
    Assert-BackendMoveTargetsAbsent
    Invoke-CoalescingCli 'stop-after-restart' @('--json','--developer-mode','host','stop')|Out-Null
    & $WaitHostStopped
    $after=& $ReadStoppedAudit $true
    $after|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $originals 'stopped-after-restart.json') -Encoding utf8
    if(($before|ConvertTo-Json -Depth 8 -Compress) -cne ($after|ConvertTo-Json -Depth 8 -Compress)){
        throw 'The restarted Host changed the completed original execution, private copy or acknowledgement facts.'
    }
    $report=[ordered]@{schemaVersion=1;sourceSha=$env:GITHUB_SHA;runId=$env:GITHUB_RUN_ID;defaultHostIntegrated=$true;signedWorker=$true;
        rawEffect=$expectedEffect;action=$requested;originalCount=$before.originalCount;actualNativeConfirmation=$true;
        firstEditOriginalOperationIds=@();secondEditOriginalOperationIds=@();
        actualEditOriginalJournalWitness=(-not $MoveOnly);globalPendingCountUsedAsEditProof=$false;
        localSha256=$before.localSha256;preservedRemoteSha256=$before.preservedRemoteSha256;unchangedRetainedFactsAfterActualRestart=$true;
        fullSevenEffectMatrixAccepted=$false;fullP076Accepted=$false;teardownCompleted=$false}
    if(-not $MoveOnly){
        $report.firstEditOriginalOperationIds=@($firstWitness.originalOperationIds)
        $report.secondEditOriginalOperationIds=@($secondWitness.originalOperationIds)
    }
    if($requested -ceq 'KeepBoth'){$report.exportSide=$side;$report.exportSha256=$expectedCopy}
    if($Action -ceq 'KeepLocal'){$report.rejectedRetryCommandId=$retryId}
    if($Action -ceq 'Retry'){$report.originalRevisionRestored=$true;$report.exactRetryReplayVerified=$true}
    if($OriginOutageMarker){
        $report.retryPendingAcrossOriginOutageAndRestart=$true
        $report.unchangedOriginReadbackLeftRetryPending=$true
        $report.independentContentReadbackSettledRetry=$true
        $report.unavailableMethod=$unavailableMethod
    }
    if($Action -cin @('DeleteLocal','DeleteRemote')){
        $report.preservedLocalSha256=$before.preservedLocalSha256
        $report.staleSnapshotRejected=$true
        $report.freshDuplicateRejectedAfterRestart=$true
        $report.localAbsent=$true
        $report.remoteAbsent=($Action -ceq 'DeleteRemote')
    }
    if($Action -ceq 'KeepRemote'){
        $report.preservedLocalSha256=$before.preservedLocalSha256
        $report.acknowledgementId=$before.acknowledgementId
    }
    if($ControlledCreate){
        $report.originalBirthOperationId=$before.originalBirthOperationId
        $report.originalBirthOrigin=$before.originalBirthOrigin
        $report.originalBirthSha256=$before.originalBirthSha256
        $report.backendAddressDiffersFromOriginalBirth=$true
        $report.currentNativeIdentitySha256=$before.currentNativeIdentitySha256
        $report.currentNativeOriginalBindingVerified=$true
        $report.originalExpectedRevisionPresent=$false
    }
    if($moving){
        $report.originalControlledMoveOperationId=$moveOperation
        $report.originalMoveJournalOperationIds=@($pending.pendingMoveOriginalOperationIds)
        $report.originalPath='cli-roundtrip.txt';$report.finalPath=$finalName
        $report.originalExpectedRevisionPresent=$true
    }
    if($MoveOnly){
        $report.intermediateControlledMoveOperationId=$intermediateOperation.ToString('D')
        $report.intermediatePath=$intermediateName
        $report.backendMoveTargetsAbsentAfterRestart=$true
        $report.originalContentObservationCount=$moveOnlyOriginals.Count-$moveOnlyMoveIds.Count
        $report.unchangedContentAcceptanceOperationId=$before.unchangedContentAcceptanceOperationId
    }
    $report
}
