# Called only inside the disposable, package-identity-verified Windows ARM64 installation.
function Get-SoakCacheUsage($Edition) {
    $roots = @(foreach ($dataRoot in Get-EditionDataRoots $Edition) {
        $path = Join-Path $dataRoot 'adapters/instances'
        if (Test-Path -LiteralPath $path -PathType Container) { $path }
    })
    if (!$roots.Count) { throw 'No installed deployment cache found.' }
    $files = @(Get-ChildItem -LiteralPath $roots -File -Recurse -Force -ErrorAction Stop)
    $bytes = [long](($files | Measure-Object Length -Sum).Sum)
    if ($bytes -gt 64MB -or $files.Count -gt 128) { throw 'Quiescent session storage exceeded the fixture budget.' }
    @{ bytes=$bytes; files=$files.Count }
}

function Wait-SoakState($Edition, [string]$Id, [bool]$Online, [bool]$Queued) {
    $limit = [Diagnostics.Stopwatch]::StartNew()
    do {
        $state = Invoke-EditionCli $Edition @('--no-start', 'status')
        $instance = @($state.instances | Where-Object instanceId -CEQ $Id)
        if ($instance.Count -ne 1 -or $state.pendingUploadConflicts -ne 0 -or $state.pendingRemoteConflicts -ne 0) {
            $detail = "Instances=$($instance.Count) Upload=$($state.pendingUploadConflicts) Remote=$($state.pendingRemoteConflicts) Pending=$($state.pendingUploads) Online=$Online Queued=$Queued"
            Write-Host $detail
            $conflicts = Invoke-EditionCli $Edition @('--no-start','conflict','list')
            $conflicts.items | Select-Object -First 10 kind,reason,relativePath,errorCode | Format-Table | Out-Host
            foreach ($root in Get-EditionDataRoots $Edition) {
                $log = [IO.FileInfo]::new((Join-Path $root 'logs/remote-poll/mirrorpulse.log'))
                if (!$log.Exists -or $log.Length -gt 4MB -or $log.LinkTarget -or $log.Directory.LinkTarget) { continue }
                foreach ($line in Get-Content -LiteralPath $log.FullName -Tail 12) {
                    try { $event = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
                    if ($event.Code -ceq 'RemotePollRevision' -and $event.Fields.pollRevision -cmatch '^[A-Za-z]{1,32}$') {
                        Write-Host "Poll revision check: $($event.Fields.pollRevision)"
                    }
                }
            }
            throw "Soak invariant failed. $detail"
        }
        if ($instance[0].enabled -eq $Online -and [bool]$instance[0].workerConnected -eq $Online -and
            $null -ne $state.pendingUploads -and ($state.pendingUploads -gt 0) -eq $Queued) {
            return $state.pendingUploads
        }
        Start-Sleep -Milliseconds 750
    } while ($limit.Elapsed.TotalSeconds -lt 90)
    throw "Soak state timeout. Online=$Online Queued=$Queued Pending=$($state.pendingUploads)"
}

function Invoke-InstalledSoak($Edition, $Peer, [string]$Id, [string]$Directory, [string]$Origin, $Media, [string]$Report) {
    if ($env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'ARM64' -or $env:GITHUB_ACTIONS -cne 'true' -or
        $Edition.Fixture -cne 'custom' -or !$Id -or $Media.Count -ne 1 -or $Media[0].Name -cne 'edition-file.txt') { throw 'Invalid soak environment.' }
    $null = Wait-SoakState $Edition $Id $true $false
    $baseline = Get-SoakCacheUsage $Edition
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $manifest = [ordered]@{
        schemaVersion=1; sourceSha=$sourceSha; runId=$env:GITHUB_RUN_ID; attempt=$env:GITHUB_RUN_ATTEMPT
        startedUtc=[DateTimeOffset]::UtcNow; hostPackage=$Edition.Installed.ProductCode
        adapterSha256=$DirectLocalPackageSha256; architecture=$env:RUNNER_ARCH; minimumSeconds=7200
        baseline=$baseline; cycles=[Collections.Generic.List[object]]::new(); verified=$false
    }
    function Save-SoakCheckpoint([string]$Phase) {
        $manifest.phase = $Phase
        $manifest.elapsedSeconds = [math]::Floor($timer.Elapsed.TotalSeconds)
        [IO.File]::WriteAllText("$Report.tmp", ($manifest | ConvertTo-Json -Depth 7))
        [IO.File]::Move("$Report.tmp", $Report, $true)
    }
    $hashes = @{}
    Save-SoakCheckpoint 'Ready'
    do {
        $cycle = $manifest.cycles.Count + 1
        $start = $timer.Elapsed.TotalSeconds
        # Keep a stable working set after initial imports. Repeated edits must retain
        # the prior remote bytes until reconnect, including across abrupt Host exits.
        $slot = (($cycle - 1) % 9) + 1
        $name = "soak-$slot.txt"
        $previous = $hashes[$name]
        $file = Join-Path $Directory $name
        $remote = Join-Path $Origin $name
        $sample = [ordered]@{ number=$cycle; startedSeconds=$start; oldHost=$Edition.HostId; crash=($cycle % 2 -eq 1) }
        $sample.file = $name
        $sample.previousSha256 = $previous
        $manifest.cycles.Add($sample)
        $null = Invoke-EditionCli $Edition @('--no-start','instance','disable','--instance-id',$Id)
        $null = Wait-SoakState $Edition $Id $false $false
        $bytes = [Text.Encoding]::UTF8.GetBytes(('Offline change {0:D6} for {1}' -f $cycle,$sourceSha))
        $hashes[$name] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
        if (!$previous) {
            $inputFile = Join-Path $scratch "offline-input-$cycle.txt"
            [IO.File]::WriteAllBytes($inputFile, $bytes)
            $label = Split-Path -Leaf $Directory
            $parent = Invoke-EditionCli $Edition @('--no-start','namespace','member','inspect',$label,'--directory')
            $prepared = Invoke-EditionCli $Edition @('--no-start','namespace','member','prepare-import',$parent.memberId,$name,$inputFile)
            $sample.operationId = $prepared.operationId
            $null = Invoke-EditionCli $Edition @('--no-start','namespace','member','import',$prepared.operationId)
        } else {
            if ((Get-FileHash -LiteralPath $file).Hash -cne $previous -or
                (Get-FileHash -LiteralPath $remote).Hash -cne $previous -or $previous -ceq $hashes[$name]) {
                throw 'The offline edit did not start from the accepted version.'
            }
            $writer = [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::Read)
            try {
                if ($writer.Length -ne $bytes.Length) { throw 'Expected a same-length overwrite.' }
                $writer.Write($bytes, 0, $bytes.Length)
                $writer.Flush($true)
            } finally { $writer.Dispose() }
        }
        if ((Get-FileHash -LiteralPath $file).Hash -cne $hashes[$name]) { throw 'Offline change did not retain its bytes.' }
        $sample.sha256 = $hashes[$name]
        $sample.beforeRestart = Wait-SoakState $Edition $Id $false $true
        Save-SoakCheckpoint 'Offline change committed'
        if ($sample.crash) {
            $process = [Diagnostics.Process]::GetProcessById($Edition.HostId)
            try {
                if ((Get-EditionHost $Edition) -ne $process.Id -or $process.HasExited) { throw 'Unexpected soak Host identity.' }
                $process.Kill()
                if (!$process.WaitForExit(15000)) { throw 'The test Host did not exit.' }
            } finally { $process.Dispose() }
            $action = 'start'
        } else {
            $action = 'restart'
        }
        # Allow the CLI to observe this exact launch through the full journal recovery window.
        $launch = Invoke-EditionCli $Edition @('--timeout','120','host',$action)
        $sample.launchSeconds = $timer.Elapsed.TotalSeconds - $start
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
        do {
            $life = Invoke-EditionCli $Edition @('--no-start','host','status')
            if ($life.processId -ne $launch.processId -or $life.processId -eq $sample.oldHost) {
                throw 'The recovery Host changed during startup.'
            }
            if ($life.state -ceq 'Running') { break }
            Start-Sleep -Milliseconds 400
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        $Edition.HostId = Get-EditionHost $Edition
        $sample.newHost = $Edition.HostId
        $sample.afterRestart = Wait-SoakState $Edition $Id $false $true
        $remoteUnchanged = if ($previous) { (Get-FileHash -LiteralPath $remote).Hash -ceq $previous }
            else { !(Test-Path -LiteralPath $remote) }
        if ($sample.newHost -eq $sample.oldHost -or !$remoteUnchanged -or
            (Get-FileHash -LiteralPath $file).Hash -cne $sample.sha256) { throw 'Offline change did not survive restart.' }
        Assert-ResidentMedia $Media $Origin $Directory
        Save-SoakCheckpoint 'Restart verified'
        try {
            $null = Invoke-EditionCli $Edition @('--no-start','instance','enable','--instance-id',$Id)
        } catch {
            $sample.enableFailure = $true
            Save-SoakCheckpoint 'Enable failed'
            $snapshot = Invoke-EditionCli $Edition @('--no-start','status')
            $snapshot | Select-Object pendingUploads,pendingUploadConflicts,pendingRemoteConflicts | Format-List | Out-Host
            $snapshot.instances | Where-Object instanceId -CEQ $Id |
                Select-Object enabled,workerConnected,state,errorCode | Format-List | Out-Host
            throw
        }
        $sample.afterRecovery = Wait-SoakState $Edition $Id $true $false
        foreach ($item in $hashes.Keys) {
            foreach ($folder in $Directory,$Origin) {
                if ((Get-FileHash -LiteralPath (Join-Path $folder $item)).Hash -cne $hashes[$item]) {
                    throw "Recovered content changed for $item."
                }
            }
        }
        # Include a complete remote observation before the next disconnect.
        $null = Invoke-EditionCli $Edition @('--no-start','sync','refresh','--force','--wait')
        $sample.afterRefresh = Wait-SoakState $Edition $Id $true $false
        $sample.cache = Get-SoakCacheUsage $Edition
        if ($sample.cache.bytes -gt $baseline.bytes + 8MB -or $sample.cache.files -gt $baseline.files + 8) {
            throw 'Session storage did not return to its steady state.'
        }
        if ((Get-EditionHost $Peer) -ne $Peer.HostId) { throw 'Soak disturbed the other edition.' }
        $sample.completedSeconds = $timer.Elapsed.TotalSeconds
        Save-SoakCheckpoint 'Recovered'
        Write-Host "Soak cycle $cycle recovered at $($manifest.elapsedSeconds) seconds."
        if ($cycle -lt 8) { continue }
        $delay = [math]::Min($start + 120, 7200) - $timer.Elapsed.TotalSeconds
        if ($delay -gt 0) { Start-Sleep -Seconds $delay }
    } while ($timer.Elapsed.TotalSeconds -lt 7200)
    $null = Wait-SoakState $Edition $Id $true $false
    if ($manifest.cycles.Count -lt 30) { throw 'Too few completed fault cycles.' }
    $manifest.verified = $true
    Save-SoakCheckpoint 'Complete'
    @{ cycles=$manifest.cycles.Count; elapsedSeconds=$manifest.elapsedSeconds; verified=$true }
}
