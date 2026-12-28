# Only invoked for a disposable, signed Local fixture in a fresh hosted VM.
function Get-RemoteInventory([string]$Directory) {
    @(Get-ChildItem -LiteralPath $Directory -Force -Recurse -File | Sort-Object FullName | ForEach-Object {
        [IO.Path]::GetRelativePath($Directory, $_.FullName) + ':' + (Get-FileHash -LiteralPath $_.FullName).Hash
    })
}

# Only touch a newly created marker in the disposable fixture. Test effective
# namespace rights under the ordinary caller, independently of content hashes.
function Test-RemovedDirectory([string]$Directory) {
    $result = [ordered]@{ protectedAcl=$null; created=$false; renamed=$false; deleted=$false }
    if (!(Test-Path -LiteralPath $Directory -PathType Container)) { return $result }
    $result.protectedAcl = (Get-Acl -LiteralPath $Directory).AreAccessRulesProtected
    $path = Join-Path $Directory ("removal-check-" + [guid]::NewGuid().ToString('N'))
    try {
        $handle = [IO.File]::Open($path, 'CreateNew', 'Write', 'None')
        $handle.Dispose()
        $result.created = $true
        [IO.File]::Move($path, "$path.moved")
        $result.renamed = $true
        [IO.File]::Delete("$path.moved")
        $result.deleted = $true
    } catch [UnauthorizedAccessException] {
        $result.failure = 'AccessDenied'
    } catch [IO.IOException] {
        $result.failure = 'IoFailure'
    }
    return $result
}

# Inspect only the two disposable registration IDs. Never modify Explorer state.
function Get-EditionRegistrationCount($Edition) {
    $registration = "$($Edition.Prefix)!$sid!Default"
    $suffix = "SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\$registration"
    return @('HKLM:', 'HKCU:' | Where-Object {
        Test-Path -LiteralPath "$_\$suffix" -PathType Container -ErrorAction Stop
    }).Count
}

function Assert-EditionHandlers($Edition, [ValidateSet('present','absent')][string]$Expected) {
    $result = & dotnet $probeAssembly --edition-handlers $Edition.Fixture $Edition.Installed.EditionId $Expected
    if ($LASTEXITCODE -ne 0) { throw "Unexpected $($Edition.Fixture) handlers ($Expected): $result" }
    return $result
}

