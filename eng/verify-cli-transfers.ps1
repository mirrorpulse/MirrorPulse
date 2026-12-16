[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-arm64',
    [Parameter(Mandatory)][string]$PackagePath,
    [string]$WebDavPackagePath,
    [string]$SmbPackagePath,
    [string]$LegacySourcePackagePath,
    [switch]$VerifyDirectoryTransfer,
    [switch]$VerifyPreparedTransferReenable,
    [switch]$VerifyRemoteSyncRecovery,
    [switch]$VerifyResidentRemoteSync,
    [ValidateSet('update', 'move', 'delete')][string]$ResidentOperation = 'update',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [Parameter(Mandatory)][string]$EvidencePath
)

$ErrorActionPreference = 'Stop'
if ($env:MIRRORPULSE_NATIVE_TEST -cne '1') { throw 'The CLI transfer fixture requires an explicitly enabled disposable native test environment.' }
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$sourceSha = (& git -C $repository rev-parse HEAD | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceSha -cnotmatch '\A[0-9a-f]{40}\z' -or ($env:GITHUB_SHA -and $sourceSha -cne $env:GITHUB_SHA)) { throw 'The actual CLI transfer source commit could not be bound.' }
. (Join-Path $PSScriptRoot 'cli-integration-failure-policy.ps1')
. (Join-Path $PSScriptRoot 'cli-transfer-evidence-policy.ps1')
. (Join-Path $PSScriptRoot 'cli-transfer-failure-observations.ps1')
. (Join-Path $PSScriptRoot 'cli-transfer-poll-recovery.ps1')
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('MirrorPulse-cli-transfer-' + [guid]::NewGuid().ToString('N'))
$sync = Join-Path $fixture 'sync'; $data = Join-Path $fixture 'data'
$evidenceFile = [IO.Path]::GetFullPath($EvidencePath)
$smb = ![string]::IsNullOrWhiteSpace($SmbPackagePath)
if ($smb -and ($WebDavPackagePath -or $VerifyRemoteSyncRecovery -or $VerifyResidentRemoteSync -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted')) {
    throw 'The SMB transfer fixture requires its own disposable hosted runner scenario.'
}
$crossPackage = $smb -or ![string]::IsNullOrWhiteSpace($WebDavPackagePath)
$secondPackage = if ($smb) { $SmbPackagePath } else { $WebDavPackagePath }
$targetKey = if ($smb) { 'smb' } elseif ($crossPackage) { 'webdav' } else { 'local' }
$ownedShare = $null
$legacySource = -not [string]::IsNullOrWhiteSpace($LegacySourcePackagePath)
if ($VerifyDirectoryTransfer -and $crossPackage) { throw 'The CLI directory command fixture requires two Local instances.' }
if ($VerifyPreparedTransferReenable -and $crossPackage) { throw 'The prepared file reenable fixture requires two Local instances.' }
if ($VerifyResidentRemoteSync -and ($VerifyRemoteSyncRecovery -or $VerifyDirectoryTransfer -or $VerifyPreparedTransferReenable -or $legacySource)) {
    throw 'The resident remote sync fixture runs independently of transfer and restart scenarios.'
}
if ($legacySource -and ($crossPackage -or $VerifyPreparedTransferReenable)) { throw 'Select the signed Local protocol-switch fixture independently.' }
$schemaVersion = if ($smb) { 4 } elseif ($crossPackage) { 3 } else { 2 }
$originalsName = if ($VerifyResidentRemoteSync) { [IO.Path]::GetFileNameWithoutExtension($evidenceFile) + '.originals' }
    elseif ($smb) { 'cli-smb.originals' } elseif ($crossPackage) { 'cli-cross-package.originals' } else { 'cli-transfers.originals' }
$originals = Join-Path ([IO.Path]::GetDirectoryName($evidenceFile)) $originalsName
New-Item -ItemType Directory -Path $originals -Force | Out-Null
$savedEnvironment = @{}
foreach ($name in @('MIRRORPULSE_DATA_ROOT', 'MIRRORPULSE_SYNC_ROOT', 'MIRRORPULSE_HOST_PATH', 'MIRRORPULSE_DEVELOPER_MODE')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$script:transferCli = $null; $script:transferProbe = $null; $script:ownedTransferHost = $false
$script:webDavProcess = $null
$script:legacyRestore = $null
$primaryFailure = $null; $phase = 'Setup'; $report = $null
$cases = [Collections.Generic.List[object]]::new()
$directoryCase = $null
$directoryOperation = if ($VerifyDirectoryTransfer) { [guid]::NewGuid().ToString('D') } else { $null }

function Invoke-TransferCli {
    param([Parameter(Mandatory)][AllowEmptyString()][string[]]$Arguments, [switch]$AllowPending)
    $invocation = @('--developer-mode') + $Arguments
    $output = (& $script:transferCli @invocation 2>&1 | Out-String).Trim()
    if (($LASTEXITCODE -ne 0 -and !($AllowPending -and $LASTEXITCODE -eq 11)) -or [string]::IsNullOrWhiteSpace($output)) {
        throw "The synthetic transfer CLI failed: $($Arguments -join ' '): $output"
    }
    $result = $output | ConvertFrom-Json
    if ($result.kind -cne 'result') { throw 'The transfer CLI returned an unexpected envelope.' }
    return $result
}

function Wait-TransferHostStopped {
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(15)
    do {
        & $script:transferCli --json --developer-mode --no-start host status 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'The synthetic transfer Host did not stop within its lifecycle budget.'
}

function Invoke-TransferProbe {
    param([Parameter(Mandatory)][ValidateSet('audit', 'cleanup', 'failure-observation')][string]$Mode)
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $probeArgument = if ($Mode -ceq 'failure-observation' -and $VerifyResidentRemoteSync -and $ResidentOperation -ceq 'delete') {
        '--observe-cli-transfer-resident-delete'
    } elseif ($Mode -ceq 'failure-observation') { '--observe-cli-transfer-failure' } else { "--$Mode-cli-transfer-fixture" }
    foreach ($argument in @($script:transferProbe, $probeArgument, $fixture)) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync(); $errorOutput = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) { throw "The stopped transfer $Mode oracle timed out." }
        if ($process.ExitCode -ne 0) { throw "The stopped transfer $Mode oracle rejected its fixture: $($errorOutput.GetAwaiter().GetResult())" }
        return ($output.GetAwaiter().GetResult() | ConvertFrom-Json)
    } finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

function Read-TransferHash {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Stop-TransferWebDav {
    if ($null -eq $script:webDavProcess) { return }
    $process = $script:webDavProcess; $script:webDavProcess = $null
    try {
        if ($process.HasExited) { throw 'The owned WebDAV fixture stopped before its explicit shutdown.' }
        $process.StandardInput.WriteLine('stop'); $process.StandardInput.Flush()
        if (-not $process.WaitForExit(15000) -or $process.ExitCode -ne 0) { throw 'The owned WebDAV fixture did not stop successfully.' }
        $script:webDavErrors.GetAwaiter().GetResult() | Out-Null
        Write-TransferOriginal -Name 'webdav-server' -Value (Get-Content -Raw -LiteralPath (Join-Path $fixture 'webdav-server.json') | ConvertFrom-Json)
    } finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

function Wait-TransferHash {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Expected,
        [TimeSpan]$MaximumWait = [TimeSpan]::FromSeconds(30))
    $deadline = [DateTimeOffset]::UtcNow + $MaximumWait
    do {
        try {
            if ((Test-Path -LiteralPath $Path -PathType Leaf) -and (Read-TransferHash $Path) -ieq $Expected) { return }
        } catch [IO.IOException] {
            # An in-flight conditional upload can replace the file between the
            # existence check and hash, or temporarily exclude the read.
            # Keep the original deadline and whole-file hash requirement; other
            # I/O failures retain their original error instead of becoming waits.
            if ($_.Exception.HResult -notin @(-2147024894, -2147024893, -2147024864, -2147024863)) { throw }
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw ('The actual transfer or later user write did not produce its expected complete source bytes. Phase=' + $phase + '; exists=' + (Test-Path -LiteralPath $Path) + '.')
}

function Assert-TransferRootsReady {
    $result = Invoke-TransferCli @('--json', '--no-start', 'root', 'list')
    foreach ($route in $script:transferRoutes) {
        $actual = @($result.data | Where-Object { $_.root.rootId -ceq $route.rootId })
        if ($actual.Count -ne 1 -or $actual[0].namespaceReady -ne $true -or $actual[0].syncState -cne 'Active' -or
            $null -ne $actual[0].namespaceRecoveryOperationId -or $null -ne $actual[0].namespaceRecoveryCode) {
            throw 'The current Host did not freshly admit every original transfer root.'
        }
    }
}

function Wait-TransferWorkersConnected {
    param([string]$DisabledInstanceId)
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
    do {
        $status = (Invoke-TransferCli @('--json', '--no-start', 'status')).data
        $states = @($status.instances | Where-Object { $_.instanceId -cin $script:transferRoutes.instanceId })
        $unexpected = @($states | Where-Object {
            $enabled = $_.instanceId -cne $DisabledInstanceId
            $_.enabled -ne $enabled -or $_.workerConnected -ne $enabled
        })
        if ($states.Count -eq 2 -and $unexpected.Count -eq 0) {
            if ($VerifyRemoteSyncRecovery) {
                foreach ($state in $states) {
                    $deployment = $state.deployment
                    if ($state.enabled) {
                        if ($deployment.desiredState -cne 'Enabled' -or $deployment.effectiveState -cne 'Connected' -or
                            -not $deployment.workerSessionId -or $deployment.effectiveVersion -cne $deployment.desiredVersion -or
                            $deployment.effectiveInstallId -cne $deployment.desiredInstallId) {
                            throw 'The live signed Worker is missing its actual deployment identity or version.'
                        }
                    } elseif ($deployment.desiredState -cne 'Disabled' -or $deployment.effectiveState -cne 'Stopped' -or
                        $deployment.workerSessionId -or $deployment.effectiveVersion -or $deployment.reason -cne 'Disabled') {
                        throw 'The stopped deployment reported an effective Worker.'
                    }
                }
                $connectedSessions = @($states | Where-Object enabled | ForEach-Object { $_.deployment.workerSessionId })
                if (@($connectedSessions | Select-Object -Unique).Count -ne $connectedSessions.Count) {
                    throw 'The two deployments reported the same Worker session.'
                }
            }
            if ($DisabledInstanceId) { return $states | Select-Object instanceId, enabled, workerConnected, deployment }
            return
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'The actual signed transfer Workers did not reach the requested enabled and connected state.'
}

function Get-TransferWorkerBindings {
    param([Parameter(Mandatory)][object[]]$Installations, [int]$ExpectedCount = 2, [string]$FrameworkDependentInstallId)
    $bindings = [Collections.Generic.List[object]]::new()
    foreach ($process in Get-Process) {
        try {
            $executable = $process.MainModule.FileName
            if ([string]::IsNullOrWhiteSpace($executable)) { continue }
            $owners = @($Installations | Where-Object { $executable.StartsWith(([IO.Path]::GetFullPath($_.installationDirectory).TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase) })
            if ($owners.Count -eq 0) { continue }
            if ($owners.Count -ne 1) { throw 'The actual Worker executable has ambiguous installation ownership.' }
            $modules = @($process.Modules | Where-Object ModuleName -ieq 'coreclr.dll')
            if ($modules.Count -ne 1 -or ($owners[0].installId -cne $FrameworkDependentInstallId -and
                $modules[0].FileName -ine (Join-Path ([IO.Path]::GetDirectoryName($executable)) 'coreclr.dll'))) {
                throw 'The actual signed Worker did not load its private payload runtime.'
            }
            $bindings.Add([ordered]@{processId=$process.Id;installId=$owners[0].installId;adapterId=$owners[0].adapterId})
        } catch [ComponentModel.Win32Exception] { } catch [InvalidOperationException] { }
        finally { $process.Dispose() }
    }
    if ($bindings.Count -ne $ExpectedCount -or @($bindings.installId | Select-Object -Unique).Count -ne [Math]::Min($ExpectedCount, $Installations.Count)) {
        throw 'The active Host did not run the expected processes from the exact signed installations.'
    }
    return $bindings.ToArray()
}

function Read-PreparedTransferObservation {
    param([string]$OperationId, [string]$SourceRoot, [string]$TargetRoot, [string]$SourceLocal,
        [string]$SourceRemote, [string]$TargetLocal, [string]$TargetRemote)
    [ordered]@{
        status=(Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'status', $OperationId)).data
        sourcePending=@((Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'list', $SourceRoot)).data.entries)
        targetPending=@((Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'list', $TargetRoot)).data.entries)
        sourceLocalSha256=(Read-TransferHash $SourceLocal);sourceRemoteSha256=(Read-TransferHash $SourceRemote)
        targetLocalMissing=!(Test-Path -LiteralPath $TargetLocal);targetRemoteMissing=!(Test-Path -LiteralPath $TargetRemote)
    }
}

function Write-TransferOriginal {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][object]$Value)
    $Value | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $originals ($Name + '.json')) -Encoding utf8
}

function Save-TransferFixtureMarker {
    $marker|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $fixture '.mp-cli-transfer-fixture.json') -Encoding utf8
}

function Invoke-PreparedTransferWhileDisabled {
    param([object]$Route, [object[]]$Installations, [object]$Prepared, [hashtable]$ObservationArguments,
        [string]$SourceSha256, [string]$Side)
    $observationName = 'prepared-disabled-' + $Side.ToLowerInvariant()
    Invoke-TransferCli @('--json', '--no-start', 'instance', 'disable', '--instance-id', $Route.instanceId) | Out-Null
    Invoke-TransferCli @('--json', 'host', 'restart') | Out-Null
    $states = @(Wait-TransferWorkersConnected -DisabledInstanceId $Route.instanceId)
    $workers = @(Get-TransferWorkerBindings -Installations $Installations -ExpectedCount 1)
    $hostProcess = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    $resume = (& $script:transferCli --developer-mode --json --no-start namespace transfer resume $Prepared.operationId 2>&1 | Out-String).Trim()
    $resumeExit = $LASTEXITCODE
    $response = $resume | ConvertFrom-Json
    $observation = Read-PreparedTransferObservation @ObservationArguments
    $attempt = [ordered]@{side=$Side;instanceId=$Route.instanceId;rootId=$Route.rootId;hostProcessId=$hostProcess;
        workerStates=$states;workers=$workers;resumeExitCode=$resumeExit;response=$response;observation=$observation}
    Write-TransferOriginal -Name $observationName -Value $attempt
    if ($resumeExit -eq 0 -or $response.kind -cne 'error' -or $response.exitCode -ne $resumeExit -or
        $response.code -cne 'mp.control.internalFailure') {
        throw 'The actual resume did not reject the original transfer while its selected instance was disabled.'
    }
    Assert-CliPreparedTransferObservation -Observation $observation -Prepared $Prepared -SourceSha256 $SourceSha256
    Invoke-TransferCli @('--json', '--no-start', 'instance', 'enable', '--instance-id', $Route.instanceId) | Out-Null
    return $attempt
}

function Invoke-PreparedTransferWithLegacySource {
    param([object]$Route, [object]$ModernInstallation, [object]$Prepared, [hashtable]$ObservationArguments,
        [string]$SourceSha256, [string]$LegacyPackage)

    $legacyReceipt=(Invoke-TransferCli @('--json','--no-start','adapter','install','--package',$LegacyPackage)).data
    $legacyId=$legacyReceipt.installedAdapterId
    if (!$legacyId -or $legacyId -ceq $ModernInstallation.installId) { throw 'The original signed source and the legacy package require different installation IDs.' }
    $legacyDigest=Read-TransferHash $LegacyPackage
    $marker.legacySourceInstallId=$legacyId
    $marker.legacySourcePackageSha256=$legacyDigest
    Save-TransferFixtureMarker
    $script:legacyRestore=[ordered]@{instanceId=$Route.instanceId;modernId=$ModernInstallation.installId;legacyId=$legacyId}
    Invoke-TransferCli @('--json','--no-start','instance','disable','--instance-id',$Route.instanceId)|Out-Null
    $disabled=(Invoke-TransferCli @('--json','--no-start','adapter','list')).data
    if (@($disabled.instances|Where-Object {$_.instanceId -ceq $Route.instanceId -and !$_.enabled}).Count -ne 1) {
        throw 'The original source must be disabled before selecting its legacy installation.'
    }
    Invoke-TransferCli @('--json','--no-start','instance','select-version','--instance-id',$Route.instanceId,'--install-id',$legacyId)|Out-Null
    Invoke-TransferCli @('--json','--no-start','instance','enable','--instance-id',$Route.instanceId)|Out-Null
    Invoke-TransferCli @('--json','host','restart')|Out-Null
    Wait-TransferWorkersConnected
    $selected=(Invoke-TransferCli @('--json','--no-start','adapter','list')).data
    $legacy=@($selected.installations|Where-Object installId -CEQ $legacyId)
    if ($legacy.Count -ne 1 -or !$legacy[0].isSigned -or $legacy[0].version -cne '0.1.3' -or $legacy[0].packageSha256 -ine $legacyDigest -or
        @($selected.instances|Where-Object {$_.instanceId -ceq $Route.instanceId -and $_.installId -ceq $legacyId -and $_.enabled}).Count -ne 1 -or
        @($selected.roots|Where-Object {$_.rootId -ceq $Route.rootId -and $_.instanceId -ceq $Route.instanceId -and $_.directoryName -ceq $Route.directoryName}).Count -ne 1) {
        throw 'The reenabled source must run the exact signed V1 package without replacing its original root or instance.'
    }
    $script:legacyRestore.legacyInstallation=$legacy[0]
    $workers=@(Get-TransferWorkerBindings -Installations @($ModernInstallation,$legacy[0]) -FrameworkDependentInstallId $legacyId)
    $hostProcessId=(Invoke-TransferCli @('--json','--no-start','host','status')).data.processId
    $raw=(& $script:transferCli --developer-mode --json --no-start namespace transfer resume $Prepared.operationId 2>&1 | Out-String).Trim()
    $resumeExitCode=$LASTEXITCODE
    $response=$raw|ConvertFrom-Json
    $observation=Read-PreparedTransferObservation @ObservationArguments
    $log=Get-Item -LiteralPath (Join-Path $data 'logs/transfers/mirrorpulse.log') -ErrorAction SilentlyContinue
    $routeFailures=@()
    if ($null -ne $log -and !$log.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        $routeFailures=@(Get-Content -LiteralPath $log.FullName -Tail 32|ForEach-Object {$_|ConvertFrom-Json}|Where-Object {
            $_.Code -ceq 'TransferCommandFailed' -and $_.Fields.operationId -ceq $Prepared.operationId -and $_.Fields.transferFailureBoundary -ceq 'RootRoute'
        })
    }
    $attempt=[ordered]@{sourceInstanceId=$Route.instanceId;sourceRootId=$Route.rootId;hostProcessId=$hostProcessId;
        legacyInstallId=$legacyId;legacyPackageSha256=$legacyDigest;workers=$workers;resumeExitCode=$resumeExitCode;
        response=$response;routeFailures=$routeFailures;observation=$observation}
    Write-TransferOriginal -Name 'prepared-legacy-source' -Value $attempt
    if (!$resumeExitCode -or $response.kind -cne 'error' -or $response.exitCode -ne $resumeExitCode -or
        $response.code -cne 'mp.control.internalFailure' -or $routeFailures.Count -ne 1) {
        throw 'Resuming the original transfer with the reenabled V1 source must fail at the retained route boundary.'
    }
    Assert-CliPreparedTransferObservation -Observation $observation -Prepared $Prepared -SourceSha256 $SourceSha256
    return $attempt
}

function Restore-ModernTransferSource {
    $restore=$script:legacyRestore
    Invoke-TransferCli @('--json','--no-start','instance','select-version','--instance-id',$restore.instanceId,'--install-id',$restore.modernId)|Out-Null
    Invoke-TransferCli @('--json','--no-start','instance','enable','--instance-id',$restore.instanceId)|Out-Null
    Invoke-TransferCli @('--json','host','restart')|Out-Null
    Wait-TransferWorkersConnected
    if ($null -ne $restore.legacyInstallation) {
        Get-TransferWorkerBindings -Installations @($restore.legacyInstallation) -ExpectedCount 0 -FrameworkDependentInstallId $restore.legacyId|Out-Null
    }
    $script:legacyRestore=$null
}

try {
    if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) { throw 'The exact signed Local package is missing.' }
    $phase = 'PackageContract'
    $package = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $PackagePath).Path)
    try {
        $entry = $package.GetEntry('manifest.json')
        if ($null -eq $entry -or $entry.Length -gt 1048576) { throw 'The Local package manifest is missing or exceeds its fixture limit.' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($manifest.adapterId -cne 'com.mirrorpulse.adapter.local' -or $manifest.protocol.minimum -ne 2 -or $manifest.protocol.maximum -ne 2 -or
            @($manifest.rootDefinitions).Count -ne 1 -or $manifest.rootDefinitions[0].key -cne 'local') {
            throw 'The current transfer fixture requires the actual Local V2 single-root manifest.'
        }
    } finally { $package.Dispose() }
    if ($legacySource) {
        $legacyPackage=(Resolve-Path -LiteralPath $LegacySourcePackagePath).Path
        if (!(Test-Path -LiteralPath ($legacyPackage+'.signature.json') -PathType Leaf)) { throw 'The V1 reference requires its original signature.' }
        $package=[IO.Compression.ZipFile]::OpenRead($legacyPackage)
        try {
            $entry=$package.GetEntry('manifest.json')
            if ($null -eq $entry -or $entry.Length -gt 1048576) { throw 'The signed V1 manifest is missing or too large.' }
            $reader=[IO.StreamReader]::new($entry.Open())
            try { $legacyManifest=$reader.ReadToEnd()|ConvertFrom-Json } finally { $reader.Dispose() }
            if ($legacyManifest.adapterId -cne 'com.mirrorpulse.adapter.local' -or $legacyManifest.version -cne '0.1.3' -or
                $legacyManifest.protocol.minimum -ne 1 -or $legacyManifest.protocol.maximum -ne 1 -or
                @($legacyManifest.rootDefinitions).Count -ne 1 -or $legacyManifest.rootDefinitions[0].key -cne 'local') {
                throw 'The reference must declare only the legacy Local V1 protocol and its original local root.'
            }
        }finally{ $package.Dispose() }
    }
    if ($crossPackage) {
        $package = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $secondPackage).Path)
        try {
            $entry = $package.GetEntry('manifest.json')
            if ($null -eq $entry -or $entry.Length -gt 1048576) { throw 'The second package manifest is missing or exceeds its fixture limit.' }
            $reader = [IO.StreamReader]::new($entry.Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($manifest.adapterId -cne ("com.mirrorpulse.adapter." + $targetKey) -or $manifest.protocol.minimum -ne 2 -or $manifest.protocol.maximum -ne 2 -or
                @($manifest.rootDefinitions).Count -ne 1 -or $manifest.rootDefinitions[0].key -cne $targetKey) {
                throw 'The cross-package fixture requires the selected V2 single-root manifest.'
            }
        } finally { $package.Dispose() }
    }
    $phase = 'Setup'
    New-Item -ItemType Directory -Path $sync, $data -Force | Out-Null
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $access = Get-Acl -LiteralPath $sync; $access.SetOwner($user.User); Set-Acl -LiteralPath $sync -AclObject $access
        if ((Get-Acl -LiteralPath $sync).GetOwner([Security.Principal.SecurityIdentifier]).Value -cne $user.User.Value) {
            throw 'The fresh synthetic anchor did not retain its current-user owner.'
        }
    } finally { $user.Dispose() }
    foreach ($key in @('left', 'right')) { New-Item -ItemType Directory -Path (Join-Path $fixture "source/$key") | Out-Null }
    $payloads = @{}
    foreach ($entry in @(@{name='forward.bin';side='left';length=32769}, @{name='reverse.bin';side='right';length=2097409})) {
        $bytes = [byte[]]::new($entry.length); [Random]::new($entry.length).NextBytes($bytes)
        $payloads[$entry.name] = $bytes
        [IO.File]::WriteAllBytes((Join-Path $fixture ('source/' + $entry.side + '/' + $entry.name)), $bytes)
    }
    if ($VerifyDirectoryTransfer) {
        $sourceDirectory = Join-Path $fixture 'source/left/transfer-tree/nested'
        New-Item -ItemType Directory -Path $sourceDirectory | Out-Null
        [IO.File]::WriteAllBytes((Join-Path $sourceDirectory 'payload.bin'), [Text.Encoding]::UTF8.GetBytes('Original signed CLI directory bytes.'))
    }
    foreach ($publish in @(@{project='src/MirrorPulse.Cli/MirrorPulse.Cli.csproj';directory='cli';native=$true},
        @{project='src/MirrorPulse.Host/MirrorPulse.Host.csproj';directory='host';native=$true},
        @{project='tests/MirrorPulse.CfSharp.CrashProbe/MirrorPulse.CfSharp.CrashProbe.csproj';directory='probe';native=$false})) {
        $publishArgs = @('publish', (Join-Path $repository $publish.project), '-c', $Configuration, '--no-restore', '--output', (Join-Path $fixture $publish.directory))
        if ($publish.native) { $publishArgs += @('--runtime', $Runtime, '--self-contained', 'true') } else { $publishArgs += @('--self-contained', 'false') }
        & dotnet @publishArgs
        if ($LASTEXITCODE -ne 0) { throw 'The CLI transfer fixture publish failed.' }
    }
    $script:transferCli = Join-Path $fixture 'cli/mp.exe'
    $script:transferProbe = Join-Path $fixture 'probe/MirrorPulse.CfSharp.CrashProbe.dll'
    if ($smb) {
        $shareName = Split-Path $fixture -Leaf
        $backing = Join-Path $fixture 'source/right'
        $ownedShare = New-SmbShare -Name $shareName -Path $backing -FullAccess $env:USERNAME -ErrorAction Stop
        $networkPath = "\\localhost\$shareName"
        if ((Get-SmbShare -Name $shareName).Path -ine $backing -or
            (Read-TransferHash "$networkPath\reverse.bin") -cne (Read-TransferHash (Join-Path $backing 'reverse.bin'))) {
            throw 'The SMB backing file did not match the generated input.'
        }
    } elseif ($crossPackage) {
        $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
        $start.UseShellExecute = $false; $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
        foreach ($argument in @($script:transferProbe, '--serve-cli-transfer-webdav', $fixture)) { $start.ArgumentList.Add($argument) }
        $script:webDavProcess = [Diagnostics.Process]::Start($start)
        $script:webDavErrors = $script:webDavProcess.StandardError.ReadToEndAsync()
        $ready = $script:webDavProcess.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult() | ConvertFrom-Json
        $endpoint = [uri]$ready.endpoint
        if ($endpoint.Scheme -cne 'http' -or $endpoint.Host -cne 'localhost' -or $endpoint.AbsolutePath -cne '/dav/' -or
            $endpoint.UserInfo -or $endpoint.Query -or $endpoint.Fragment) { throw 'The test-only WebDAV origin did not return its private loopback endpoint.' }
    }
    $env:MIRRORPULSE_DATA_ROOT = $data; $env:MIRRORPULSE_SYNC_ROOT = $sync
    $env:MIRRORPULSE_HOST_PATH = Join-Path $fixture 'host/MirrorPulse.Host.exe'; $env:MIRRORPULSE_DEVELOPER_MODE = '1'
    $phase = 'HostStartup'
    Invoke-TransferCli @('--json', 'host', 'start') | Out-Null
    $script:ownedTransferHost = $true
    $phase = 'SignedTopology'
    $installation = Invoke-TransferCli @('--json', 'adapter', 'install', '--package', (Resolve-Path $PackagePath).Path)
    $installId = $installation.data.installedAdapterId
    $localDefinition = @((Invoke-TransferCli @('--json', '--no-start', 'adapter', 'list')).data.installations |
        Where-Object installId -CEQ $installId)
    if ($localDefinition.Count -ne 1) { throw 'The installed Local package did not expose its configuration contract.' }
    $localKey = if ($localDefinition[0].form.presentation) { 'sourceDirectory' } else { 'root.local.sourceDirectory' }
    $sourceKey = if ($legacySource) { 'sourceDirectory' } else { $localKey }
    $sourceInstance = Invoke-TransferCli @('--json', 'instance', 'create', '--install-id', $installId, '--name', 'Transfer source',
        '--root', 'local=Transfer Left', '--config', ($sourceKey+'='+[IO.Path]::Combine($fixture, 'source', 'left')))
    $targetInstallId = $installId
    if ($crossPackage) {
        $targetInstallation = Invoke-TransferCli @('--json', 'adapter', 'install', '--package', (Resolve-Path $secondPackage).Path)
        $targetInstallId = $targetInstallation.data.installedAdapterId
        $targetDefinition = @((Invoke-TransferCli @('--json', '--no-start', 'adapter', 'list')).data.installations |
            Where-Object installId -CEQ $targetInstallId)
        if ($targetDefinition.Count -ne 1) { throw 'The installed target package did not expose its configuration contract.' }
        $networkKey = if ($targetDefinition[0].form.presentation) { 'networkPath' } else { 'root.smb.networkPath' }
        $endpointKey = if ($targetDefinition[0].form.presentation) { 'endpoint' } else { 'root.webdav.endpoint' }
    }
    $targetConfiguration = if ($smb) { $networkKey + '=' + $networkPath } elseif ($crossPackage) { $endpointKey + '=' + $endpoint.AbsoluteUri } else { $localKey + '=' + [IO.Path]::Combine($fixture, 'source', 'right') }
    $targetInstance = Invoke-TransferCli @('--json', 'instance', 'create', '--install-id', $targetInstallId, '--name', 'Transfer target',
        '--root', ($targetKey + '=Transfer Right'), '--config', $targetConfiguration)
    $topology = (Invoke-TransferCli @('--json', '--no-start', 'adapter', 'list')).data
    $installed = @($topology.installations | Where-Object installId -ceq $installId)
    $targetInstalled = @($topology.installations | Where-Object installId -ceq $targetInstallId)
    $expectedInstallations = if ($crossPackage) { 2 } else { 1 }
    if ($installed.Count -ne 1 -or $installed[0].adapterId -cne 'com.mirrorpulse.adapter.local' -or $installed[0].isSigned -ne $true -or
        $targetInstalled.Count -ne 1 -or $targetInstalled[0].adapterId -cne ('com.mirrorpulse.adapter.' + $targetKey) -or $targetInstalled[0].isSigned -ne $true -or
        @($topology.installations).Count -ne $expectedInstallations -or
        @($topology.instances).Count -ne 2 -or @($topology.roots).Count -ne 2 -or
        @($topology.roots | Where-Object { $_.uniquenessKey -cnotin @('local', $targetKey) }).Count) { throw 'The CLI fixture did not retain its actual signed single-root instances.' }
    $script:transferRoutes = @($topology.roots | ForEach-Object {
        $side = if ($_.instanceId -ceq $sourceInstance.data.createdInstanceId) { 'left' } elseif ($_.instanceId -ceq $targetInstance.data.createdInstanceId) { 'right' } else { throw 'A foreign instance entered the transfer fixture.' }
        [ordered]@{instanceId=$_.instanceId;rootId=$_.rootId;rootKey=$_.uniquenessKey;directoryName=$_.directoryName;fixtureSide=$side}
    })
    $operations = @([guid]::NewGuid().ToString('D'), [guid]::NewGuid().ToString('D'))
    $marker = [ordered]@{schemaVersion=$schemaVersion;routes=$script:transferRoutes;transferOperationIds=$operations}
    if ($VerifyRemoteSyncRecovery) { $marker.pollPrefixInterruption = $true }
    if ($VerifyResidentRemoteSync) { $marker.residentRemoteSync = $true }
    if ($legacySource) { $marker.legacySourceConfiguration=$true }
    if ($WebDavPackagePath) { $marker.webDavEndpoint = $endpoint.AbsoluteUri }
    if ($VerifyDirectoryTransfer) { $marker.directoryTransferOperationId = $directoryOperation }
    Save-TransferFixtureMarker
    Invoke-TransferCli @('--json', 'host', 'restart') | Out-Null
    Wait-TransferWorkersConnected
    Assert-TransferRootsReady
    $fixtureInstallations = @($topology.installations)
    $workerBindings = @(Get-TransferWorkerBindings -Installations $fixtureInstallations)
    $beforeRestart = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
    $phase = 'InitialRemoteRefresh'
    Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh') | Out-Null
    if ($VerifyResidentRemoteSync) {
        $phase = 'ResidentRemoteSync'
        $left = $script:transferRoutes | Where-Object fixtureSide -ceq 'left'
        $right = $script:transferRoutes | Where-Object fixtureSide -ceq 'right'
        $leftSnapshot = Join-Path $data "remote-poll/$($left.instanceId)/$($left.rootId).json"
        $rightSnapshot = Join-Path $data "remote-poll/$($right.instanceId)/$($right.rootId).json"
        $resident = Invoke-TransferResidentPoll -Left $left -LeftSnapshot $leftSnapshot -RightSnapshot $rightSnapshot -Operation $ResidentOperation
        $report = [ordered]@{schemaVersion=$schemaVersion;sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID;runtime=$Runtime
            signedInstallation=$true;packageSha256=$installed[0].packageSha256;workerBindings=$workerBindings
            roots=$script:transferRoutes;resident=$resident}
        return
    }
    if ($VerifyRemoteSyncRecovery) {
        $phase = 'RemoteSyncRecovery'
        $remoteSync = Invoke-TransferPollRecovery
        Write-TransferOriginal -Name 'poll-snapshot-recovery' -Value $remoteSync
    }
    $phase = 'TransferCommands'
    for ($index = 0; $index -lt 2; $index++) {
        $forward = $index -eq 0; $scope = 'CrossInstance'; $direction = if ($forward) { 'Forward' } else { 'Reverse' }
        $sourceName = if ($forward) { 'forward.bin' } else { 'reverse.bin' }
        $targetName = if ($forward) { 'forward-moved.bin' } else { 'reverse-moved.bin' }
        $sourceSide = if ($forward) { 'left' } else { 'right' }; $targetSide = if ($forward) { 'right' } else { 'left' }
        $source = @($script:transferRoutes | Where-Object fixtureSide -ceq $sourceSide)[0]
        $target = @($script:transferRoutes | Where-Object fixtureSide -ceq $targetSide)[0]
        Get-ChildItem -LiteralPath (Join-Path $sync $source.directoryName) | Out-Null
        $sourceLocal = Join-Path $sync ($source.directoryName + '/' + $sourceName)
        $sourceRemote = Join-Path $fixture ('source/' + $sourceSide + '/' + $sourceName)
        $sourceHash = Read-TransferHash $sourceRemote
        $phase = 'TransferCommands.' + $direction + '.SourceRead'
        Wait-TransferHash $sourceLocal $sourceHash
        $phase = 'TransferCommands.' + $direction + '.InspectAndMove'
        $member = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'member', 'inspect', ($source.directoryName + '/' + $sourceName))).data
        $parent = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'member', 'inspect', $target.directoryName, '--directory')).data
        $targetLocal = Join-Path $sync ($target.directoryName + '/' + $targetName)
        $targetRemote = Join-Path $fixture ('source/' + $targetSide + '/' + $targetName)
        $preparedRestart = $null
        if ($forward) {
            $phase = 'TransferCommands.Forward.Prepare'
            $prepared = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'prepare',
                $operations[$index], $member.memberId, $parent.memberId, $targetName)).data
            $observationArguments = @{
                OperationId=$operations[$index];SourceRoot=$source.rootId;TargetRoot=$target.rootId;SourceLocal=$sourceLocal
                SourceRemote=$sourceRemote;TargetLocal=$targetLocal;TargetRemote=$targetRemote
            }
            $preparedRestart = [ordered]@{
                preparedBy=$beforeRestart;command=$prepared
                beforeRestart=(Read-PreparedTransferObservation @observationArguments)
            }
            Assert-CliPreparedTransferObservation -Observation $preparedRestart.beforeRestart -Prepared $prepared -SourceSha256 $sourceHash
            Write-TransferOriginal -Name 'prepared-before-restart' -Value $preparedRestart
            if ($VerifyPreparedTransferReenable) {
                $phase = 'TransferCommands.Forward.DisabledSourceBeforeFirstCopy'
                $sourceDisabled = Invoke-PreparedTransferWhileDisabled $source $fixtureInstallations $prepared $observationArguments $sourceHash Source
                $phase = 'TransferCommands.Forward.DisabledTargetBeforeFirstCopy'
                $targetDisabled = Invoke-PreparedTransferWhileDisabled $target $fixtureInstallations $prepared $observationArguments $sourceHash Target
                $preparedRestart.disabledAttempts = @($sourceDisabled, $targetDisabled)
            }
            if ($legacySource) {
                $phase='TransferCommands.Forward.LegacySourceBeforeFirstCopy'
                $preparedRestart.legacySource=Invoke-PreparedTransferWithLegacySource $source $installed[0] $prepared $observationArguments $sourceHash $legacyPackage
            }
            $phase = 'TransferCommands.Forward.RestartBeforeFirstCopy'
            if ($legacySource) { Restore-ModernTransferSource } else {
                Invoke-TransferCli @('--json', 'host', 'restart') | Out-Null
                Wait-TransferWorkersConnected
            }
            $preparedRestart.resumedBy = (Invoke-TransferCli @('--json', '--no-start', 'host', 'status')).data.processId
            $preparedRestart.resumeWorkers = @(Get-TransferWorkerBindings -Installations $fixtureInstallations)
            $preparedRestart.afterRestart = Read-PreparedTransferObservation @observationArguments
            Write-TransferOriginal -Name 'prepared-after-restart' -Value $preparedRestart
            Assert-CliPreparedTransferObservation -Observation $preparedRestart.afterRestart -Prepared $prepared -SourceSha256 $sourceHash
            if ($preparedRestart.resumedBy -eq $preparedRestart.preparedBy -or @($preparedRestart.resumeWorkers.processId | Where-Object { $_ -in $workerBindings.processId }).Count) {
                throw 'First copy requires a new Host and two newly started signed Workers.'
            }
            if ($VerifyPreparedTransferReenable -and @($preparedRestart.preparedBy, $preparedRestart.resumedBy,
                $sourceDisabled.hostProcessId, $targetDisabled.hostProcessId | Select-Object -Unique).Count -ne 4) {
                throw 'The prepared file reenable fixture requires four independent Host processes.'
            }
            if ($legacySource -and $preparedRestart.legacySource.hostProcessId -in @($preparedRestart.preparedBy,$preparedRestart.resumedBy)) {
                throw 'The signed legacy route requires a distinct actual Host lifetime.'
            }
            $phase = 'TransferCommands.Forward.ResumeFirstCopy'
            $moved = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'resume', $operations[$index])).data
        } else {
            $moved = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'move', $operations[$index], $member.memberId, $parent.memberId, $targetName)).data
        }
        $phase = 'TransferCommands.' + $direction + '.TargetRemoteRead'
        Wait-TransferHash $targetRemote $sourceHash
        $phase = 'TransferCommands.' + $direction + '.TargetLocalRead'
        Wait-TransferHash $targetLocal $sourceHash
        $published = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'member', 'inspect', ($target.directoryName + '/' + $targetName))).data
        Assert-TransferRootsReady
        $case = [ordered]@{scope=$scope;direction=$direction;operationId=$operations[$index];status=$moved;sourceItemId=$member.nativeItemId;targetItemId=$published.nativeItemId
            sourceSha256=$sourceHash;targetLocalSha256=(Read-TransferHash $targetLocal);targetRemoteSha256=(Read-TransferHash $targetRemote)
            sourceLocalMissing=(-not (Test-Path -LiteralPath $sourceLocal));sourceRemoteMissing=(-not (Test-Path -LiteralPath $sourceRemote));freshRootsAfterMove=$true}
        if ($null -ne $preparedRestart) { $case.preparedRestart = $preparedRestart }
        Write-TransferOriginal -Name ('move-' + $direction) -Value $case
        $phase = 'TransferCommands.' + $direction + '.LaterTargetUpload'
        $laterBytes = [Text.Encoding]::UTF8.GetBytes('later target edit ' + $direction)
        [IO.File]::WriteAllBytes($targetLocal, $laterBytes); $case.laterTargetSha256 = Read-TransferHash $targetLocal
        Wait-TransferHash $targetRemote $case.laterTargetSha256
        [IO.File]::WriteAllBytes($sourceRemote, [Text.Encoding]::UTF8.GetBytes('later remote source ' + $direction))
        $case.laterSourceSha256 = Read-TransferHash $sourceRemote
        $phase = 'TransferCommands.' + $direction + '.LaterSourceRefresh'
        Invoke-TransferCli @('--json', '--no-start', 'sync', 'refresh') | Out-Null
        Wait-TransferHash $sourceLocal $case.laterSourceSha256
        $newSource = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'member', 'inspect', ($source.directoryName + '/' + $sourceName))).data
        $case.laterSourceMemberId = $newSource.memberId; $case.laterSourceItemId = $newSource.nativeItemId
        $case.laterSourcePublicIdentityReused = $newSource.nativeItemId -ceq $member.nativeItemId
        Assert-TransferRootsReady
        $phase = 'TransferCommands.' + $direction + '.HistoricalResume'
        $case.resumedStatus = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'resume', $operations[$index])).data
        $case.resumedSourceSha256 = Read-TransferHash $sourceRemote; $case.laterRemoteSourcePreserved = $case.laterSourceSha256 -ieq $case.resumedSourceSha256
        $cases.Add($case); Write-TransferOriginal -Name ('case-' + $direction) -Value $case
    }
    if ($VerifyDirectoryTransfer) {
        $phase = 'DirectoryTransfer.Commands'
        $source = @($script:transferRoutes | Where-Object fixtureSide -ceq 'left')[0]
        $target = @($script:transferRoutes | Where-Object fixtureSide -ceq 'right')[0]
        $originalRelative = $source.directoryName + '/transfer-tree'
        $targetRelative = $target.directoryName + '/transferred-tree'
        $originalLocal = Join-Path $sync $originalRelative
        $targetLocalDirectory = Join-Path $sync $targetRelative
        $originalRemote = Join-Path $fixture 'source/left/transfer-tree'
        $targetRemoteDirectory = Join-Path $fixture 'source/right/transferred-tree'
        $directoryHash = Read-TransferHash (Join-Path $originalRemote 'nested/payload.bin')
        Get-ChildItem -LiteralPath (Join-Path $sync $source.directoryName) | Out-Null
        Get-ChildItem -LiteralPath $originalLocal | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $originalLocal 'nested') | Out-Null
        Wait-TransferHash (Join-Path $originalLocal 'nested/payload.bin') $directoryHash
        $member = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'member', 'inspect', $originalRelative, '--directory')).data
        $parent = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'member', 'inspect', $target.directoryName, '--directory')).data
        $moved = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'move', $directoryOperation, $member.memberId, $parent.memberId, 'transferred-tree')).data
        Wait-TransferHash (Join-Path $targetRemoteDirectory 'nested/payload.bin') $directoryHash
        Wait-TransferHash (Join-Path $targetLocalDirectory 'nested/payload.bin') $directoryHash
        Assert-TransferRootsReady
        $status = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'status', $directoryOperation)).data
        $sourcePending = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'list', $source.rootId)).data.entries
        $targetPending = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'list', $target.rootId)).data.entries
        $directoryCase = [ordered]@{operationId=$directoryOperation; sourceRootId=$source.rootId; targetRootId=$target.rootId;
            sourceMemberId=$member.memberId; sourceRelativePath=$originalRelative; targetRelativePath=$targetRelative;
            move=$moved; status=$status; pendingSource=@($sourcePending).Count; pendingTarget=@($targetPending).Count;
            sourceLocalMissing=!(Test-Path -LiteralPath $originalLocal); sourceRemoteMissing=!(Test-Path -LiteralPath $originalRemote);
            originalSha256=$directoryHash; targetLocalSha256=(Read-TransferHash (Join-Path $targetLocalDirectory 'nested/payload.bin'));
            targetRemoteSha256=(Read-TransferHash (Join-Path $targetRemoteDirectory 'nested/payload.bin'))}
        Write-TransferOriginal -Name 'directory-move' -Value $directoryCase
    }
    $phase = 'RestartAndHistoricalReplay'
    $afterRestart = (Invoke-TransferCli @('--json', 'host', 'restart')).data.processId
    Assert-TransferRootsReady
    foreach ($case in $cases) {
        $case.freshRootsBeforeReplay = $true
        $case.restartedStatus = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'resume', $case.operationId)).data
        $case.restartedTargetSha256 = Read-TransferHash (Join-Path $sync $case.status.targetRelativePath)
        $sourceName = if ($case.direction -ceq 'Forward') { 'forward.bin' } else { 'reverse.bin' }
        $sourceSide = if ($case.direction -ceq 'Forward') { 'left' } else { 'right' }
        $case.resumedSourceSha256 = Read-TransferHash (Join-Path $fixture ('source/' + $sourceSide + '/' + $sourceName))
        $case.laterRemoteSourcePreserved = $case.laterSourceSha256 -ieq $case.resumedSourceSha256
    }
    if ($null -ne $directoryCase) {
        $phase = 'DirectoryTransfer.RestartAndResume'
        $directoryCase.restarted = (Invoke-TransferCli @('--json', '--no-start', 'namespace', 'transfer', 'resume', $directoryOperation)).data
        $directoryCase.restartedTargetSha256 = Read-TransferHash (Join-Path $sync ($directoryCase.targetRelativePath + '/nested/payload.bin'))
        Write-TransferOriginal -Name 'directory-restart' -Value $directoryCase
    }
    Invoke-TransferCli @('--json', '--no-start', 'host', 'stop') | Out-Null; Wait-TransferHostStopped
    Stop-TransferWebDav
    if ($smb) {
        $observedTarget = Read-TransferHash "$networkPath\forward-moved.bin"
        if ($observedTarget -cne (Read-TransferHash (Join-Path $backing 'forward-moved.bin'))) {
            throw 'The transferred SMB data differs from its backing file.'
        }
        Remove-SmbShare -InputObject $ownedShare -Force -ErrorAction Stop
        $ownedShare = $null
        if (Get-SmbShare -Name $shareName -ErrorAction SilentlyContinue) { throw 'The fixture share still exists.' }
    }
    $phase = 'StoppedHostReceipts'
    $audit = Invoke-TransferProbe -Mode audit
    Write-TransferOriginal -Name 'stopped-host-receipts' -Value ([ordered]@{sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID;schemaVersion=$schemaVersion;audit=$audit})
    $report = [ordered]@{schemaVersion=$schemaVersion;sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID;runtime=$Runtime
        signedInstallation=$true;packageSha256=$installed[0].packageSha256;localInstallId=$installId
        workerProcessIds=@($workerBindings.processId);privateWorkerRuntime=$true
        roots=$script:transferRoutes;cases=$cases.ToArray();audit=$audit;hostProcessBeforeRestart=$beforeRestart;hostProcessAfterRestart=$afterRestart}
    if ($crossPackage) {
        $report.packages = @($fixtureInstallations | ForEach-Object { [ordered]@{installId=$_.installId;adapterId=$_.adapterId;packageSha256=$_.packageSha256;isSigned=$_.isSigned} })
        $report.workerBindings = $workerBindings
        if ($smb) {
            $report.smb = @{ shareRemoved=$true; forwardSha256=$observedTarget }
        } else {
            $report.webDavServer = Get-Content -Raw -LiteralPath (Join-Path $fixture 'webdav-server.json') | ConvertFrom-Json
        }
    }
    if ($null -ne $directoryCase) { $report.directory = $directoryCase }
    if ($VerifyRemoteSyncRecovery) { $report.remoteSync = $remoteSync }
    Assert-CliTransferObservations -Evidence ([pscustomobject]$report) -BeforeCleanup -RequireSingleRoot -RequirePreparedRestart -RequireDirectory:$VerifyDirectoryTransfer
    Write-TransferOriginal -Name 'completed-execution' -Value $report
} catch {
    $primaryFailure = $_
    try {
        Write-TransferOriginal -Name 'execution-failure' -Value ([ordered]@{phase=$phase;sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID
            type=$_.Exception.GetType().Name;hresult=$_.Exception.HResult.ToString('X8');message=$_.Exception.Message.Replace($fixture, '<fixture>');completedCases=$cases.ToArray()})
    } catch { Write-Host 'The original transfer failure observer was unavailable.' }
    try {
        # Keep the first attempt's private synthetic diagnostics before authenticated
        # cleanup. Observation must never start another Host or replace the failure.
        $startup = [ordered]@{sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID;phase=$phase;observationUnavailable=$true}
        if ($null -ne $script:transferCli -and (Test-Path -LiteralPath $script:transferCli)) {
            $observed = (& $script:transferCli --json --developer-mode --no-start host status 2>$null | Out-String).Trim()
            $observedExit = $LASTEXITCODE
            if ($observedExit -eq 0) {
                $lifecycle = $observed | ConvertFrom-Json
                if ($lifecycle.kind -ceq 'result' -and $lifecycle.data.state -cmatch '\A(?:Created|Starting|Running|Degraded|Stopping|Stopped|Failed)\z' -and
                    ($lifecycle.data.processId -is [int] -or $lifecycle.data.processId -is [long]) -and $lifecycle.data.processId -gt 0) {
                    $startup.observationUnavailable = $false
                    $startup.state = $lifecycle.data.state; $startup.processId = $lifecycle.data.processId
                }
            }
        }
        Write-TransferOriginal -Name 'startup-observations' -Value $startup
        if ($null -ne $script:transferCli -and (Test-Path -LiteralPath $script:transferCli) -and
            $null -ne $operations -and $null -ne $index -and $index -ge 0 -and $index -lt $operations.Count) {
            $failedOperation = [guid]::Parse($operations[$index]).ToString('D')
            $statusRaw = (& $script:transferCli --json --developer-mode --no-start namespace transfer status $failedOperation 2>$null | Out-String).Trim()
            $statusExit = $LASTEXITCODE
            $failedStatus = [ordered]@{sourceSha=$sourceSha;runId=$env:GITHUB_RUN_ID;phase=$phase;operationId=$failedOperation
                exitCode=$statusExit;observationUnavailable=$true}
            if ($statusExit -eq 0 -and -not [string]::IsNullOrWhiteSpace($statusRaw)) {
                $statusEnvelope = $statusRaw | ConvertFrom-Json
                if ($statusEnvelope.kind -ceq 'result' -and $statusEnvelope.data.operationId -ceq $failedOperation) {
                    $failedStatus.observationUnavailable = $false
                    $failedStatus.status = $statusEnvelope.data
                }
            }
            Write-TransferOriginal -Name 'failed-transfer-status' -Value $failedStatus
        }
        foreach ($relative in @('logs/mirrorpulse.log', 'logs/cloud-files/mirrorpulse.log', 'logs/workers/mirrorpulse.log', 'logs/remote-poll/mirrorpulse.log', 'logs/transfers/mirrorpulse.log')) {
            $log = Join-Path $data $relative
            if ((Test-Path -LiteralPath $log -PathType Leaf) -and -not (Get-Item -LiteralPath $log -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                Get-Content -LiteralPath $log -Tail 32 | ForEach-Object { $_.Replace($fixture, '<fixture>') } |
                    Set-Content -LiteralPath (Join-Path $originals ('startup-' + $relative.Replace('/', '-'))) -Encoding utf8
            }
        }
    } catch { Write-Host 'The original transfer startup observer was unavailable.' }
    try {
        if ($null -ne $script:transferCli -and (Test-Path -LiteralPath $script:transferCli)) {
            $followup = Get-CliTransferFailureObservations -CliPath $script:transferCli -SourceSha $sourceSha -RunId $env:GITHUB_RUN_ID `
                -Phase $phase -RootIds @($script:transferRoutes | ForEach-Object { $_.rootId })
            Write-TransferOriginal -Name 'failed-sync-observations' -Value $followup
        }
    } catch { Write-Host 'The original transfer follow-up observer was unavailable.' }
    throw $primaryFailure
} finally {
    try {
        Invoke-CliFixtureTeardown -PrimaryFailure $primaryFailure -RecordFailure {
            param($failure)
            Write-TransferOriginal -Name 'cleanup-failure' -Value ([ordered]@{sourceSha=$env:GITHUB_SHA;runId=$env:GITHUB_RUN_ID
                type=$failure.Exception.GetType().Name;hresult=$failure.Exception.HResult.ToString('X8');message=$failure.Exception.Message.Replace($fixture, '<fixture>')})
        } -Cleanup {
            if ($null -ne $script:legacyRestore) { Restore-ModernTransferSource }
            $ownedHostAlive = $false
            foreach ($candidate in Get-Process -Name 'MirrorPulse.Host' -ErrorAction SilentlyContinue) {
                try { if ($candidate.MainModule.FileName -ieq (Join-Path $fixture 'host/MirrorPulse.Host.exe')) { $ownedHostAlive = $true } }
                catch [ComponentModel.Win32Exception] { } catch [InvalidOperationException] { }
                finally { $candidate.Dispose() }
            }
            if ($script:ownedTransferHost -or $ownedHostAlive) {
                & $script:transferCli --json --developer-mode --no-start host stop 2>$null | Out-Null
                Wait-TransferHostStopped
            }
            if ($null -ne $primaryFailure -and $null -ne $script:transferProbe -and (Test-Path -LiteralPath $fixture)) {
                try {
                    Write-TransferOriginal -Name 'stopped-upload-failure-observations' -Value (Invoke-TransferProbe -Mode failure-observation)
                } catch { Write-Host 'The original transfer upload-intent observer was unavailable.' }
            }
            Stop-TransferWebDav
            if ($ownedShare) {
                Remove-SmbShare -InputObject $ownedShare -Force -ErrorAction Stop
                $ownedShare = $null
            }
            if (Test-Path -LiteralPath $fixture) {
                $resolved = [IO.Path]::GetFullPath($fixture)
                if ([IO.Path]::GetDirectoryName($resolved) -ine [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
                    [IO.Path]::GetFileName($resolved) -cnotmatch '\AMirrorPulse-cli-transfer-[0-9a-f]{32}\z' -or
                    (Get-Item -LiteralPath $resolved -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'The transfer cleanup target is outside its exact synthetic fixture.' }
                if (-not (Test-Path -LiteralPath (Join-Path $resolved '.mp-cli-transfer-fixture.json'))) { throw 'An incomplete unauthenticated transfer fixture is retained.' }
                $cleanup = Invoke-TransferProbe -Mode cleanup
                if ($cleanup.exclusiveCatalogOwner -ne $true -or $cleanup.protectedNamespace -ne $true -or
                    $cleanup.validatedObjects -lt 4 -or $cleanup.restoredObjects -ne $cleanup.validatedObjects -or
                    $cleanup.cloudRootUnregistered -ne $true) { throw 'The authenticated transfer fixture cleanup did not finish.' }
                Remove-Item -LiteralPath $resolved -Recurse -Force
                if (Test-Path -LiteralPath $resolved) { throw 'The authenticated transfer fixture was not removed.' }
                if ($null -ne $report) {
                    $report.cleanup = $cleanup
                    $report.fixtureRemoved = $true
                    if ($VerifyResidentRemoteSync) {
                        $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $evidenceFile -Encoding utf8
                    }
                }
            }
        }
    } finally {
        # The regular teardown stops this owned child gracefully. If an earlier
        # Host cleanup step failed, release it here without masking that failure.
        if ($null -ne $script:webDavProcess) {
            try {
                if (-not $script:webDavProcess.HasExited) { $script:webDavProcess.Kill($true); $script:webDavProcess.WaitForExit() }
            } catch { Write-Host 'The owned WebDAV fixture requires cleanup after the original teardown failure.' }
            finally { $script:webDavProcess.Dispose(); $script:webDavProcess = $null }
        }
        if ($ownedShare) { Remove-SmbShare -InputObject $ownedShare -Force -ErrorAction Stop }
        foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
    }
}
Assert-CliTransferObservations -Evidence ([pscustomobject]$report) -RequireSingleRoot -RequirePreparedRestart -RequireDirectory:$VerifyDirectoryTransfer
$report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $evidenceFile -Encoding utf8
Write-Output "Verified forward and reverse transfers between real signed single-root instances for $Runtime (schema $schemaVersion)."
