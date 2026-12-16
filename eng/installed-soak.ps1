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
        startedUtc=[DateTimeOffset]::UtcNow; hostPackage=$Edition.Installed.PackageFullName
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
        $name = "soak-$cycle.txt"
        $file = Join-Path $Directory $name
        $remote = Join-Path $Origin $name
        $sample = [ordered]@{ number=$cycle; startedSeconds=$start; oldHost=$Edition.HostId; crash=($cycle % 2 -eq 1) }
        $manifest.cycles.Add($sample)
        $null = Invoke-EditionCli $Edition @('--no-start','instance','disable','--instance-id',$Id)
        $null = Wait-SoakState $Edition $Id $false $false
        # The deployment directory is protected. Use the product import operation to create a managed file.
        $inputFile = Join-Path $scratch "offline-input-$cycle.txt"
        [IO.File]::WriteAllText($inputFile, "Offline change $cycle for $sourceSha")
        $hashes[$name] = (Get-FileHash -LiteralPath $inputFile).Hash
        $label = Split-Path -Leaf $Directory
        $parent = Invoke-EditionCli $Edition @('--no-start','namespace','member','inspect',$label,'--directory')
        $prepared = Invoke-EditionCli $Edition @('--no-start','namespace','member','prepare-import',$parent.memberId,$name,$inputFile)
        $sample.operationId = $prepared.operationId
        $null = Invoke-EditionCli $Edition @('--no-start','namespace','member','import',$prepared.operationId)
        if ((Get-FileHash -LiteralPath $file).Hash -cne $hashes[$name]) { throw 'Offline import changed bytes.' }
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
        if ($sample.newHost -eq $sample.oldHost -or (Test-Path -LiteralPath $remote) -or
            (Get-FileHash -LiteralPath $file).Hash -cne $sample.sha256) { throw 'Offline change did not survive restart.' }
        Assert-ResidentMedia $Media $Origin $Directory
        Save-SoakCheckpoint 'Restart verified'
        $null = Invoke-EditionCli $Edition @('--no-start','instance','enable','--instance-id',$Id)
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