function Invoke-InstalledDirectRemoval {
    $report = [ordered]@{ scenario=$RemovalScenario; hostRunning=$false }
    $evidence.directRemoval = $report
    $evidence.phase = 'Prepare full-policy range and online controls'
    $before = @(Get-RemoteInventory $source)
    if ($before.Count -lt 6) { throw 'Missing remote controls.' }
    foreach ($file in 'stream.bin','notes.txt') {
        $path = "$directLabel/$file"
        $change = Invoke-EditionCli $custom @('--no-start','sync','free-space','--path',$path,'--wait','--operation-id',[guid]::NewGuid().ToString('D'))
        $state = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',$path)
        if ($change.state -cne 'completed' -or $state.contentAvailability -cne 'OnlineOnly') {
            throw 'Expected an evicted fixture before the range read.'
        }
    }
    $stream = Join-Path $mediaRoot 'stream.bin'
    $handle = [IO.FileStream]::new($stream, 'Open', 'Read', 'ReadWrite, Delete', 4096, 'RandomAccess')
    try {
        $buffer = [byte[]]::new(4096)
        if ($handle.Read($buffer, 0, $buffer.Length) -ne $buffer.Length) { throw 'Short range read.' }
    } finally { $handle.Dispose() }
    $state = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/stream.bin")
    $report.rangeState = $state.contentAvailability
    # The installed product registers Full hydration. A range read therefore fetches
    # the entire file. Do not count this control as a partially hydrated item.
    if ($report.rangeState -cne 'FullyAvailable' -or
        (Get-FileHash -LiteralPath $stream).Hash -cne $mediaHashes['stream.bin']) {
        throw 'Full hydration did not preserve the fixture bytes.'
    }
    $report.onlineState = (Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/notes.txt")).contentAvailability
    if ($report.onlineState -cne 'OnlineOnly') { throw 'The independent online item became resident.' }

    $evidence.phase = 'Preview removal without hydration'
    $report.preview = (Invoke-EditionCli $custom @('--no-start','config','--preview-removal')).removalPreview
    if ($null -eq $report.preview -or $report.preview.resident -lt 1 -or $report.preview.onlineOnly -lt 1 -or
        $report.preview.unknown -ne 0 -or $report.preview.partial -ne 0 -or
        $null -eq $report.preview.releaseHydrationUpperBoundBytes -or $report.preview.releaseHydrationUpperBoundBytes -ne 0 -or
        $report.preview.hydrationUpperBoundBytes -lt (Get-Item -LiteralPath (Join-Path $source 'notes.txt')).Length) {
        throw 'The local removal inventory did not account for the resident and online controls.'
    }
    if ((Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/notes.txt")).contentAvailability -cne 'OnlineOnly') {
        throw 'The preview hydrated an online item.'
    }

    $preparedForUninstall = $RemovalScenario -ceq 'prepared'
    if ($RemovalScenario -in 'remount','release','prepared') {
        $releaseOnline = $RemovalScenario -eq 'release'
        $evidence.phase = 'Disconnect the populated edition with the current preview'
        $status = Invoke-EditionCli $custom @('--no-start','status')
        $report.beforeDisconnect = [ordered]@{
            pendingUploads=$status.pendingUploads; blocked=$status.blockedOperationCount
            remoteConflicts=$status.pendingRemoteConflicts; uploadConflicts=$status.pendingUploadConflicts
            backgroundFailure=[bool]$status.backgroundFailures
        }
        if ($status.blockedOperationCount -gt 0) {
            $blocked = Invoke-EditionCli $custom @('--no-start','sync','blocked','--limit','100')
            $report.beforeDisconnect.blockedReasons = @($blocked.items | Group-Object reason | ForEach-Object {
                [ordered]@{ reason=$_.Name; count=$_.Count }
            })
        }
        $digest = $report.preview.inventorySha256
        if ($digest -cnotmatch '^[0-9A-F]{64}$' -or $report.preview.unsynced -ne 0) { throw 'Missing clean preview.' }
        $memberBefore = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/notes.txt")
        $retainedBefore = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/stream.bin")
        if ($releaseOnline -or $preparedForUninstall) {
            Assert-EditionProcess $custom $custom.WindowId 'MirrorPulse.App.exe'
            & (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') -ProcessId $custom.WindowId `
                -ReleaseOnlinePlaceholders:$releaseOnline -PrepareUninstall:$preparedForUninstall
            $report.disconnectEntryPoint = 'WinUI'
        } else {
            $disconnect = @('--timeout','180','--no-start','config','--remove-placeholders',$digest,'--confirm')
            $detached = Invoke-EditionCli $custom $disconnect
            if ($detached.removalState -cne 'Disconnected' -or $detached.unregisteredHostProcessId -ne $custom.HostId) {
                throw 'The original Host did not confirm the disconnect.'
            }
            $report.disconnectEntryPoint = 'CLI'
        }
        Wait-EditionHostExit $custom
        if ((Invoke-ShellCheck $custom) -cne 'Absent') {
            throw 'Disconnect did not retire the original Host and registration.'
        }
        $evidence.phase = 'Check ordinary files before restarting the Host'
        foreach ($name in $mediaNames) {
            $path = Join-Path $mediaRoot $name
            if ($releaseOnline -and $name -ceq 'notes.txt') {
                if (Test-Path -LiteralPath $path) { throw 'The checked online-only placeholder remained locally.' }
                continue
            }
            if (([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) -or
                (Get-FileHash -LiteralPath $path).Hash -cne $mediaHashes[$name]) { throw 'A retained file changed.' }
        }
        if (Compare-Object $before @(Get-RemoteInventory $source)) { throw 'Disconnect changed the remote tree.' }
        $report.detachedBytesVerified = $true
    }
    if ($RemovalScenario -in 'remount','release') {
        $evidence.phase = 'Check suspended startup and explicit remount'
        $paused = Invoke-EditionCli $custom @('--timeout','120','config')
        if ($paused.removalState -cne 'Disconnected' -or (Invoke-ShellCheck $custom) -cne 'Absent' -or
            (Get-EditionHost $standard) -ne $standard.HostId) { throw 'Startup lost suspension or disturbed the other edition.' }
        $report.suspendedAfterRestart = $true
        $evidence.phase = 'Review detached changes without registering or uploading'
        $reviewName = if ($releaseOnline) { 'notes.txt' } else { 'offline-review.txt' }
        $extra = Join-Path $mediaRoot $reviewName
        [IO.File]::WriteAllText($extra, 'local only')
        $changed = (Invoke-EditionCli $custom @('--no-start','config','--preview-removal')).detachedReview
        if ($changed.conflictCount -ne 1 -or $changed.conflicts[0].reason -cne 'Added' -or
            $changed.conflicts[0].relativePath -cne "$directLabel/$reviewName" -or
            (Invoke-ShellCheck $custom) -cne 'Absent' -or [IO.File]::ReadAllText($extra) -cne 'local only' -or
            (Compare-Object $before @(Get-RemoteInventory $source))) { throw 'Detached changes were not isolated.' }
        [IO.File]::Move($extra, (Join-Path $scratch 'reviewed-local-copy.txt'))
        $clean = (Invoke-EditionCli $custom @('--no-start','config','--preview-removal')).detachedReview
        if ($null -eq $clean -or $clean.conflictCount -ne 0) { throw 'The restored inventory still differs.' }
        $report.detachedReviewVerified = $true
        if (!$releaseOnline) {
            $evidence.phase = 'Refuse an unreviewed remote addition while disconnected'
            $unexpectedSource = Join-Path $source 'unreviewed-remote.txt'
            [IO.File]::WriteAllText($unexpectedSource, 'remote only')
            try {
                $rejected = & $custom.AliasPath --json --timeout 180 --no-start config --remount --confirm 2>&1
                if (!$LASTEXITCODE -or ($rejected | Out-String) -notmatch 'mp\.registration\.CheckOriginals' -or
                    (Invoke-ShellCheck $custom) -cne 'Absent' -or (Test-Path -LiteralPath (Join-Path $mediaRoot 'unreviewed-remote.txt')) -or
                    [IO.File]::ReadAllText($unexpectedSource) -cne 'remote only') {
                    throw 'An unverified remote child did not keep remount suspended.'
                }
                $paused = Invoke-EditionCli $custom @('--timeout','120','config')
                if ($paused.removalState -cne 'Disconnected') { throw 'A refused remount did not retain the original checkpoint.' }
                $report.remoteAdditionRefused = $true
            } finally {
                [IO.File]::Move($unexpectedSource, (Join-Path $scratch 'reviewed-remote-copy.txt'))
            }
        }
        $evidence.phase = 'Reconnect reviewed original files'
        $restored = Invoke-EditionCli $custom @('--timeout','180','--no-start','config','--remount','--confirm')
        if ($restored.removalState -or (Invoke-ShellCheck $custom) -cne 'Present') { throw 'Remount did not restore registration.' }
        $evidence.phase = 'Verify resumed membership and original remote bytes'
        $resumed = Invoke-EditionCli $custom @('--timeout','120','host','start')
        if ($resumed.processId -le 0 -or $resumed.state -cnotin @('Running','Degraded')) {
            throw 'The remounted Host did not start.'
        }
        Assert-EditionProcess $custom $resumed.processId 'host\MirrorPulse.Host.exe'
        $custom.HostId = $resumed.processId
        Wait-DirectHostAdmission 'remountObservation'
        if ((Get-EditionHost $custom) -ne $resumed.processId) { throw 'The remounted Host changed identity.' }
        Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        $memberAfter = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/notes.txt")
        $retainedAfter = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',"$directLabel/stream.bin")
        if (!$retainedBefore.memberId -or $retainedBefore.memberId -cne $retainedAfter.memberId -or
            $retainedBefore.nativeItemId -cne $retainedAfter.nativeItemId -or
            !$memberBefore.memberId -or !$memberAfter.memberId -or (Compare-Object $before @(Get-RemoteInventory $source))) {
            throw 'Remount changed retained membership or remote content.'
        }
        if ($releaseOnline) {
            if ($memberBefore.memberId -ceq $memberAfter.memberId -or $memberBefore.nativeItemId -ceq $memberAfter.nativeItemId -or
                $memberAfter.contentAvailability -cne 'OnlineOnly' -or
                (Get-FileHash -LiteralPath (Join-Path $mediaRoot 'notes.txt')).Hash -cne $mediaHashes['notes.txt']) {
                throw 'Remount did not restore the online file through a distinct successor and exact remote bytes.'
            }
            $report.onlineSuccessorRestored = $true
        } elseif ($memberBefore.memberId -cne $memberAfter.memberId -or
            $memberBefore.nativeItemId -cne $memberAfter.nativeItemId -or $memberAfter.contentAvailability -cne 'FullyAvailable') {
            throw 'Remount changed the retained file identity or availability.'
        }
        $report.remountedOriginalMember = $true
    }

    $evidence.phase = 'Prepare direct removal'
    $roots = @(Get-EditionDataRoots $custom)
    $remote = $source
    if ($RemovalScenario -in 'running','remount','release') {
        $report.hostRunning = (Get-EditionHost $custom) -eq $custom.HostId
        if (!$report.hostRunning) { throw 'Missing live Host.' }
    } elseif (!$preparedForUninstall) {
        # Use the import protocol to produce an identifiable pending local file.
        # Disable the deployment first so the pending local bytes cannot be uploaded.
        . (Join-Path $PSScriptRoot 'installed-soak.ps1')
        $null = Invoke-EditionCli $custom @('--no-start','instance','disable','--instance-id',$directInstanceId)
        $null = Wait-SoakState $custom $directInstanceId $false $false
        $dirty = Join-Path $mediaRoot 'pending-local.txt'
        $inputFile = Join-Path $scratch 'pending-input.txt'
        $pending = [guid]::NewGuid().ToString('D')
        [IO.File]::WriteAllText($inputFile, $pending)
        $parent = Invoke-EditionCli $custom @('--no-start','namespace','member','inspect',$directLabel,'--directory')
        $prepared = Invoke-EditionCli $custom @('--no-start','namespace','member','prepare-import',$parent.memberId,'pending-local.txt',$inputFile)
        $null = Invoke-EditionCli $custom @('--no-start','namespace','member','import',$prepared.operationId)
        $report.pendingUploads = Wait-SoakState $custom $directInstanceId $false $true
        if ([IO.File]::ReadAllText($dirty) -cne $pending -or (Test-Path -LiteralPath (Join-Path $source 'pending-local.txt'))) {
            throw 'The unsynced control did not remain local.'
        }
        $report.dirtyPreview = (Invoke-EditionCli $custom @('--no-start','config','--preview-removal')).removalPreview
        if ($report.dirtyPreview.unsynced -lt 1 -or $report.dirtyPreview.resident -le $report.preview.resident) {
            throw 'The preview missed the new local file awaiting upload.'
        }
        $null = Invoke-EditionCli $custom @('--no-start','host','stop')
        if (Get-Process -Id $custom.HostId -ErrorAction SilentlyContinue) { throw 'Host still running.' }
        if ($RemovalScenario -eq 'offline') {
            $evidence.phase = 'Prove a partial native range before disconnecting the fixture source'
            $partial = & dotnet $probeAssembly --seed-partial-edition-removal $scratch
            if ($LASTEXITCODE) { throw 'The installed Full-policy root could not retain the partial test range.' }
            $report.partialBeforeRemoval = $partial | ConvertFrom-Json
            if (!$report.partialBeforeRemoval.partial -or $report.partialBeforeRemoval.bytes -le 0 -or
                $report.partialBeforeRemoval.bytes -ge $report.partialBeforeRemoval.length) { throw 'The fixture did not prove partial availability.' }
            $remote = Join-Path $scratch 'disconnected-source'
            [IO.Directory]::Move($source, $remote)
        }
    }
    $expectedRegistration = if ($preparedForUninstall) { 'Absent' } else { 'Present' }
    if ((Invoke-ShellCheck $custom) -cne $expectedRegistration) { throw 'Unexpected registration before OS removal.' }
    $report.customHandlersBefore = Assert-EditionHandlers $custom present
    $report.standardHandlersBefore = Assert-EditionHandlers $standard present
    $report.registrationKeysBefore = Get-EditionRegistrationCount $custom
    $standardKeys = Get-EditionRegistrationCount $standard
    if (([bool]$report.registrationKeysBefore -eq $preparedForUninstall) -or !$standardKeys) {
        throw 'Unexpected Explorer registration before OS removal.'
    }
    $rootAcl = Get-Acl -LiteralPath $rootPath
    $deploymentAcl = Get-Acl -LiteralPath $mediaRoot
    $residentAcl = (Get-Acl -LiteralPath $managed).Sddl
    $report.rootProtectedBefore = $rootAcl.AreAccessRulesProtected
    $report.deploymentProtectedBefore = $deploymentAcl.AreAccessRulesProtected
    if (!$preparedForUninstall) {
        $evidence.phase = 'Require an explicit disconnect before direct uninstall'
        $blocked = Start-Process msiexec.exe -ArgumentList "/x $($custom.Installed.ProductCode) /qn /norestart" -Wait -PassThru
        if ($blocked.ExitCode -ne 1603 -or !(Get-InstalledEdition $custom) -or
            (Invoke-ShellCheck $custom) -cne 'Present' -or (Get-EditionHost $standard) -ne $standard.HostId -or
            (Compare-Object $before @(Get-RemoteInventory $remote)) -or [IO.File]::ReadAllText($managed) -cne $content -or
            $rootAcl.Sddl -cne (Get-Acl -LiteralPath $rootPath).Sddl -or
            $deploymentAcl.Sddl -cne (Get-Acl -LiteralPath $mediaRoot).Sddl -or
            $residentAcl -cne (Get-Acl -LiteralPath $managed).Sddl) {
            throw 'The unprepared uninstall was not safely refused.'
        }
        $report.unpreparedRemovalRefused = $true
        $report.handlersRetained = Assert-EditionHandlers $custom present
        if ($RemovalScenario -in 'offline','stopped') {
            if ([IO.File]::ReadAllText($dirty) -cne $pending -or
                (Test-Path -LiteralPath (Join-Path $remote 'pending-local.txt')) -or
                (Get-Process -Id $custom.HostId -ErrorAction SilentlyContinue)) {
                throw 'Refusal changed pending local data or restarted an offline Host.'
            }
            if ($RemovalScenario -eq 'offline') {
                # Windows can conceal reparse attributes from an ordinary process.
                # Inspect the original native ranges without reading the file content.
                $after = & dotnet $probeAssembly --inspect-partial-edition-removal $scratch
                if ($LASTEXITCODE) { throw 'The original clean partial range was lost.' }
                $report.partialAfterRefusal = $after | ConvertFrom-Json
                foreach ($field in 'binding','identity','bytes','length','partial') {
                    if ($report.partialAfterRefusal.$field -cne $report.partialBeforeRemoval.$field) {
                        throw "Changed partial file observation after refusal ($field)."
                    }
                }
            }
            $report.pendingPreserved = $true
            return
        }
        $evidence.phase = 'Check the running Host after refused removal'
        $afterRefusal = Invoke-EditionCli $custom @('--no-start','host','status')
        Assert-EditionHostIdentity $custom $afterRefusal
        if ($afterRefusal.processId -ne $custom.HostId -or $afterRefusal.state -notin 'Running','Degraded') {
            throw 'Refusal disturbed the active Host.'
        }
        $report.hostRetainedAfterRefusal = $true
        $evidence.phase = 'Disconnect safely with the current inventory after refusal'
        $review = (Invoke-EditionCli $custom @('--no-start','config','--preview-removal')).removalPreview
        $detached = Invoke-EditionCli $custom @('--timeout','180','--no-start','config','--remove-placeholders',$review.inventorySha256,'--confirm')
        if ($detached.removalState -ne 'Disconnected') { throw 'Missing disconnect receipt.' }
        Wait-EditionHostExit $custom
        if ((Invoke-ShellCheck $custom) -cne 'Absent') { throw 'Registration remained before MSI removal.' }
    }
    $evidence.phase = 'Remove the disconnected edition'
    Invoke-InstallerTransaction x $custom.Installed.ProductCode
    $evidence.phase = 'Measure direct removal before fixture cleanup'
    $report.packageAbsent = !(Get-InstalledEdition $custom)
    $report.registrationKeysAfter = Get-EditionRegistrationCount $custom
    if ($report.registrationKeysAfter -or (Get-EditionRegistrationCount $standard) -ne $standardKeys) {
        throw 'Custom removal left a registration or changed the standard registration.'
    }
    $report.customHandlersAfter = Assert-EditionHandlers $custom absent
    $report.standardHandlersRetained = Assert-EditionHandlers $standard present
    $report.aliasAbsent = !(Test-Path -LiteralPath $custom.AliasPath)
    $report.remainingDataRoots = @($roots | Where-Object { Test-Path -LiteralPath $_ }).Count
    $report.hostExited = !(Get-Process -Id $custom.HostId -ErrorAction SilentlyContinue)
    $report.remoteUnchanged = !(Compare-Object $before @(Get-RemoteInventory $remote))
    $report.otherEditionLive = (Get-EditionHost $standard) -eq $standard.HostId -and (Invoke-ShellCheck $standard) -ceq 'Present'
    $report.shell = Invoke-ShellCheck $custom
    $report.rootStillReparsePoint = ([IO.File]::GetAttributes($rootPath) -band [IO.FileAttributes]::ReparsePoint) -ne 0
    $report.remainingReparseEntries = @(Get-ChildItem -LiteralPath $rootPath -Recurse -Force |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } | ForEach-Object {
            [ordered]@{
                relativePath=[IO.Path]::GetRelativePath($rootPath, $_.FullName)
                directory=$_.PSIsContainer
                attributes=[string]$_.Attributes
            }
        })
    $report.remainingReparsePoints = [int]$report.rootStillReparsePoint + $report.remainingReparseEntries.Count
    $report.residentPreserved = (Test-Path -LiteralPath $managed) -and [IO.File]::ReadAllText($managed) -ceq $content
    $report.streamPreserved = (Test-Path -LiteralPath $stream) -and
        (Get-FileHash -LiteralPath $stream).Hash -ceq $mediaHashes['stream.bin']
    $report.pendingPreserved = $RemovalScenario -in 'running','remount','release','prepared' -or
        ((Test-Path -LiteralPath $dirty) -and [IO.File]::ReadAllText($dirty) -ceq $pending)
    if (!$report.packageAbsent -or !$report.aliasAbsent -or !$report.hostExited -or !$report.remoteUnchanged -or
        !$report.otherEditionLive -or $report.shell -cne 'Absent' -or $report.remainingReparsePoints -or
        $report.remainingDataRoots -ne 1 -or !$report.residentPreserved -or !$report.streamPreserved -or !$report.pendingPreserved) {
        throw 'Direct removal did not preserve user data and clear managed state.'
    }
    $evidence.phase = 'Verify ordinary directory access after package removal'
    $report.rootAccess = Test-RemovedDirectory $rootPath
    $report.deploymentAccess = Test-RemovedDirectory $mediaRoot
    if (!$report.rootAccess.deleted -or !$report.deploymentAccess.deleted) {
        throw 'A retained directory still restricts ordinary namespace operations after removal.'
    }
    $report.originalAccessDescriptorsRetained = $rootAcl.Sddl -ceq (Get-Acl -LiteralPath $rootPath).Sddl -and
        $deploymentAcl.Sddl -ceq (Get-Acl -LiteralPath $mediaRoot).Sddl -and
        $residentAcl -ceq (Get-Acl -LiteralPath $managed).Sddl
    if (!$report.originalAccessDescriptorsRetained) { throw 'Removal changed a retained user access descriptor.' }
    if ($report.partialBeforeRemoval) {
        $partialPath = Join-Path $mediaRoot 'notes.txt'
        $report.partialAfterRemoval = if (Test-Path -LiteralPath $partialPath) {
            if ((Get-FileHash -LiteralPath $partialPath).Hash -cne $mediaHashes['notes.txt']) {
                throw 'Direct removal left truncated ordinary bytes at the partial file name.'
            }
            'Complete'
        } else { 'Removed' }
    }
}

# Reinstall must retain the catalog and the user's explicit disconnect decision.
function Test-PopulatedReinstall {
    $report = $evidence.directRemoval
    $evidence.phase = 'Reinstall over retained files and a disconnected catalog'
    $retained = @(Get-RemoteInventory $rootPath)
    $originals = @(Get-RemoteInventory $source)
    if (!$retained.Count -or (Get-FileHash -LiteralPath $upgrade.FullName).Hash -cne $upgradeHash) {
        throw 'Missing retained data or original MSI.'
    }
    Invoke-InstallerTransaction i $upgrade.FullName
    $custom.Installed = Get-InstalledEdition $custom
    $paused = Invoke-EditionCli $custom @('--timeout','120','config')
    if ($paused.removalState -cne 'Disconnected' -or (Invoke-ShellCheck $custom) -cne 'Absent') {
        throw 'Reinstallation silently reconnected a retired root.'
    }
    $extra = Join-Path $mediaRoot 'review-on-reinstall.txt'
    [IO.File]::WriteAllText($extra,'local only')
    $review = (Invoke-EditionCli $custom @('--no-start','config','--preview-removal')).detachedReview
    if ($review.conflictCount -ne 1 -or $review.conflicts[0].reason -ne 'Added' -or
        $review.conflicts[0].relativePath -cne "$directLabel/review-on-reinstall.txt" -or
        (Compare-Object $originals @(Get-RemoteInventory $source))) { throw 'Detached file was not isolated.' }
    [IO.File]::Move($extra, (Join-Path $scratch 'retained-local-copy.txt'))
    if (Compare-Object $retained @(Get-RemoteInventory $rootPath)) { throw 'Reinstall changed user files.' }
    $report.retainedDirectoryHeldForReview = $true
    $null = Invoke-EditionCli $custom @('--timeout','180','config','--remount','--confirm')
    $evidence.phase = 'Start and verify the reinstalled Host after remount'
    $resumed = Invoke-EditionCli $custom @('--timeout','120','host','start')
    Assert-EditionProcess $custom $resumed.processId 'host\MirrorPulse.Host.exe'
    $custom.HostId = $resumed.processId
    Wait-DirectHostAdmission 'reinstallObservation'
    Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
    $evidence.phase = 'Remove the standard edition while reinstalled custom stays live'
    Stop-EditionFromWindow $standard
    $evidence.phase = 'Disconnect the empty standard root while custom stays live'
    $standard.HostId = (Invoke-EditionCli $standard @('--timeout','120','host','start')).processId
    $ready = Wait-EditionReady $standard ([DateTime]::UtcNow.AddSeconds(60)) -WaitForAdmission
    if ($ready -ne $standard.HostId) { throw 'Unexpected standard session before reverse uninstall.' }
    $summary = Invoke-EditionCli $standard @('--no-start','config')
    if (@(Get-ChildItem -Force -LiteralPath $summary.syncRootPath).Count) {
        throw 'Reverse uninstall requires a physically empty standard folder.'
    }
    $evidence.phase = 'Verify empty-root disconnect before reverse uninstall'
    $disconnected = Invoke-EditionCli $standard @('--no-start','config','--unregister-empty-root','--confirm')
    Wait-EditionHostExit $standard
    if ($disconnected.unregisteredHostProcessId -ne $standard.HostId -or (Invoke-ShellCheck $standard) -cne 'Absent') {
        throw 'The standard edition did not disconnect its own empty root.'
    }
    Invoke-InstallerTransaction x $standard.Installed.ProductCode
    $report.standardHandlersAfter = Assert-EditionHandlers $standard absent
    $report.customHandlersReinstalled = Assert-EditionHandlers $custom present
    if ((Get-InstalledEdition $standard) -or (Test-Path -LiteralPath $standard.AliasPath) -or
        (Get-EditionRegistrationCount $standard) -or (Invoke-ShellCheck $standard) -cne 'Absent' -or
        (Get-EditionHost $custom) -ne $custom.HostId -or (Invoke-ShellCheck $custom) -cne 'Present' -or
        (Compare-Object $originals @(Get-RemoteInventory $source))) {
        throw 'Reverse uninstall disturbed the retained edition or source files.'
    }
    $report.reverseDirectRemoval = $true
}

function Test-RetiredDeploymentRefusal {
    # Inspection is read-only. Confirmation requires an admitted Worker for every root.
    $review = (Invoke-EditionCli $standard @('--no-start','config','--preview-removal')).removalPreview
    if ($review.inventorySha256 -notmatch '^[0-9a-fA-F]{64}$') { throw 'Missing disabled inventory digest.' }
    $evidence.phase = 'Confirm disabled deployment refusal without stopping the standard Host'
    $refusal = & $standard.AliasPath --json --no-start config --remove-placeholders $review.inventorySha256 --confirm 2>&1
    if (!$LASTEXITCODE -or ($refusal | Out-String | ConvertFrom-Json).code -cne 'mp.registration.Preview' -or
        (Get-EditionHost $standard) -ne $standard.HostId -or (Invoke-ShellCheck $standard) -cne 'Present') {
        throw 'Disabled deployment confirmation must fail without affecting the original session.'
    }
    $pending = @((Invoke-EditionCli $standard @('--no-start','status')).instances)
    if ($pending.Count -ne 24 -or @($pending | Where-Object enabled).Count -or
        (Compare-Object $rows.instanceId $pending.instanceId)) { throw 'Unexpected long-list inventory.' }
    $evidence.longList.disabledConfirmationRefused = $true
    $evidence.phase = 'Retire the disabled long-list fixtures and verify retained folders block empty-root removal'
    foreach ($row in $pending) {
        $null = Invoke-EditionCli $standard @('--no-start','instance','remove','--instance-id',$row.instanceId,'--confirm')
    }
    $empty = Invoke-EditionCli $standard @('--no-start','adapter','list')
    if (@($empty.instances).Count -or @($empty.roots).Count) { throw 'The standard catalog still has deployments.' }
    $summary = Invoke-EditionCli $standard @('--no-start','config')
    $before = @(Get-ChildItem -Force -LiteralPath $summary.syncRootPath | Select-Object -ExpandProperty Name)
    if (!$before.Count) { throw 'The retirement fixture did not retain any entries.' }
    $null = & $standard.AliasPath --json --no-start config --unregister-empty-root --confirm 2>&1
    $exitCode = $LASTEXITCODE
    $after = @(Get-ChildItem -Force -LiteralPath $summary.syncRootPath | Select-Object -ExpandProperty Name)
    if (!$exitCode -or (Compare-Object $before $after) -or (Get-EditionHost $standard) -ne $standard.HostId -or
        (Invoke-ShellCheck $standard) -cne 'Present') { throw 'A nonempty retired root was disturbed.' }
    $evidence.longList.retainedEntriesAfterRefusal = $after.Count
}
