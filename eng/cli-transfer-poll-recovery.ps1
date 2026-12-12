function Read-TransferPollSnapshot {
    param([Parameter(Mandatory)][string]$Path)
    try { return [IO.File]::ReadAllText($Path) | ConvertFrom-Json -AsHashtable }
    catch [IO.IOException] {
        # A replacement can coincide with observation. The phase has its own deadline.
        if ($_.Exception.HResult -notin @(-2147024894, -2147024893, -2147024864)) { throw }
        return $null
    }
}

function Invoke-TransferPollAudit {
    param([Parameter(Mandatory)][string]$BatchId)
    $observed = & dotnet $script:transferProbe --audit-cli-poll-restart $fixture $BatchId
    if ($LASTEXITCODE -ne 0) { throw 'The stopped polling recovery observation failed.' }
    return ($observed | ConvertFrom-Json)
}

function Invoke-TransferPollPrefixProbe {
    param([string]$Stage, [string]$BatchId)
    $arguments = @($script:transferProbe, '--cli-poll-prefix', $fixture, $Stage)
    if ($BatchId) { $arguments += $BatchId }
    $observed = & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "The polling prefix probe failed during $Stage." }
    if ($observed) { return ($observed | ConvertFrom-Json) }
}

function Invoke-TransferPollPrefix {
    param([object]$Left, [string]$LeftSnapshot, [string]$RightSnapshot, [string]$RightRemote)
    $beforeLeft = Read-TransferPollSnapshot $LeftSnapshot
    $beforeRight = Read-TransferPollSnapshot $RightSnapshot
    if (-not $beforeLeft.cursor -or -not $beforeRight.cursor) { throw 'The partial poll requires two published baselines.' }

    Invoke-TransferCli @('--json', '--no-start', 'host', 'stop') | Out-Null
    Wait-TransferHostStopped
    Invoke-TransferPollPrefixProbe -Stage 'prepare'
    $names = @('poll-prefix-a.bin', 'poll-prefix-b.bin')
    foreach ($name in $names) {
        [IO.File]::WriteAllText((Join-Path $fixture "source/left/$name"), "Original durable bytes for $name")
    }
    [IO.File]::WriteAllText($RightRemote, 'The peer advanced while the first deployment held an incomplete batch.')
    Invoke-TransferCli @('--json', 'host', 'start') | Out-Null
    Wait-TransferWorkersConnected
    $bound = Invoke-TransferPollPrefixProbe -Stage 'wait'
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(35)
    do {
        $peer = Read-TransferPollSnapshot $RightSnapshot
        if ($peer.cursor -and $peer.cursor -cne $beforeRight.cursor) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    if (-not $peer.cursor -or $peer.cursor -ceq $beforeRight.cursor) {
        throw 'The independent deployment did not advance while its peer held a partial batch.'
    }

    $hostId = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    $process = Get-Process -Id $hostId
    try {
        if ($process.MainModule.FileName -ine (Join-Path $fixture 'host/MirrorPulse.Host.exe')) {
            throw 'The process is outside the signed polling fixture.'
        }
        $process.Kill()
        if (-not $process.WaitForExit(12000)) { throw 'The fixture Host stayed alive after its partial batch interruption.' }
    } finally { $process.Dispose() }
    Wait-TransferHostStopped
    $cut = Invoke-TransferPollPrefixProbe -Stage 'cut' -BatchId $bound.batchId
    Write-TransferOriginal -Name 'poll-prefix-cut' -Value $cut
    if ($cut.leftCursor -cne $beforeLeft.cursor -or $cut.rightCursor -cne $peer.cursor) {
        throw 'The partial batch advanced its own cursor or lost the peer checkpoint.'
    }

    Invoke-TransferCli @('--json', 'host', 'start') | Out-Null
    Wait-TransferWorkersConnected
    $replacement = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    if ($replacement -eq $hostId) { throw 'The original partial poll must recover in a different Host process.' }
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(35)
    do {
        $repaired = Read-TransferPollSnapshot $LeftSnapshot
        if ($repaired.cursor -and $repaired.cursor -cne $cut.leftCursor) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    if (-not $repaired.cursor -or $repaired.cursor -ceq $cut.leftCursor) {
        throw 'The restarted Host did not commit the remaining original entry.'
    }

    Invoke-TransferCli @('--json', '--no-start', 'host', 'stop') | Out-Null
    Wait-TransferHostStopped
    $replayed = Invoke-TransferPollPrefixProbe -Stage 'replayed' -BatchId $cut.batchId
    Write-TransferOriginal -Name 'poll-prefix-replayed' -Value $replayed
    if ($replayed.fingerprint -cne $cut.fingerprint -or $replayed.rightCursor -cne $cut.rightCursor -or
        $replayed.members[0].memberId -cne $cut.members[0].memberId -or $replayed.members[0].itemId -cne $cut.members[0].itemId -or
        $replayed.members[0].changeId -cne $cut.members[0].changeId -or $replayed.members[1].name -ceq $cut.members[0].name) {
        throw 'Recovery changed the original batch, settled member, or peer cursor.'
    }

    Invoke-TransferCli @('--json', 'host', 'start') | Out-Null
    Wait-TransferWorkersConnected
    Assert-TransferRootsReady
    $hashes = [ordered]@{}
    foreach ($name in $names) {
        $local = Join-Path $sync ($Left.directoryName + '/' + $name)
        $sourceHash = Read-TransferHash (Join-Path $fixture "source/left/$name")
        Wait-TransferHash $local $sourceHash
        $hashes[$name] = $sourceHash
    }
    return [ordered]@{interruptedHostProcessId=$hostId;recoveringHostProcessId=$replacement;cut=$cut;replayed=$replayed;projectionHashes=$hashes}
}

function Invoke-TransferPollDisable {
    param([object]$Left, [object]$Right, [string]$LeftSnapshot, [string]$RightSnapshot,
        [string]$LeftRemote, [string]$RightRemote)
    $owner = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    $live = (Invoke-TransferCli @('--json', '--no-start', 'status')).data.instances
    $peer = ($live | Where-Object instanceId -ceq $Right.instanceId).deployment.workerSessionId
    $prior = ($live | Where-Object instanceId -ceq $Left.instanceId).deployment.workerSessionId
    if (-not $owner -or -not $peer -or -not $prior) { throw 'The hot lifecycle requires two live deployments.' }
    $beforeLeft = Read-TransferPollSnapshot $LeftSnapshot
    $beforeRight = Read-TransferPollSnapshot $RightSnapshot
    $disabled = $false
    try {
        Invoke-TransferCli @('--json', '--no-start', 'instance', 'disable', '--instance-id', $Left.instanceId) | Out-Null
        $disabled = $true
        $workers = @(Wait-TransferWorkersConnected -DisabledInstanceId $Left.instanceId)
        if (($workers | Where-Object instanceId -ceq $Right.instanceId).deployment.workerSessionId -cne $peer) {
            throw 'Disabling a deployment replaced its sibling Worker.'
        }
        [IO.File]::WriteAllText($LeftRemote, 'A later independent edit made while polling was disabled.')
        [IO.File]::WriteAllText($RightRemote, 'The enabled deployment advanced during the disabled deployment edit.')
        $status = (Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh', '--force')).data
        $leftStatus = $status.instances | Where-Object instanceId -ceq $Left.instanceId
        $rightStatus = $status.instances | Where-Object instanceId -ceq $Right.instanceId
        $leftRootStatus = $leftStatus.remotePolling | Where-Object rootId -ceq $Left.rootId
        $rightRootStatus = $rightStatus.remotePolling | Where-Object rootId -ceq $Right.rootId
        $duringLeft = Read-TransferPollSnapshot $LeftSnapshot
        $duringRight = Read-TransferPollSnapshot $RightSnapshot
        if ($leftRootStatus.phase -cne 'Offline' -or $rightRootStatus.phase -cne 'Current' -or
            $duringLeft.sha256 -cne $beforeLeft.sha256 -or $duringRight.cursor -ceq $beforeRight.cursor) {
            throw 'A forced refresh did not preserve the disabled snapshot while the active deployment advanced.'
        }
        $activity = [ordered]@{workers=$workers;leftPhase=$leftRootStatus.phase;rightPhase=$rightRootStatus.phase
            disabledLeftCursor=$duringLeft.cursor;oldRightCursor=$beforeRight.cursor;activeRightCursor=$duringRight.cursor}
        Write-TransferOriginal -Name 'poll-disabled-independent-refresh' -Value $activity

        Invoke-TransferCli @('--json', '--no-start', 'instance', 'enable', '--instance-id', $Left.instanceId) | Out-Null
        $disabled = $false
        Wait-TransferWorkersConnected
        Assert-TransferRootsReady
        $after = (Invoke-TransferCli @('--json', '--no-start', 'status')).data.instances
        $replacement = ($after | Where-Object instanceId -ceq $Left.instanceId).deployment.workerSessionId
        if ((Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId -ne $owner -or
            ($after | Where-Object instanceId -ceq $Right.instanceId).deployment.workerSessionId -cne $peer -or
            -not $replacement -or $replacement -ceq $prior) { throw 'The hot restart did not isolate the selected deployment.' }
        $activity.hotLifecycle = [ordered]@{hostProcessId=$owner;peerSession=$peer;oldSession=$prior;newSession=$replacement}
        Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh', '--force') | Out-Null
        $activeLeft = Read-TransferPollSnapshot $LeftSnapshot
        $activeRight = Read-TransferPollSnapshot $RightSnapshot
        if (-not $activeLeft.cursor -or $activeLeft.cursor -ceq $duringLeft.cursor -or $activeRight.cursor -cne $duringRight.cursor) {
            throw 'The reenabled deployment did not catch up independently from its retained cursor.'
        }
        $activity.reenabledLeftCursor = $activeLeft.cursor
        return $activity
    } finally {
        if ($disabled) {
            try { Invoke-TransferCli @('--json', 'instance', 'enable', '--instance-id', $Left.instanceId) | Out-Null }
            catch { Write-Host 'The test fixture retained its disabled deployment after the original failure.' }
        }
    }
}

function Invoke-TransferResidentPoll {
    param([object]$Left, [string]$LeftSnapshot, [string]$RightSnapshot, [string]$Operation)
    $sourceDirectory = Join-Path $fixture 'source/left'
    $localDirectory = Join-Path $sync $Left.directoryName
    $originalName = "resident-$Operation.bin"
    [IO.File]::WriteAllText((Join-Path $sourceDirectory $originalName), "Original clean resident file for $Operation.")
    Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh', '--force') | Out-Null
    $before = (Invoke-TransferCli @('--json', '--no-start', 'status')).data
    $hostId = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    $leftBaseline = Read-TransferPollSnapshot $LeftSnapshot
    $rightBaseline = Read-TransferPollSnapshot $RightSnapshot
    # The unchanged peer can have a durable first snapshot with an empty
    # cursor because it has never published a change batch.
    if (!$leftBaseline.sha256 -or !$rightBaseline.sha256 -or $before.pendingRemoteConflicts -ne 0 -or $before.pendingUploadConflicts -ne 0) {
        throw 'The resident fixture requires two clean, durable snapshots.'
    }
    $sourceHash = Read-TransferHash (Join-Path $sourceDirectory $originalName)
    $localFile = Join-Path $localDirectory $originalName
    Wait-TransferHash $localFile $sourceHash
    $originalHash = Read-TransferHash $localFile
    Write-TransferOriginal -Name 'poll-resident-hydration' -Value ([ordered]@{
        hostProcessId=$hostId; rootId=$Left.rootId; cursor=$leftBaseline.cursor; peerCursor=$rightBaseline.cursor
        peerSnapshotSha256=$rightBaseline.sha256; hydratedSha256=$originalHash
    })

    $remoteUpdate = Join-Path $sourceDirectory 'resident-update.bin'
    $remoteMoved = Join-Path $sourceDirectory 'resident-moved.bin'
    $expectedUpdatedHash = $null
    if ($Operation -ceq 'update') {
        [IO.File]::WriteAllText($remoteUpdate, 'Remote replacement of a clean hydrated file with a new length.')
        $expectedUpdatedHash = Read-TransferHash $remoteUpdate
    }
    if ($Operation -ceq 'move') { Move-Item -LiteralPath (Join-Path $sourceDirectory $originalName) -Destination $remoteMoved }
    if ($Operation -ceq 'delete') { Remove-Item -LiteralPath (Join-Path $sourceDirectory $originalName) }
    Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh', '--force') | Out-Null

    $localUpdated = Join-Path $localDirectory 'resident-update.bin'
    $localMoved = Join-Path $localDirectory 'resident-moved.bin'
    Write-TransferOriginal -Name 'poll-resident-projection-after-refresh' -Value ([ordered]@{
        operation=$Operation
        updateSourceMatches=if ($expectedUpdatedHash) { (Read-TransferHash $remoteUpdate) -ceq $expectedUpdatedHash }
        updateExists=(Test-Path -LiteralPath $localUpdated -PathType Leaf)
        moveExists=(Test-Path -LiteralPath $localMoved -PathType Leaf)
        originalMovePathExists=(Test-Path -LiteralPath (Join-Path $localDirectory 'resident-move.bin'))
        deletePathExists=(Test-Path -LiteralPath (Join-Path $localDirectory 'resident-delete.bin'))
    })
    $script:phase = 'ResidentRemoteSync.UpdateReadback'
    $updatedHash = $null
    $movedHash = $null
    $readbackBudget = [TimeSpan]::FromSeconds(15)
    if ($Operation -ceq 'update') {
        try {
            Wait-TransferHash $localUpdated $expectedUpdatedHash -MaximumWait $readbackBudget
            $updatedHash = Read-TransferHash $localUpdated
        } catch [System.Management.Automation.RuntimeException] {
            Write-Host 'The updated resident file did not return the replacement hash.'
        }
    }
    $script:phase = 'ResidentRemoteSync.MoveReadback'
    if ($Operation -ceq 'move') {
        try {
            Wait-TransferHash $localMoved $originalHash -MaximumWait $readbackBudget
            $movedHash = Read-TransferHash $localMoved
        } catch [System.Management.Automation.RuntimeException] {
            Write-Host 'The moved resident file did not return its original hash.'
        }
    }
    $resolvedDelete = $null
    if ($Operation -ceq 'delete') {
        $deletePath = $Left.directoryName + '/resident-delete.bin'
        $localDelete = Join-Path $sync $deletePath
        $conflicts = (Invoke-TransferCli @('--json', '--no-start', 'conflict', 'list')).data
        $deleteConflict = @($conflicts.items | Where-Object {
            $_.instanceId -ceq $Left.instanceId -and $_.relativePath.Replace('\', '/') -ceq $deletePath -and
            $_.reason -ceq 'Delete' -and $_.source -ceq 'CfSharpRemote' -and $_.status -ceq 'Pending'
        })
        if ($deleteConflict.Count -ne 1 -or !(Test-Path -LiteralPath $localDelete -PathType Leaf) -or
            (Read-TransferHash $localDelete) -cne $originalHash) {
            throw 'Conservative remote Delete must retain the resident file and its conflict before approval.'
        }
        $conflictId = $deleteConflict[0].conflictId
        $choice = (Invoke-TransferCli @('--json', '--no-start', 'conflict', 'resolve', '--conflict-id', $conflictId, '--action', 'KeepRemote') -AllowPending).data.conflictCommand
        if ($choice.conflictId -cne $conflictId -or !$choice.commandId -or $choice.state -cnotin @('pending', 'resolved')) {
            throw 'KeepRemote must return its exact conflict and command identity.'
        }
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(20)
        $removedSince = $null
        $observedAfterSettlement = $false
        do {
            $afterChoice = (Invoke-TransferCli @('--json', '--no-start', 'conflict', 'list')).data.items
            $remaining = @($afterChoice | Where-Object { $_.conflictId -ceq $conflictId -and $_.status -ceq 'Pending' })
            if ($remaining.Count -eq 0 -and !(Test-Path -LiteralPath $localDelete)) {
                if ($null -eq $removedSince) { $removedSince = [Diagnostics.Stopwatch]::GetTimestamp() }
                if ([Diagnostics.Stopwatch]::GetElapsedTime($removedSince) -ge [TimeSpan]::FromSeconds(2)) {
                    $observedAfterSettlement = $true
                    break
                }
            } else { $removedSince = $null }
            Start-Sleep -Milliseconds 150
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        $command = (Invoke-TransferCli @('--json', '--no-start', 'operation', 'get', '--operation-id', $choice.commandId)).data
        if ($command.operationId -cne $choice.commandId -or $command.targetId -cne $conflictId -or $command.action -cne 'keepremote') {
            throw 'KeepRemote status must belong to the exact accepted command and conflict.'
        }
        $beforeUploads = @($conflicts.items | Where-Object { $_.instanceId -ceq $Left.instanceId -and $_.source -ceq 'Upload' } |
            ForEach-Object conflictId)
        $uploadObservations = @($afterChoice | Where-Object { $_.instanceId -ceq $Left.instanceId -and $_.source -ceq 'Upload' } |
            Select-Object -First 8 | ForEach-Object {
                [ordered]@{conflictId=$_.conflictId;reason=$_.reason;visibleBeforeChoice=$_.conflictId -cin $beforeUploads
                    matchesDeleteTarget=$_.relativePath.Replace('\', '/') -ceq $deletePath}
            })
        $resolvedDelete = [ordered]@{conflictId=$conflictId;commandId=$choice.commandId;residentBytesBeforeChoice=$true
            initialCommandState=$choice.state;finalCommandState=$command.state;uploadObservations=$uploadObservations
            observedAfterSettlement=$observedAfterSettlement
            pendingAfterChoice=$remaining.Count -gt 0;localPathRemoved=!(Test-Path -LiteralPath $localDelete)}
    }
    $script:phase = 'ResidentRemoteSync.Completion'
    $status = (Invoke-TransferCli @('--json', '--no-start', 'status')).data
    $rightAfter = Read-TransferPollSnapshot $RightSnapshot
    $peerBefore = @($rightBaseline.entries.Values | Where-Object relativePath -ceq 'reverse.bin')
    $peerAfter = @($rightAfter.entries.Values | Where-Object relativePath -ceq 'reverse.bin')
    $renameDeleteConflicts = @()
    if ($Operation -ceq 'move' -and $status.pendingRemoteConflicts -gt 0) {
        $oldPath = $Left.directoryName + '/' + $originalName
        $renameDeleteConflicts = @((Invoke-TransferCli @('--json', '--no-start', 'conflict', 'list')).data.items | Where-Object {
            $_.instanceId -ceq $Left.instanceId -and $_.relativePath.Replace('\', '/') -ceq $oldPath -and
            $_.reason -ceq 'Delete' -and $_.source -ceq 'CfSharpRemote' -and $_.status -ceq 'Pending'
        })
    }
    $after = [ordered]@{
        operation=$Operation
        hostProcessId=(Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
        leftCursor=(Read-TransferPollSnapshot $LeftSnapshot).cursor
        rightCursor=$rightAfter.cursor
        rightSnapshotSha256=$rightAfter.sha256
        updatedSha256=$updatedHash
        movedSha256=$movedHash
        deleteResolution=$resolvedDelete
        renameDeleteConflictCount=$renameDeleteConflicts.Count
        renamedSourceExists=if ($Operation -ceq 'move') { (Test-Path -LiteralPath $remoteMoved -PathType Leaf) -and
                !(Test-Path -LiteralPath (Join-Path $sourceDirectory $originalName)) }
        oldMovePathRemoved=if ($Operation -ceq 'move') { !(Test-Path -LiteralPath $localFile) }
        deletedPathRemoved=if ($Operation -ceq 'delete') { !(Test-Path -LiteralPath $localFile) }
        remoteConflicts=$status.pendingRemoteConflicts
        uploadConflicts=$status.pendingUploadConflicts
    }
    Write-TransferOriginal -Name 'poll-resident-effects' -Value $after
    $beforeSessions = @($before.instances | Sort-Object instanceId | ForEach-Object { $_.deployment.workerSessionId })
    $afterSessions = @($status.instances | Sort-Object instanceId | ForEach-Object { $_.deployment.workerSessionId })
    if ($after.hostProcessId -ne $hostId -or $beforeSessions.Count -ne 2 -or $afterSessions.Count -ne 2 -or
        ($beforeSessions -join ',') -cne ($afterSessions -join ',') -or !$after.leftCursor -or
        ($Operation -cne 'move' -and $after.leftCursor -ceq $leftBaseline.cursor) -or
        $after.rightCursor -cne $rightBaseline.cursor -or $peerBefore.Count -ne 1 -or $peerAfter.Count -ne 1 -or
        $peerAfter[0].remoteRevision -cne $peerBefore[0].remoteRevision -or
        ($Operation -ceq 'update' -and $after.updatedSha256 -cne $expectedUpdatedHash) -or
        ($Operation -ceq 'move' -and (!$after.renamedSourceExists -or $after.movedSha256 -cne $originalHash -or $after.oldMovePathRemoved -or
            (Read-TransferHash $localFile) -cne $originalHash)) -or
        ($Operation -ceq 'delete' -and (!$after.deletedPathRemoved -or $resolvedDelete.pendingAfterChoice -or
            !$resolvedDelete.observedAfterSettlement -or $resolvedDelete.finalCommandState -cne 'resolved')) -or
        $after.remoteConflicts -ne $after.renameDeleteConflictCount -or $after.renameDeleteConflictCount -gt 1 -or
        $after.uploadConflicts -ne 0) {
        throw 'The signed Host did not converge clean resident changes in the same live deployment.'
    }
    return $after
}

function Invoke-TransferPollRecovery {
    $left = $script:transferRoutes | Where-Object fixtureSide -ceq 'left'
    $right = $script:transferRoutes | Where-Object fixtureSide -ceq 'right'
    $leftSnapshot = Join-Path $data "remote-poll/$($left.instanceId)/$($left.rootId).json"
    $rightSnapshot = Join-Path $data "remote-poll/$($right.instanceId)/$($right.rootId).json"
    $leftLocal = Join-Path $sync ($left.directoryName + '/forward.bin')
    $rightLocal = Join-Path $sync ($right.directoryName + '/reverse.bin')
    $leftRemote = Join-Path $fixture 'source/left/forward.bin'
    $rightRemote = Join-Path $fixture 'source/right/reverse.bin'
    Get-ChildItem -LiteralPath (Split-Path -Parent $leftLocal) | Out-Null
    Get-ChildItem -LiteralPath (Split-Path -Parent $rightLocal) | Out-Null
    # Establish protected online-only placeholders before the snapshot test.
    # File content must first be read after the original remote changes settle.
    if (-not (Test-Path -LiteralPath $leftLocal -PathType Leaf) -or -not (Test-Path -LiteralPath $rightLocal -PathType Leaf)) {
        throw 'The initial enumeration did not project both signed source files.'
    }

    $leftBefore = Read-TransferPollSnapshot $leftSnapshot
    $rightBefore = Read-TransferPollSnapshot $rightSnapshot
    if ($null -eq $leftBefore -or $null -eq $rightBefore -or
        $leftBefore.rootId -cne $left.rootId -or $rightBefore.rootId -cne $right.rootId) {
        throw 'The initial pass did not create both stable deployment snapshots.'
    }
    $hostId = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    $hostProcess = Get-Process -Id $hostId
    try {
        if ($hostProcess.MainModule.FileName -ine (Join-Path $fixture 'host/MirrorPulse.Host.exe')) {
            throw 'The active process is outside the signed polling fixture.'
        }
        $primary = [IO.File]::Open($leftSnapshot, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            [IO.File]::WriteAllText($leftRemote, 'Original left deployment update across snapshot interruption.')
            [IO.File]::WriteAllText($rightRemote, 'Independent right deployment update during the interruption.')
            Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh', '--force') | Out-Null
            $deadline = [DateTimeOffset]::UtcNow.AddSeconds(45)
            do {
                $candidate = Read-TransferPollSnapshot ($leftSnapshot + '.recovery')
                $peer = Read-TransferPollSnapshot $rightSnapshot
                if ($candidate.cursor -and $candidate.cursor -cne $leftBefore.cursor -and
                    $peer.cursor -and $peer.cursor -cne $rightBefore.cursor) { break }
                Start-Sleep -Milliseconds 200
            } while ([DateTimeOffset]::UtcNow -lt $deadline)
            $blocked = Read-TransferPollSnapshot $leftSnapshot
            if (-not $candidate.cursor -or $candidate.cursor -ceq $leftBefore.cursor -or
                -not $peer.cursor -or $peer.cursor -ceq $rightBefore.cursor -or $blocked.sha256 -cne $leftBefore.sha256) {
                throw 'The primary replacement did not stop at the original snapshot while its peer advanced.'
            }
            Write-TransferOriginal -Name 'poll-snapshot-cut' -Value ([ordered]@{sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID
                hostProcessId=$hostId;leftRootId=$left.rootId;rightRootId=$right.rootId
                oldLeftCursor=$blocked.cursor;originalLeftCandidate=$candidate.cursor
                oldRightCursor=$rightBefore.cursor;independentRightCursor=$peer.cursor})
            $hostProcess.Kill()
            if (-not $hostProcess.WaitForExit(12000)) { throw 'The exact fixture Host stayed alive after interruption.' }
            Wait-TransferHostStopped
            $stopped = Invoke-TransferPollAudit 'pending'
            Write-TransferOriginal -Name 'poll-stopped-original' -Value $stopped
            if ($stopped.routes[0].publishedCursor -cne $candidate.cursor -or $stopped.routes[1].publishedCursor -cne $peer.cursor) {
                throw 'The original applied batch and independent deployment disagree with their flushed snapshot cursors.'
            }
        } finally { $primary.Dispose() }
    } finally { $hostProcess.Dispose() }

    Invoke-TransferCli @('--json', 'host', 'start') | Out-Null
    Wait-TransferWorkersConnected
    Assert-TransferRootsReady
    $replacement = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    if ($replacement -eq $hostId) { throw 'Recovery requires a different real Host process.' }
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
    do {
        $repaired = Read-TransferPollSnapshot $leftSnapshot
        if ($repaired.sha256 -ceq $candidate.sha256) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    if ($repaired.sha256 -cne $candidate.sha256) { throw 'The original snapshot did not converge after Host restart.' }
    Invoke-TransferCli @('--json', '--no-start', 'host', 'stop') | Out-Null
    Wait-TransferHostStopped
    $replayed = Invoke-TransferPollAudit $stopped.batchId
    Write-TransferOriginal -Name 'poll-stopped-replayed' -Value $replayed
    if ($replayed.batchId -cne $stopped.batchId -or $replayed.fingerprint -cne $stopped.fingerprint -or
        $replayed.routes[0].publishedCursor -cne $candidate.cursor -or $replayed.routes[1].publishedCursor -cne $peer.cursor) {
        throw 'The restarted Host changed the original batch or the independent deployment cursor.'
    }
    Invoke-TransferCli @('--json', 'host', 'start') | Out-Null
    Wait-TransferWorkersConnected
    Assert-TransferRootsReady
    $disabledRefresh = Invoke-TransferPollDisable -Left $left -Right $right -LeftSnapshot $leftSnapshot -RightSnapshot $rightSnapshot `
        -LeftRemote $leftRemote -RightRemote $rightRemote
    $partialApply = Invoke-TransferPollPrefix -Left $left -LeftSnapshot $leftSnapshot -RightSnapshot $rightSnapshot -RightRemote $rightRemote
    $status = (Invoke-TransferCli @('--json', '--no-start', 'status')).data
    $knownFiles = @(
        @{ route=$left; snapshot=$leftSnapshot; name='forward.bin'; local=$leftLocal; source=$leftRemote }
        @{ route=$right; snapshot=$rightSnapshot; name='reverse.bin'; local=$rightLocal; source=$rightRemote }
    )
    $projections = foreach ($file in $knownFiles) {
        $snapshot = Read-TransferPollSnapshot $file.snapshot
        $entry = @($snapshot.entries.Values | Where-Object relativePath -ceq $file.name)
        [ordered]@{side=$file.route.fixtureSide;rootId=$file.route.rootId;cursor=$snapshot.cursor
            matchingSnapshotEntries=$entry.Count;sourceExists=(Test-Path -LiteralPath $file.source -PathType Leaf)
            projectionExists=(Test-Path -LiteralPath $file.local -PathType Leaf)}
    }
    Write-TransferOriginal -Name 'poll-post-replay-projections' -Value ([ordered]@{
        projections=@($projections);remoteConflicts=$status.pendingRemoteConflicts;uploadConflicts=$status.pendingUploadConflicts
    })
    if ($status.pendingRemoteConflicts -ne 0 -or $status.pendingUploadConflicts -ne 0) {
        throw 'The clean online-only updates created unexpected local or remote content conflicts.'
    }
    $phase = 'RemoteSyncRecovery.LeftProjection'
    Wait-TransferHash $leftLocal (Read-TransferHash $leftRemote)
    $phase = 'RemoteSyncRecovery.RightProjection'
    Wait-TransferHash $rightLocal (Read-TransferHash $rightRemote)
    return [ordered]@{interruptedHostProcessId=$hostId;recoveringHostProcessId=$replacement
        retained=$stopped;replayed=$replayed;disabledRefresh=$disabledRefresh;partialApply=$partialApply;leftProjectionSha256=(Read-TransferHash $leftLocal)
        rightProjectionSha256=(Read-TransferHash $rightLocal)}
}
