[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [Parameter(Mandatory = $true)]
    [string]$PackagePath,
    [switch]$Regression,
    [switch]$Coalescing,
    [ValidateSet('KeepBoth', 'KeepRemote', 'KeepLocal', 'Retry', 'DeleteLocal', 'DeleteRemote', IgnoreCase = $false)]
    [string]$CoalescingAction = 'KeepBoth',
    [switch]$ArchiveLocal,
    [switch]$WebDavConflict,
    [switch]$RetryOriginOutage,
    [switch]$CreateConflict,
    [switch]$EmptyCreate,
    [switch]$MoveConflict,
    [switch]$MoveOnlyConflict,
    [switch]$RequirePureMoveJournal,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$CliHostPublishDirectory,
    [string]$EvidencePath
)

$ErrorActionPreference = "Stop"
if (($MoveConflict -or $MoveOnlyConflict) -and (-not $Coalescing -or $CoalescingAction -cne 'KeepRemote' -or
    $CreateConflict -or $EmptyCreate -or ($MoveConflict -and $MoveOnlyConflict))) {
    throw 'The moved-file fixture requires its independent KeepRemote coalescing choice.'
}
if ($RequirePureMoveJournal -and -not $MoveOnlyConflict) {
    throw 'Strict journal qualification requires the independent pure rename fixture.'
}
if ($EmptyCreate -and -not $CreateConflict) {
    throw 'The empty creation fixture requires its independent controlled-Create conflict scenario.'
}
if ($CreateConflict -and (-not $Coalescing -or $CoalescingAction -cne 'KeepRemote')) {
    throw 'The controlled-Create fixture requires its independent KeepRemote coalescing choice.'
}
if ($WebDavConflict -and (!$Coalescing -or $CreateConflict -or $MoveConflict -or $MoveOnlyConflict)) {
    throw 'WebDAV conflict verification requires the signed file update scenario.'
}
if ($RetryOriginOutage -and (!$WebDavConflict -or $CoalescingAction -cne 'Retry')) {
    throw 'The origin outage requires the signed WebDAV Retry fixture.'
}
if ($PSBoundParameters.ContainsKey('CoalescingAction') -and -not $Coalescing) {
    throw 'A coalescing choice requires the independent coalescing fixture.'
}
if ($Coalescing -and ($Regression -or [string]::IsNullOrWhiteSpace($EvidencePath) -or $env:MIRRORPULSE_NATIVE_TEST -cne '1')) {
    throw 'The independent coalescing fixture requires its own evidence path and explicitly enabled disposable native environment.'
}
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ($CliHostPublishDirectory) {
    $CliHostPublishDirectory = (Resolve-Path -LiteralPath $CliHostPublishDirectory).Path
    $source = git -C $repositoryRoot rev-parse HEAD
    $publish = Get-Content -LiteralPath (Join-Path $CliHostPublishDirectory 'publish-manifest.json') -Raw | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $source -cnotmatch '\A[0-9a-f]{40}\z' -or $publish.schemaVersion -ne 1 -or
        $publish.sourceSha -cne $source -or $publish.runtime -cne $Runtime -or $publish.configuration -cne $Configuration) {
        throw 'The shared publish must match the verification source, runtime and configuration.'
    }
    foreach ($relativePath in @('mp.exe', 'host/MirrorPulse.Host.exe')) {
        $entry = @($publish.files | Where-Object path -CEQ $relativePath)
        $file = Get-Item -LiteralPath (Join-Path $CliHostPublishDirectory $relativePath)
        if ($entry.Count -ne 1 -or $entry[0].length -ne $file.Length -or
            $entry[0].sha256 -cne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()) {
            throw 'A shared CLI or Host executable differs from its publish manifest.'
        }
    }
}
. (Join-Path $PSScriptRoot 'cli-integration-failure-policy.ps1')
. (Join-Path $PSScriptRoot 'cli-active-replacement.ps1')
. (Join-Path $PSScriptRoot 'cli-root-label-lifecycle.ps1')
. (Join-Path $PSScriptRoot 'cli-root-label-evidence-policy.ps1')
. (Join-Path $PSScriptRoot 'cli-root-label-cancellation.ps1')
. (Join-Path $PSScriptRoot 'cli-root-label-cancellation-policy.ps1')
. (Join-Path $PSScriptRoot 'cli-coalescing-content.ps1')
. (Join-Path $PSScriptRoot 'cli-coalescing-commands.ps1')
. (Join-Path $PSScriptRoot 'cli-coalescing-edit-witness.ps1')
$primaryFailure = $null
$webDavSource = $null
$webDavEndpoint = $null
$runRoot = Join-Path ([IO.Path]::GetTempPath()) "MirrorPulse-cli-integration-$([guid]::NewGuid().ToString('N'))"
$cliRoot = Join-Path $runRoot "cli"
$hostRoot = Join-Path $runRoot "host"
$syncRoot = Join-Path $runRoot "sync"
$dataRoot = Join-Path $runRoot "data"
$sourceRoot = Join-Path $runRoot "source"
$probeRoot = Join-Path $runRoot "probe"
$hostProcess = $null
$fixtureBytes = [Text.Encoding]::ASCII.GetBytes("0123456789ABCDEF-local-fixture")
$hydrationReads = [Collections.Generic.List[object]]::new()
$hydrationAudits = [Collections.Generic.List[object]]::new()
$namespaceAudits = [Collections.Generic.List[object]]::new()
$script:firstNamespaceMember = $null
$script:firstAnchorMember = $null
$startupOriginals = $null
$rootLabelLifecycle = $null
$rootLabelCancellations = $null
$activeReplacement = $null
$coalescingEvidence = $null

function Invoke-CliFixtureProbe {
    param([Parameter(Mandatory)][ValidateSet('read', 'audit', 'inspect', 'cleanup')][string]$Mode, [Parameter(Mandatory)][string]$Phase)
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($script:probeAssembly)
    $start.ArgumentList.Add("--$Mode-cli-fixture")
    $start.ArgumentList.Add($runRoot)
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errorOutput = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) { throw "The external $Mode consumer timed out ($Phase)." }
        if ($process.ExitCode -ne 0) {
            $providerLog = Join-Path $dataRoot 'logs/cloud-files/mirrorpulse.log'
            if (Test-Path -LiteralPath $providerLog) {
                Write-Host 'Original isolated Cloud Files provider diagnostics:'
                Get-Content -LiteralPath $providerLog -Tail 16 | ForEach-Object { Write-Host $_ }
            }
            throw "The external $Mode consumer failed ($Phase): $($errorOutput.GetAwaiter().GetResult())"
        }
        $result = $output.GetAwaiter().GetResult() | ConvertFrom-Json
        if ($result.schemaVersion -ne 1) { throw 'The fixture consumer returned an invalid evidence version.' }
        $result | Add-Member -NotePropertyName phase -NotePropertyValue $Phase
        if ($Mode -eq 'read') {
            $hydrationReads.Add($result)
            Write-Host "External consumer $Phase`: fullReads=$($result.wholeFileReads); rangeReads=$($result.rangeReads); binaryLength=$($result.binaryLength); sha256=$($result.binarySha256)."
        } elseif ($Mode -eq 'audit') {
            $hydrationAudits.Add($result)
            Write-Host "Retained intent audit $Phase`: readOnly=$($result.readOnlyFileMutations); queued=$($result.queuedFileMutations); acknowledged=$($result.acknowledgedQueuedFileMutations)."
        } else {
            Write-Host "Public placeholder observations $Phase`: $($result | ConvertTo-Json -Depth 5 -Compress)"
        }
        return $result
    } finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

function Invoke-MirrorPulseCli {
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string[]]$Arguments, [int[]]$ExpectedExitCode = @(0))

    $verb = @($Arguments | Where-Object { $_ -in @('host','instance','adapter','root','namespace','operation','sync','conflict','status','diagnostics','config') } | Select-Object -First 1)
    Write-Host "CLI command group: $verb"
    $text = (& $script:cliExecutable @Arguments 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -notin $ExpectedExitCode) {
        throw "CLI command group $verb failed ($LASTEXITCODE)."
    }

    if ([string]::IsNullOrWhiteSpace($text)) {
        throw "CLI command group $verb returned no output."
    }

    return $text | ConvertFrom-Json
}

function Wait-MirrorPulseHostStopped {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        & $script:cliExecutable --json --no-start status 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "The Host did not stop after the CLI lifecycle command."
}

function Wait-MirrorPulseHostReady {
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $lifecycle = Invoke-MirrorPulseCli @('--json', '--no-start', 'host', 'status')
        if ($lifecycle.kind -cne 'result') { throw 'Require the actual restarted Host lifecycle.' }
        if ($lifecycle.data.state -cin @('Running', 'Degraded') -and $null -eq $lifecycle.data.startupPhase) { return }
        if ($lifecycle.data.state -ceq 'Failed') { throw 'The restarted Host failed initialization.' }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'The restarted Host did not finish its protected namespace recovery.'
}

function Write-MirrorPulseUploadDiagnostics {
    $workerLog = Join-Path $dataRoot 'logs\workers\mirrorpulse.log'
    if (Test-Path -LiteralPath $workerLog) {
        Write-Host 'Safe Worker session failure diagnostics:'
        Get-Content -LiteralPath $workerLog -Tail 8 | ForEach-Object { Write-Host $_ }
    }
    $logPath = Join-Path $dataRoot 'logs\mirrorpulse.log'
    if (-not (Test-Path -LiteralPath $logPath)) { return }
    Write-Host 'First safe diagnostic for each upload failure boundary:'
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $printed = 0
    foreach ($line in Get-Content -LiteralPath $logPath) {
        $entry = $line | ConvertFrom-Json
        if ($entry.Category -ne 'CloudFiles.Upload') { continue }
        $key = "$($entry.Code):$($entry.Fields.operationId):$($entry.Fields.acknowledgementPhase):$($entry.Fields.dispatchPhase):$($entry.Fields.failureCategory):$($entry.Fields.workerFailureCode)"
        if ($seen.Add($key)) {
            Write-Host $line
            if (++$printed -ge 32) { break }
        }
    }
}

function Assert-CliNamespaceRoot {
    param([Parameter(Mandatory)][string]$Phase, [Parameter(Mandatory)][ValidateSet('Active', 'Disabled')][string]$ExpectedState)
    $status = Invoke-MirrorPulseCli @('--json', '--no-start', 'root', 'list')
    if ($Regression -and $EvidencePath) {
        $originals = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))) 'cli-regression.originals/namespace-roots'
        New-Item -ItemType Directory -Path $originals -Force | Out-Null
        $status | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $originals ($Phase + '-roots.json')) -Encoding utf8
    }
    $selected = @($status.data | Where-Object { $_.root.rootId -eq $script:registeredRoot.rootId })
    $expectedAdmission = $ExpectedState -ceq 'Active'
    if ($selected.Count -ne 1 -or $selected[0].namespaceReady -isnot [bool] -or $selected[0].namespaceReady -ne $expectedAdmission -or
        $selected[0].root.state -cne $ExpectedState -or $selected[0].syncState -cne $ExpectedState -or $null -ne $selected[0].pendingRename -or
        $null -ne $selected[0].namespaceRecoveryOperationId -or $null -ne $selected[0].namespaceRecoveryCode) {
        throw "The default Host did not retain the expected namespace admission of its original $ExpectedState root ($Phase)."
    }
    $member = Invoke-MirrorPulseCli @('--json', '--no-start', 'namespace', 'member', 'inspect', $script:rootDirectory, '--directory')
    if ($Regression -and $EvidencePath) {
        $member | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $originals ($Phase + '-member.json')) -Encoding utf8
    }
    if ($member.data.rootId -cne $script:registeredRoot.rootId -or [string]::IsNullOrEmpty($member.data.memberId) -or
        $member.data.actualParentMemberId -cne $script:firstAnchorMember -or
        ($null -ne $script:firstNamespaceMember -and $member.data.memberId -cne $script:firstNamespaceMember)) {
        throw "The default Host lost the original protected root member ($Phase)."
    }
    if ($null -eq $script:firstNamespaceMember) { $script:firstNamespaceMember = $member.data.memberId }
    $namespaceAudits.Add([ordered]@{phase=$Phase;anchorMemberId=$script:firstAnchorMember;rootId=$script:registeredRoot.rootId;memberId=$member.data.memberId;state=$ExpectedState;freshAdmission=$selected[0].namespaceReady})
}

try {
    if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) {
        throw "The Adapter package was not found: $PackagePath"
    }

    New-Item -ItemType Directory -Path $cliRoot, $hostRoot, $syncRoot, $dataRoot, $sourceRoot -Force | Out-Null
    # Match the current-user ownership required by every strict namespace fixture.
    # Elevated runners can otherwise create the empty directory with a group owner.
    if ((Get-Item -LiteralPath $syncRoot -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        @(Get-ChildItem -LiteralPath $syncRoot -Force).Count -ne 0) {
        throw 'The fresh CLI fixture anchor must be an empty, unredirected directory.'
    }
    $fixtureUser = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $fixtureAccess = Get-Acl -LiteralPath $syncRoot
        $fixtureAccess.SetOwner($fixtureUser.User)
        Set-Acl -LiteralPath $syncRoot -AclObject $fixtureAccess
        if ((Get-Acl -LiteralPath $syncRoot).GetOwner([Security.Principal.SecurityIdentifier]).Value -cne $fixtureUser.User.Value) {
            throw 'The synthetic CLI fixture anchor did not retain its current-user owner.'
        }
    } finally { $fixtureUser.Dispose() }
    $initialFile = if ($WebDavConflict) { 'fixture.txt' } else { 'nested/fixture.txt' }
    if (!$WebDavConflict) { New-Item -ItemType Directory -Path (Join-Path $sourceRoot 'nested') | Out-Null }
    [IO.File]::WriteAllBytes((Join-Path $sourceRoot $initialFile), $fixtureBytes)
    if ($Coalescing -and $CoalescingAction -ceq 'KeepRemote' -and -not $CreateConflict -and -not $MoveOnlyConflict) {
        [IO.File]::WriteAllBytes((Join-Path $sourceRoot 'cli-roundtrip.txt'), (Get-CliCoalescingSeedBytes))
    }
    if ($Regression) {
        $binaryFixture = [byte[]]::new(2 * 1024 * 1024 + 257)
        [Random]::new(4096).NextBytes($binaryFixture)
        [IO.File]::WriteAllBytes((Join-Path $sourceRoot 'nested\fixture.bin'), $binaryFixture)
        [IO.File]::WriteAllText((Join-Path $sourceRoot 'cli-active-replacement.bin'), 'original bytes to preserve in the private backup')
    }

    if ($CliHostPublishDirectory) {
        $hostRoot = Join-Path $CliHostPublishDirectory 'host'
        if ($Coalescing) {
            # Conflict choices require the executable to belong to this disposable fixture.
            Get-ChildItem -LiteralPath $CliHostPublishDirectory -Force |
                Where-Object { $_.Name -notin @('host', 'publish-manifest.json') } |
                Copy-Item -Destination $cliRoot -Recurse -Force
            $sharedCli = $publish.files | Where-Object path -CEQ 'mp.exe'
            if ((Get-FileHash -LiteralPath (Join-Path $cliRoot 'mp.exe') -Algorithm SHA256).Hash.ToLowerInvariant() -cne $sharedCli.sha256) {
                throw 'The isolated CLI differs from the verified shared publication.'
            }
        } else {
            $cliRoot = $CliHostPublishDirectory
        }
    } else {
        $cliProject = Join-Path $repositoryRoot 'src/MirrorPulse.Cli/MirrorPulse.Cli.csproj'
        $hostProject = Join-Path $repositoryRoot 'src/MirrorPulse.Host/MirrorPulse.Host.csproj'
        & dotnet publish $cliProject --configuration $Configuration --runtime $Runtime --self-contained true --no-restore --output $cliRoot
        if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed.' }
        & dotnet publish $hostProject --configuration $Configuration --runtime $Runtime --self-contained true --no-restore --output $hostRoot
        if ($LASTEXITCODE -ne 0) { throw 'Host publish failed.' }
    }
    $probeProject = Join-Path $repositoryRoot 'tests\MirrorPulse.CfSharp.CrashProbe\MirrorPulse.CfSharp.CrashProbe.csproj'
    & dotnet publish $probeProject --configuration $Configuration --self-contained false --no-restore --output $probeRoot
    if ($LASTEXITCODE -ne 0) { throw 'The test-only external consumer publish failed.' }
    $script:probeAssembly = Join-Path $probeRoot 'MirrorPulse.CfSharp.CrashProbe.dll'
    [ordered]@{schemaVersion=2;instanceId='';rootId='';rootKey='';directoryName=''} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot '.mp-cli-fixture.json') -Encoding utf8

    if ($WebDavConflict) {
        $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        foreach ($arg in @($script:probeAssembly, '--serve-cli-conflict-webdav', $runRoot)) { $start.ArgumentList.Add($arg) }
        $webDavSource = [Diagnostics.Process]::Start($start)
        $ready = $webDavSource.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult() | ConvertFrom-Json
        $webDavEndpoint = [uri]$ready.endpoint
        if ($webDavEndpoint.Scheme -cne 'http' -or $webDavEndpoint.Host -cne 'localhost' -or
            $webDavEndpoint.AbsolutePath -cne '/dav/' -or $webDavEndpoint.UserInfo -or $webDavEndpoint.Query -or $webDavEndpoint.Fragment) {
            throw 'The fixture did not return an isolated WebDAV endpoint.'
        }
    }

    $script:cliExecutable = Join-Path $cliRoot "mp.exe"
    $hostExecutable = Join-Path $hostRoot "MirrorPulse.Host.exe"
    if (-not (Test-Path -LiteralPath $script:cliExecutable) -or
        -not (Test-Path -LiteralPath $hostExecutable)) {
        throw "The published CLI or Host executable is missing."
    }

    $env:MIRRORPULSE_DATA_ROOT = $dataRoot
    $env:MIRRORPULSE_SYNC_ROOT = $syncRoot
    $env:MIRRORPULSE_HOST_PATH = $hostExecutable
    $env:MIRRORPULSE_DEVELOPER_MODE = "1"

    $version = Invoke-MirrorPulseCli @("--json", "--version")
    if ($version.kind -ne "version") { throw "The CLI version envelope is invalid." }

    try {
        $hostStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "host", "start")
    }
    catch {
        # Read safe diagnostics from the original attempt without changing a partially
        # registered root by launching another Host.
        $startupLog = Join-Path $dataRoot 'logs\mirrorpulse.log'
        if (Test-Path -LiteralPath $startupLog) {
            Write-Host 'Original isolated Host startup diagnostic:'
            Get-Content -LiteralPath $startupLog -Tail 8 | ForEach-Object { Write-Host $_ }
        }
        throw
    }
    if ($hostStatus.kind -ne "result" -or $hostStatus.data.state -notin @("Running", "Degraded")) {
        throw "The Host did not reach a running state through the CLI."
    }
    $anchor = Invoke-MirrorPulseCli @('--json', '--no-start', 'namespace', 'member', 'inspect', '', '--directory')
    if ($anchor.data.relativePath -cne '' -or $null -ne $anchor.data.rootId -or [string]::IsNullOrEmpty($anchor.data.memberId)) {
        throw 'The default Host did not register and audit its no-Adapter anchor.'
    }
    $namespaceAudits.Add([ordered]@{phase='NoAdapters';anchorMemberId=$anchor.data.memberId;freshAdmission=$true})
    $script:firstAnchorMember = $anchor.data.memberId

    $installOperation = [guid]::NewGuid().ToString('D')
    $installArgs = @('--json', '--developer-mode', 'adapter', 'install', '--package', (Resolve-Path $PackagePath).Path,
        '--operation-id', $installOperation)
    $admitted = Invoke-MirrorPulseCli -Arguments ($installArgs + '--detach') -ExpectedExitCode @(11)
    if ($admitted.data.state -cne 'accepted' -or $admitted.data.operationId -cne $installOperation) {
        throw 'Install admission must return the caller operation ID.'
    }
    $install = Invoke-MirrorPulseCli ($installArgs + '--wait')
    if ($install.data.state -cne 'completed') { throw 'Background installation did not complete.' }
    $installId = $install.data.resultReference
    if ([string]::IsNullOrWhiteSpace($installId)) { throw "The CLI install response did not contain an installation ID." }

    $instanceArguments = @('--config', "sourceDirectory=$sourceRoot")
    if ($WebDavConflict) {
        $definition = @((Invoke-MirrorPulseCli @('--json', '--no-start', 'adapter', 'list')).data.installations |
            Where-Object installId -CEQ $installId)
        if ($definition.Count -ne 1 -or $definition[0].adapterId -cne 'com.mirrorpulse.adapter.webdav' -or !$definition[0].isSigned) {
            throw 'WebDAV conflict verification requires the actual signed Worker.'
        }
        $key = if ($definition[0].form.presentation) { 'endpoint' } else { 'root.webdav.endpoint' }
        $instanceArguments = @('--root', 'webdav=Fixture files', '--config', ($key + '=' + $webDavEndpoint.AbsoluteUri))
    }
    $instance = Invoke-MirrorPulseCli (@('--json', '--developer-mode', 'instance', 'create',
        '--install-id', $installId, '--name', 'CLI fixture') + $instanceArguments)
    $instanceId = $instance.data.createdInstanceId
    if ([string]::IsNullOrWhiteSpace($instanceId)) { throw "The CLI create response did not contain an instance ID." }
    $createdTopology = Invoke-MirrorPulseCli @('--json', '--no-start', 'adapter', 'list')
    $installedCount = @($createdTopology.data.installations).Count
    if (@($createdTopology.data.installations | Where-Object installId -CEQ $installId).Count -ne 1) {
        throw 'The background receipt must identify exactly one real installation.'
    }
    $createdRoots = @($createdTopology.data.roots | Where-Object instanceId -eq $instanceId)
    if ($createdRoots.Count -ne 1) { throw 'The synthetic CLI instance requires exactly one configured root.' }
    [ordered]@{schemaVersion=1;instanceId=$instanceId;rootId=$createdRoots[0].rootId
        rootKey=$createdRoots[0].uniquenessKey;directoryName=$createdRoots[0].directoryName} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot '.mp-cli-fixture.json') -Encoding utf8

    # Check readiness from the restart reply before sending an ordinary command.
    $priorHost = (Invoke-MirrorPulseCli @('--json', '--no-start', 'host', 'status')).data
    $restart = Invoke-MirrorPulseCli @("--json", "--developer-mode", "host", "restart")
    if ($restart.kind -cne 'result' -or $restart.data.state -cnotin @('Running','Degraded') -or
        $restart.data.processId -eq $priorHost.processId -or (Get-Process -Id $priorHost.processId -ErrorAction SilentlyContinue)) {
        throw 'Host restart did not return a ready replacement after the original process exited.'
    }

    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 500
        $status = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        $entry = @($status.data.instances) | Where-Object { $_.instanceId -eq $instanceId } | Select-Object -First 1
    } while (($null -eq $entry -or $entry.workerConnected -ne $true) -and [DateTime]::UtcNow -lt $deadline)
    if ($null -eq $entry -or $entry.workerConnected -ne $true) {
        throw "The CLI status response did not show the connected signed Worker: $($entry | ConvertTo-Json -Compress)"
    }

    $topology = Invoke-MirrorPulseCli @("--json", "--developer-mode", "adapter", "list")
    $rootDirectory = @($topology.data.roots) |
        Where-Object { $_.instanceId -eq $instanceId } |
        Select-Object -First 1 -ExpandProperty directoryName
    if ([string]::IsNullOrWhiteSpace($rootDirectory)) {
        throw "The Adapter instance did not register a first-level root."
    }
    $mappedRoot = Join-Path $syncRoot $rootDirectory
    $managedRoots = Invoke-MirrorPulseCli @("--json", "--developer-mode", "root", "list")
    $managedRoot = @($managedRoots.data) | Where-Object { $_.root.instanceId -eq $instanceId } | Select-Object -First 1
    $registeredRoot = @($topology.data.roots) | Where-Object { $_.instanceId -eq $instanceId } | Select-Object -First 1
    [ordered]@{schemaVersion=1;instanceId=$instanceId;rootId=$registeredRoot.rootId
        rootKey=$registeredRoot.uniquenessKey;directoryName=$rootDirectory} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot '.mp-cli-fixture.json') -Encoding utf8
    if ($null -eq $managedRoot -or $managedRoot.root.rootId -ne $registeredRoot.rootId -or
        $managedRoot.root.directoryName -ne $rootDirectory -or $managedRoot.syncState -ne "Active" -or
        $null -ne $managedRoot.pendingRename) {
        throw "The CLI root status did not preserve the configured stable root and availability."
    }
    Assert-CliNamespaceRoot -Phase InitialRoot -ExpectedState Active

    $replayed = Invoke-MirrorPulseCli ($installArgs + '--wait')
    $afterReplay = Invoke-MirrorPulseCli @('--json', '--no-start', 'adapter', 'list')
    if ($replayed.data.resultReference -cne $installId -or @($afterReplay.data.installations).Count -ne $installedCount) {
        throw 'Replaying the installation after restart duplicated or changed its result.'
    }
    $refreshReceipt = Invoke-MirrorPulseCli @('--json', '--developer-mode', 'sync', 'refresh', '--force', '--wait')
    if ($refreshReceipt.data.state -cne 'completed') { throw 'Background refresh did not complete.' }
    $refresh = Invoke-MirrorPulseCli @('--json', '--no-start', 'sync', 'status')
    if ($refresh.kind -ne "result") { throw "The CLI refresh response is invalid." }
    $initialInstance = @($refresh.data.instances | Where-Object instanceId -CEQ $instanceId)
    $initialPoll = @($initialInstance.remotePolling | Where-Object rootId -CEQ $registeredRoot.rootId)
    if ($initialPoll.Count -ne 1 -or $initialPoll[0].phase -cne 'Current' -or
        $null -ne $initialPoll[0].reason -or $null -eq $initialPoll[0].lastSuccessfulScan) {
        throw 'The signed Worker did not complete its initial remote scan for the registered root.'
    }

    $mappedFixture = Join-Path $mappedRoot $initialFile
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (-not (Test-Path -LiteralPath $mappedFixture) -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 500
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "sync", "refresh") | Out-Null
    }
    if (-not (Test-Path -LiteralPath $mappedFixture)) {
        throw "The signed Adapter file was not listed through the Cloud Files root."
    }

    $range = [byte[]]::new(5)
    $stream = [IO.File]::Open($mappedFixture, [IO.FileMode]::Open,
        [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        [void]$stream.Seek(7, [IO.SeekOrigin]::Begin)
        $count = $stream.Read($range, 0, $range.Length)
    }
    finally {
        $stream.Dispose()
    }
    if ($count -ne 5 -or [Text.Encoding]::ASCII.GetString($range) -ne "789AB") {
        throw "The Cloud Files range read returned the wrong bytes."
    }

    if ($Coalescing) {
        $coalescingEvidence = Invoke-CliCoalescingContentConflict -InvokeCli { param($arguments,[int]$exitCode=0) Invoke-MirrorPulseCli -Arguments $arguments -ExpectedExitCode @($exitCode) } `
            -WaitHostStopped { Wait-MirrorPulseHostStopped } `
            -ReadStoppedAudit { param($completed) Invoke-CliStoppedCoalescingOracle -ProbeAssembly $script:probeAssembly -FixtureRoot $runRoot -Completed $completed -Action $CoalescingAction -ControlledCreate:$CreateConflict -MovedFile:$MoveConflict -MoveOnly:$MoveOnlyConflict } `
            -ReadStoppedEdit {
                param([bool]$intermediate)
                Read-CliStoppedCoalescingEdit -ProbeAssembly $script:probeAssembly -FixtureRoot $runRoot -MovedFile:($MoveConflict -or $MoveOnlyConflict) -IntermediateMove:$intermediate
            } `
            -InspectOnlineSeed {
                $inspection = Invoke-CliFixtureProbe -Mode inspect -Phase BeforeCoalescingDisable
                $target = @($inspection.items | Where-Object role -CEQ 'RoundTripFile')
                if ($target.Count -ne 1) { throw 'The independent probe did not inspect the exact KeepRemote seed.' }
                @{ nativeInspected = $true; native = $target[0]; nativeIdentitySha256 = $inspection.roundTripIdentitySha256 }
            } `
            -ResolveChoice { param($conflict,$choiceAction,$preservation) Invoke-CliCoalescingChoice -CliPath $script:cliExecutable -FixtureRoot $runRoot -ConflictId $conflict -Action $choiceAction -PreservationOptions $preservation } `
            -RecordControlledMove {
                param([guid]$operation,[guid]$intermediateOperation)
                $marker=[ordered]@{schemaVersion=1;instanceId=$instanceId;rootId=$registeredRoot.rootId
                    rootKey=$registeredRoot.uniquenessKey;directoryName=$rootDirectory;controlledMoveOperationId=$operation.ToString('D')}
                if($intermediateOperation -ne [guid]::Empty){$marker.intermediateMoveOperationId=$intermediateOperation.ToString('D')}
                $marker | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot '.mp-cli-fixture.json') -Encoding utf8
            } `
            -Action $CoalescingAction `
            -ArchiveLocal:$ArchiveLocal -ControlledCreate:$CreateConflict `
            -EmptyCreate:$EmptyCreate `
            -MovedFile:$MoveConflict `
            -MoveOnly:$MoveOnlyConflict `
            -OriginOutageMarker $(if ($RetryOriginOutage) { Join-Path $runRoot '.webdav-unavailable' }) `
            -InstanceId $instanceId -MappedRoot $mappedRoot -SourceRoot $sourceRoot -EvidencePath $EvidencePath
        $coalescingEvidence.packageSha256 = (Get-FileHash -LiteralPath $PackagePath).Hash
        $coalescingEvidence.signatureSha256 = (Get-FileHash -LiteralPath ($PackagePath + '.signature.json')).Hash
        if ($CoalescingAction -ceq 'KeepRemote') {
            $coalescingEvidence.cliExecutableSha256 = (Get-FileHash -LiteralPath $script:cliExecutable).Hash
            $coalescingEvidence.hostExecutableSha256 = (Get-FileHash -LiteralPath $hostExecutable).Hash
            $coalescingEvidence.probeAssemblySha256 = (Get-FileHash -LiteralPath $script:probeAssembly).Hash
        }
    }
    if ($Regression) {
        $onlineRead = Invoke-CliFixtureProbe -Mode read -Phase Online
        $resident = Invoke-MirrorPulseCli @('--json', '--no-start', 'namespace', 'member', 'inspect', "$rootDirectory/nested/fixture.txt")
        if ($resident.data.rootId -cne $registeredRoot.rootId -or $resident.data.contentAvailability -cne 'FullyAvailable' -or
            [string]::IsNullOrWhiteSpace($resident.data.pinState)) {
            throw 'File availability did not match the resident fixture in the registered root.'
        }
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $readStatus = Invoke-MirrorPulseCli @('--json', '--developer-mode', 'status')
            if ($readStatus.data.pendingUploads -eq 0) { break }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($readStatus.data.pendingUploads -ne 0) {
            Write-MirrorPulseUploadDiagnostics
            throw 'Read-only hydration left pending uploads.'
        }
        $availabilityPath = "$rootDirectory/nested/fixture.txt"
        foreach ($action in 'free-space', 'pin') {
            $operationId = [guid]::NewGuid().ToString('D')
            $change = Invoke-MirrorPulseCli @('--json', '--no-start', 'sync', $action, '--path', $availabilityPath, '--wait', '--operation-id', $operationId) -ExpectedExitCode @(0,7)
            if ($change.data.state -cne 'completed') {
                $log = Join-Path $dataRoot 'logs/availability/mirrorpulse.log'
                if (Test-Path -LiteralPath $log) {
                    $entry = Get-Content -LiteralPath $log -Tail 1 | ConvertFrom-Json
                    if ($entry.Fields.operationId -ceq $operationId -and $entry.Fields.availabilityStage -cmatch '^[A-Za-z]+$' -and
                        $entry.Fields.hresult -cmatch '^[0-9A-F]{8}$') {
                        Write-Host "Availability stage $($entry.Fields.availabilityStage) HRESULT $($entry.Fields.hresult)"
                    }
                }
                throw "The signed Worker did not complete $action."
            }
            $actual = Invoke-MirrorPulseCli @('--json', '--no-start', 'namespace', 'member', 'inspect', $availabilityPath)
            $expectedContent = if ($action -eq 'pin') { 'FullyAvailable' } else { 'OnlineOnly' }
            $expectedPin = if ($action -eq 'pin') { 'Pinned' } else { 'Unpinned' }
            if ($change.data.state -cne 'completed' -or $change.data.operationId -cne $operationId -or
                $actual.data.memberId -cne $resident.data.memberId -or $actual.data.nativeItemId -cne $resident.data.nativeItemId -or
                $actual.data.contentAvailability -cne $expectedContent -or $actual.data.pinState -cne $expectedPin) {
                throw "Native file state did not confirm $action."
            }
            Write-Host "Verified $action on the same file: $expectedContent, $expectedPin."
        }
        Invoke-MirrorPulseCli @('--json', '--developer-mode', 'host', 'stop') | Out-Null
        Wait-MirrorPulseHostStopped
        $beforeWriteAudit = Invoke-CliFixtureProbe -Mode audit -Phase BeforeLocalWrite
        if ($beforeWriteAudit.routeVerified -ne $true -or $beforeWriteAudit.readOnlyFileMutations -ne 0 -or
            $beforeWriteAudit.queuedFileMutations -ne 0) { throw 'Hydration recorded a redundant content upload before any local write.' }
        $stoppedRead = Invoke-CliFixtureProbe -Mode read -Phase HostStopped
        if ($stoppedRead.binarySha256 -cne $onlineRead.binarySha256) { throw 'Resident content changed after the Host stopped.' }
        Invoke-MirrorPulseCli @('--json', '--developer-mode', 'host', 'start') | Out-Null
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $restartedReadStatus = Invoke-MirrorPulseCli @('--json', '--developer-mode', 'status')
            $restartedReadInstance = @($restartedReadStatus.data.instances) | Where-Object instanceId -eq $instanceId | Select-Object -First 1
            if ($restartedReadInstance.workerConnected -eq $true) { break }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($restartedReadInstance.workerConnected -ne $true) {
            Write-MirrorPulseUploadDiagnostics
            throw 'The Local Worker did not reconnect for the repeated-read check.'
        }
        Assert-CliNamespaceRoot -Phase RestartedRoot -ExpectedState Active
        $restartedRead = Invoke-CliFixtureProbe -Mode read -Phase HostRestarted
        if ($restartedRead.binarySha256 -cne $onlineRead.binarySha256) { throw 'Resident content changed after the Host restarted.' }

        $roundTrip = Join-Path $sourceRoot "cli-roundtrip.txt"
        Set-Content -LiteralPath $roundTrip -Value "remote-before-local" -NoNewline
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "sync", "refresh") | Out-Null
        $remoteFile = Join-Path $mappedRoot "cli-roundtrip.txt"
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while (-not (Test-Path -LiteralPath $remoteFile) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 500
            Invoke-MirrorPulseCli @("--json", "--developer-mode", "sync", "refresh") | Out-Null
        }
        if (-not (Test-Path -LiteralPath $remoteFile)) {
            throw "The remote Local Adapter change did not reach the Cloud Files root."
        }

        if ([IO.File]::ReadAllText($remoteFile) -ne "remote-before-local") {
            throw "The remote batch did not hydrate the expected content."
        }
        $cursorStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        Invoke-CliFixtureProbe -Mode inspect -Phase BeforeDisable | Out-Null
        $cursorBeforeRestart = @($cursorStatus.data.instances) |
            Where-Object { $_.instanceId -eq $instanceId } |
            Select-Object -First 1 -ExpandProperty cursorFingerprint
        if ([string]::IsNullOrWhiteSpace($cursorBeforeRestart)) {
            throw "The remote batch did not persist an Adapter cursor."
        }

        # Preserve the local change in CfSharp's journal while the instance is offline.
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "instance", "disable",
            "--instance-id", $instanceId) | Out-Null
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "host", "restart") | Out-Null
        try {
            $offlineStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        }
        catch {
            Write-Host "Disabled Host startup diagnostics:"
            $hostOutput = (& $hostExecutable --run-once 2>&1 | Out-String).Trim()
            Write-Host $hostOutput
            throw
        }
        $offlineInstance = @($offlineStatus.data.instances) |
            Where-Object { $_.instanceId -eq $instanceId } | Select-Object -First 1
        if ($null -eq $offlineInstance -or $offlineInstance.phase -ne "Offline") {
            throw "The disabled Adapter instance did not remain offline after the Host restarted."
        }
        Assert-CliNamespaceRoot -Phase DisabledRoot -ExpectedState Disabled
        Invoke-CliFixtureProbe -Mode inspect -Phase InstanceDisabled | Out-Null
        $refused = Invoke-MirrorPulseCli @('--json', '--no-start', 'sync', 'free-space', '--path', $availabilityPath, '--wait') -ExpectedExitCode @(7)
        if ($refused.data.state -cne 'failed') { throw 'A disabled deployment must refuse file release.' }
        $stillPinned = Invoke-MirrorPulseCli @('--json', '--no-start', 'namespace', 'member', 'inspect', $availabilityPath)
        if ($stillPinned.data.pinState -cne 'Pinned' -or $stillPinned.data.contentAvailability -cne 'FullyAvailable') {
            throw 'The file did not remain pinned across restart and disable.'
        }
        $disabledRead = Invoke-CliFixtureProbe -Mode read -Phase InstanceDisabled
        if ($disabledRead.binarySha256 -cne $onlineRead.binarySha256) { throw 'Resident content changed while the Adapter was disabled.' }
        Start-Sleep -Seconds 1
        $baselineStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        $pendingBeforeWrite = $baselineStatus.data.pendingUploads
        $queuedFile = Join-Path $mappedRoot "queued-upload.txt"
        $queuedInput = Join-Path $runRoot "queued-upload-input.txt"
        [IO.File]::WriteAllText($queuedInput, "queued-local-upload")
        $managedParent = Invoke-MirrorPulseCli @("--json", "namespace", "member", "inspect", $rootDirectory, "--directory")
        $preparedImport = Invoke-MirrorPulseCli @("--json", "namespace", "member", "prepare-import",
            $managedParent.data.memberId, "queued-upload.txt", $queuedInput)
        Invoke-MirrorPulseCli @("--json", "namespace", "member", "import", $preparedImport.data.operationId) | Out-Null
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            Start-Sleep -Milliseconds 250
            $queuedStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        } while ($queuedStatus.data.pendingUploads -le $pendingBeforeWrite -and [DateTime]::UtcNow -lt $deadline)
        if ($queuedStatus.data.pendingUploads -le $pendingBeforeWrite) {
            throw "The offline local edit was not retained in the upload journal."
        }
        Write-Host "Offline journal grew from $pendingBeforeWrite to $($queuedStatus.data.pendingUploads) pending upload(s)."
        foreach ($mode in '--preview','--confirm') {
            $blocked = Invoke-MirrorPulseCli @('--json','--no-start','instance','remove',
                '--instance-id',$instanceId,$mode) -ExpectedExitCode @(7)
            if ($blocked.kind -cne 'error' -or $blocked.code -cne 'mp.control.deploymentRemovalBlocked') {
                throw "Removal $mode did not identify the pending upload."
            }
        }

        # Prove persistence while dispatch is still disabled. Restarting immediately after enable
        # races the Worker's first create and turns this check into an ambiguous in-flight mutation.
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "host", "restart") | Out-Null
        $reopened = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        $sourceUpload = Join-Path $sourceRoot "queued-upload.txt"
        if ($reopened.data.pendingUploads -le $pendingBeforeWrite -or (Test-Path -LiteralPath $sourceUpload)) {
            throw "The queued import did not survive the disabled Host restart as pending work."
        }
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "instance", "enable",
            "--instance-id", $instanceId) | Out-Null
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        while (-not (Test-Path -LiteralPath $sourceUpload) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 500
            Invoke-MirrorPulseCli @("--json", "--developer-mode", "status") | Out-Null
        }
        Assert-CliNamespaceRoot -Phase ReenabledRoot -ExpectedState Active
        if (-not (Test-Path -LiteralPath $sourceUpload) -or
            [IO.File]::ReadAllText($sourceUpload) -ne "queued-local-upload") {
            $failedStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
            $failedConflicts = Invoke-MirrorPulseCli @("--json", "--developer-mode", "conflict", "list")
            $failedInstance = @($failedStatus.data.instances) |
                Where-Object { $_.instanceId -eq $instanceId } | Select-Object -First 1
            $sourceNames = (Get-ChildItem -LiteralPath $sourceRoot -File | Select-Object -ExpandProperty Name) -join ","
            Write-MirrorPulseUploadDiagnostics
            throw "The persisted upload was not delivered. Pending=$($failedStatus.data.pendingUploads); " +
                "UploadConflicts=$($failedStatus.data.pendingUploadConflicts); " +
                "Phase=$($failedInstance.phase); Error=$($failedInstance.lastErrorCode); " +
                "Conflicts=$(@($failedConflicts.data.items).Count); SourceFiles=$sourceNames."
        }
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $drainedStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
            if ($drainedStatus.data.pendingUploads -eq 0) { break }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($drainedStatus.data.pendingUploads -ne 0) {
            $instanceStatus = @($drainedStatus.data.instances) | Where-Object instanceId -eq $instanceId | Select-Object -First 1
            Write-MirrorPulseUploadDiagnostics
            Write-Host 'Blocked local operation reasons:'
            @($drainedStatus.data.blockedLocalOperations) | Group-Object reason |
                ForEach-Object { Write-Host "$($_.Name): $($_.Count)" }
            $conflictStatus = Invoke-MirrorPulseCli @('--json', '--developer-mode', 'conflict', 'list')
            Write-Host 'Conflict reasons:'
            @($conflictStatus.data.items) | Group-Object reason |
                ForEach-Object { Write-Host "$($_.Name): $($_.Count)" }
            foreach ($conflictItem in @($conflictStatus.data.items)) {
                $relative = $conflictItem.relativePath.Replace('\', '/')
                $role = if ($relative.EndsWith('/nested/fixture.txt')) { 'HydratedRangeFixture' }
                    elseif ($relative.EndsWith('/cli-roundtrip.txt')) { 'HydratedRoundTripFixture' }
                    elseif ($relative.EndsWith('/queued-upload.txt')) { 'OfflineUploadFixture' }
                    else { 'OtherFixture' }
                Write-Host "Fixture conflict: role=$role; reason=$($conflictItem.reason); source=$($conflictItem.source); localRevisionPresent=$(-not [string]::IsNullOrEmpty($conflictItem.localRevision)); remoteRevisionPresent=$(-not [string]::IsNullOrEmpty($conflictItem.remoteRevision))."
            }
            throw "The upload journal did not drain. Pending=$($drainedStatus.data.pendingUploads); " +
                "UploadConflicts=$($drainedStatus.data.pendingUploadConflicts); " +
                "Phase=$($instanceStatus.phase); Error=$($instanceStatus.lastErrorCode)."
        }

        $invokeLabelCli = {
            param($arguments, [int[]]$exitCodes = @(0))
            Invoke-MirrorPulseCli -Arguments $arguments -ExpectedExitCode $exitCodes
        }
        $rootLabelLifecycle = Invoke-CliRootLabelLifecycle -InvokeCli $invokeLabelCli `
            -RootId $registeredRoot.rootId -InstanceId $instanceId -DirectoryName $rootDirectory `
            -SyncRoot $syncRoot -SourceRoot $sourceRoot -EvidencePath $EvidencePath
        if ($EvidencePath) {
            $rootLabelOriginals = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))) 'cli-regression.originals/root-labels'
            Assert-CliRootLabelLifecycleEvidence -Evidence $rootLabelLifecycle -OriginalsDirectory $rootLabelOriginals
        }

        $rootLabelCancellations = Invoke-CliRootLabelCancellationLifecycle -InvokeCli $invokeLabelCli `
            -RootId $registeredRoot.rootId -InstanceId $instanceId -DirectoryName $rootDirectory `
            -SyncRoot $syncRoot -SourceRoot $sourceRoot -EvidencePath $EvidencePath
        if ($EvidencePath) {
            $cancellationOriginals = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))) 'cli-regression.originals/root-cancellations'
            Assert-CliRootLabelCancellationEvidence -Evidence $rootLabelCancellations -OriginalsDirectory $cancellationOriginals
        }

        # Exercise Label transitions against the baseline before creating the two replacement upload generations.
        $activeReplacement = Invoke-CliActiveReplacement -InvokeCli $invokeLabelCli `
            -WaitForHost { Wait-MirrorPulseHostReady } -FixtureRoot $runRoot -DirectoryName $rootDirectory `
            -InstanceId $instanceId -RootId $registeredRoot.rootId -EvidencePath $EvidencePath
        $markerPath = Join-Path $runRoot '.mp-cli-fixture.json'
        $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json -AsHashtable
        $marker.controlledReplacementOperationId = $activeReplacement.operationId
        $marker | ConvertTo-Json | Set-Content -LiteralPath $markerPath -Encoding utf8

        # Both sides change while the Host is stopped. The conflict must survive another restart.
        Invoke-MirrorPulseCli @("--json", "--developer-mode", "host", "stop") | Out-Null
        Wait-MirrorPulseHostStopped
        $afterWriteAudit = Invoke-CliFixtureProbe -Mode audit -Phase AfterLocalWrite
        if ($afterWriteAudit.routeVerified -ne $true -or $afterWriteAudit.readOnlyFileMutations -ne 0 -or
            $afterWriteAudit.queuedFileMutations -lt 1 -or $afterWriteAudit.acknowledgedQueuedFileMutations -ne $afterWriteAudit.queuedFileMutations) {
            throw 'The retained intent audit did not distinguish repeated reads from the actual queued local write.'
        }
        $replacementAudit = $afterWriteAudit.activeReplacement
        if ($replacementAudit.operationId -cne $activeReplacement.operationId -or
            $replacementAudit.memberId -cne $activeReplacement.memberId -or
            $replacementAudit.nativeItemId -cne $activeReplacement.nativeItemId -or
            $replacementAudit.backupSha256 -cne $activeReplacement.originalSha256 -or
            $replacementAudit.contentSha256 -cne $activeReplacement.replacementSha256 -or
            @($replacementAudit.acknowledgedMutations | Where-Object sha256 -ceq $activeReplacement.replacementSha256).Count -ne 1 -or
            @($replacementAudit.acknowledgedMutations | Where-Object sha256 -ceq $activeReplacement.laterSha256).Count -ne 1 -or
            @($replacementAudit.acknowledgedMutations).Count -ne 2) {
            throw 'The stopped Host audit did not verify the first backup and both original acknowledged save generations.'
        }
        if ($EvidencePath) {
            $originals = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))) 'cli-regression.originals/active-replacement'
            $replacementAudit | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $originals 'stopped-audit.json') -Encoding utf8
        }
        [IO.File]::WriteAllText($remoteFile, "local-conflict")
        [IO.File]::WriteAllText($roundTrip, "remote-conflict")
        $startupOriginals = if ($EvidencePath) {
            Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))) 'cli-regression.originals'
        }
        Wait-CliRootLabelHostStart -InvokeCli $invokeLabelCli -Phase 'offline-conflict-start' `
            -PreviousProcessId $activeReplacement.recoveryHostProcessId -OriginalsDirectory $startupOriginals | Out-Null
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $conflicts = Invoke-MirrorPulseCli @("--json", "--developer-mode", "conflict", "list")
            $conflict = @($conflicts.data.items) |
                Where-Object { $_.relativePath -like "*cli-roundtrip.txt" } | Select-Object -First 1
            if ($null -ne $conflict -or [DateTime]::UtcNow -ge $deadline) { break }
            Invoke-MirrorPulseCli @("--json", "--developer-mode", "sync", "refresh") | Out-Null
            Start-Sleep -Milliseconds 500
        } while ($true)
        if ($null -eq $conflict) { throw "The local/remote race did not create a CLI-visible conflict." }
        $conflictId = $conflict.conflictId
        $protected = Invoke-MirrorPulseCli @('--json', '--no-start', 'sync', 'free-space', '--path',
            "$rootDirectory/cli-roundtrip.txt", '--wait') -ExpectedExitCode @(7)
        if ($protected.data.state -cne 'failed' -or [IO.File]::ReadAllText($remoteFile) -cne 'local-conflict' -or
            [IO.File]::ReadAllText($roundTrip) -cne 'remote-conflict') {
            throw 'File release must refuse the unresolved conflict and preserve both original versions.'
        }
        Write-Host 'Verified free-space refusal with both conflicting versions intact.'
    }

    # The coalescing oracle deliberately returns with the Host stopped.
    # Restore the running precondition for this shared restart assertion.
    if ($Coalescing) { Invoke-MirrorPulseCli @('--json', '--developer-mode', 'host', 'start') | Out-Null }
    $beforeFinalRestart = Invoke-MirrorPulseCli @('--json', '--no-start', 'host', 'status')
    if ($beforeFinalRestart.kind -cne 'result' -or $beforeFinalRestart.data.processId -le 0) {
        throw 'The original Host process is required before the final restart.'
    }
    $exportId = [guid]::NewGuid().ToString('D')
    $exportArgs = @('--json','--no-start','diagnostics','--operation-id',$exportId)
    $preview = Invoke-MirrorPulseCli ($exportArgs + '--preview')
    if ($preview.data.operationId -cne $exportId -or $preview.data.includeLogs -or
        (Test-Path -LiteralPath $preview.data.packagePath)) { throw 'Preview published a file or changed the export request.' }
    $accepted = Invoke-MirrorPulseCli -Arguments ($exportArgs + '--detach') -ExpectedExitCode @(11)
    if ($accepted.data.state -cne 'accepted' -or $accepted.data.operationId -cne $exportId) {
        throw 'The detached export must acknowledge the requested operation before reporting completion.'
    }
    # Exercise separate same-user processes against one Host. The observer
    # reads persisted transitions even when the ZIP was published immediately.
    $watch = [Diagnostics.ProcessStartInfo]::new($script:cliExecutable)
    $watch.UseShellExecute = $false
    $watch.RedirectStandardOutput = $true
    $watch.CreateNoWindow = $true
    foreach ($word in @('--json=2','--no-start','--timeout','30','operation','watch','--operation-id',$exportId)) {
        $watch.ArgumentList.Add($word)
    }
    $observer = [Diagnostics.Process]::Start($watch)
    try {
        $observations = $observer.StandardOutput.ReadToEndAsync()
        $export = Invoke-MirrorPulseCli ($exportArgs + '--wait')
        if (-not $observer.WaitForExit(35000) -or $observer.ExitCode -ne 0) { throw 'Concurrent watch failed.' }
        $events = @($observations.GetAwaiter().GetResult() -split '\r?\n' | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
        if ($events.Count -ne 3 -or ($events.data.state -join ',') -cne 'accepted,running,completed' -or
            ($events.data.cursor -join ',') -cne '1,2,3' -or $events[0].terminal -or $events[1].terminal -or
            -not $events[2].terminal -or $events[2].data.resultReference -cne $export.data.resultReference -or
            @($events | Where-Object { $_.data.operationId -cne $exportId -or $_.payloadType -cne 'operation' }).Count) {
            throw 'Concurrent watch and wait disagree on the original export.'
        }
    } finally { $observer.Dispose() }
    if ($export.data.resultReference -cne $preview.data.packagePath -or $export.data.state -cne 'completed' -or $export.data.operationId -cne $exportId) {
        throw 'Waiting must return the original completed export.'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($export.data.resultReference)
    try {
        if ($zip.Entries.Count -ne 1 -or $zip.Entries[0].FullName -cne 'diagnostics.jsonl' -or $zip.Entries[0].Length -le 0) {
            throw 'The snapshot export must contain only the diagnostic event stream.'
        }
    } finally { $zip.Dispose() }
    $originalHash = (Get-FileHash -LiteralPath $export.data.resultReference).Hash
    # The final restart audits the complete replacement history and offline conflict tree.
    $restart = Invoke-MirrorPulseCli @("--json", "--developer-mode", "--timeout", "90", "host", "restart")
    $afterFinalRestart = Invoke-MirrorPulseCli @('--json', '--no-start', 'host', 'status')
    if ($restart.kind -cne 'result' -or $restart.data.state -cnotin @('Running','Degraded') -or
        $restart.data.processId -eq $beforeFinalRestart.data.processId -or
        $afterFinalRestart.data.processId -ne $restart.data.processId -or
        (Get-Process -Id $beforeFinalRestart.data.processId -ErrorAction SilentlyContinue)) {
        throw 'Host restart must return the same ready replacement observed by the next read-only command.'
    }
    $resumed = Invoke-MirrorPulseCli @('--json=2','--no-start','operation','watch','--operation-id',$exportId,'--cursor','2')
    if (-not $resumed.terminal -or $resumed.data.cursor -ne 3 -or $resumed.data.operationId -cne $exportId -or
        $resumed.data.resultReference -cne $export.data.resultReference) {
        throw 'Watch resume after restart did not return the same terminal event.'
    }
    $reread = Invoke-MirrorPulseCli ($exportArgs + '--wait')
    $cancelled = Invoke-MirrorPulseCli @('--json','--no-start','operation','cancel','--operation-id',$exportId)
    if ($reread.data.state -cne 'completed' -or $reread.data.resultReference -cne $export.data.resultReference -or
        (Get-FileHash -LiteralPath $reread.data.resultReference).Hash -cne $originalHash -or
        $cancelled.data.cancellation -cne 'terminal' -or $cancelled.data.state -cne 'completed') {
        throw 'Restart must preserve the published ZIP and the immutable terminal operation.'
    }
    Write-Host 'Detached diagnostic export, wait, restart, replay and late cancellation verified.'
    if ($startupOriginals) {
        $beforeFinalRestart | ConvertTo-Json -Depth 12 |
            Set-Content -LiteralPath (Join-Path $startupOriginals 'final-restart-before.json') -Encoding utf8
        $restart | ConvertTo-Json -Depth 12 |
            Set-Content -LiteralPath (Join-Path $startupOriginals 'final-restart-result.json') -Encoding utf8
        $afterFinalRestart | ConvertTo-Json -Depth 12 |
            Set-Content -LiteralPath (Join-Path $startupOriginals 'final-restart-after.json') -Encoding utf8
    }
    $listed = Invoke-MirrorPulseCli @("--json", "--developer-mode", "instance", "list")
    if (-not (@($listed.data.instances) | Where-Object { $_.instanceId -eq $instanceId })) {
        throw "The instance was not retained across a CLI Host restart."
    }
    if ($Regression) {
        $persisted = Invoke-MirrorPulseCli @("--json", "--developer-mode", "conflict", "list")
        if (-not (@($persisted.data.items) | Where-Object { $_.conflictId -eq $conflictId })) {
            throw "The conflict was not retained across a CLI Host restart."
        }
        $persistedStatus = Invoke-MirrorPulseCli @("--json", "--developer-mode", "status")
        $cursorAfterRestart = @($persistedStatus.data.instances) |
            Where-Object { $_.instanceId -eq $instanceId } |
            Select-Object -First 1 -ExpandProperty cursorFingerprint
        if ([string]::IsNullOrWhiteSpace($cursorAfterRestart)) {
            throw "The Adapter cursor was not retained across a CLI Host restart."
        }
    }

    Invoke-MirrorPulseCli @("--json", "--developer-mode", "host", "stop") | Out-Null
    Wait-MirrorPulseHostStopped
    if ($WebDavConflict) {
        $webDavSource.StandardInput.WriteLine('stop')
        $webDavSource.StandardInput.Flush()
        if (!$webDavSource.WaitForExit(15000) -or $webDavSource.ExitCode -ne 0) { throw 'The fixture source could not close normally.' }
        $http = Get-Content -LiteralPath (Join-Path $runRoot 'webdav-server.json') -Raw | ConvertFrom-Json
        $expectedDeletes = [int]($CoalescingAction -ceq 'DeleteRemote')
        $expectedPuts = [int]($CoalescingAction -ceq 'Retry' -and !$RetryOriginOutage)
        $originalHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($fixtureBytes))
        $observedHash = (Get-FileHash -LiteralPath (Join-Path $sourceRoot $initialFile)).Hash
        if ($http.schemaVersion -ne 1 -or !$http.stopped -or !$http.fileBacked -or $http.reads -lt 1 -or
            $http.deletes -ne $expectedDeletes -or $http.puts -ne $expectedPuts -or $observedHash -cne $originalHash -or
            ($RetryOriginOutage -and $http.unavailableRequests -lt 1)) {
            throw 'The origin did not observe the expected mutation count and unchanged control file.'
        }
        $coalescingEvidence['webDav'] = $http
    }
    Write-CliFixtureExecutionObservations -EvidencePath $EvidencePath -HydrationReads $hydrationReads.ToArray() `
        -HydrationAudits $hydrationAudits.ToArray() -NamespaceAudits $namespaceAudits.ToArray()
    Write-Output "Verified CLI -> Host -> Worker integration for $Runtime ($instanceId)."
}
catch {
    $primaryFailure = $_
    try { Write-CliFixtureFailure -Failure $primaryFailure -Phase Execution -EvidencePath $EvidencePath -FixtureRoot $runRoot -DataRoot $dataRoot }
    catch { Write-Host "Original fixture failure recording also failed: $($_.Exception.GetType().Name)." }
    try {
        Write-CliFixtureStartupObservations -EvidencePath $EvidencePath -HydrationReads $hydrationReads.ToArray() -HydrationAudits $hydrationAudits.ToArray() -NamespaceAudits $namespaceAudits.ToArray() -ReadLifecycle {
            $text = (& $script:cliExecutable --json --no-start host status 2>&1 | Out-String).Trim()
            if ($LASTEXITCODE -ne 0) { throw [IO.IOException]::new('The lifecycle observer was unavailable.') }
            $text | ConvertFrom-Json
        }
    } catch { Write-Host "Startup observation recording also failed: $($_.Exception.GetType().Name)." }
    if ($Coalescing) {
        try {
            Invoke-MirrorPulseCli @('--json', '--developer-mode', 'host', 'stop') | Out-Null
            Wait-MirrorPulseHostStopped
            Invoke-CliCoalescingEditFailureObservation -ProbeAssembly $script:probeAssembly -FixtureRoot $runRoot -EvidencePath $EvidencePath -MovedFile:($MoveConflict -or $MoveOnlyConflict)
        } catch { Write-Host "Stopped coalescing edit observation also failed: $($_.Exception.GetType().Name)." }
    }
    throw $primaryFailure
}
finally {
    Invoke-CliFixtureTeardown -PrimaryFailure $primaryFailure -RecordFailure {
        param($failure)
        Write-CliFixtureFailure -Failure $failure -Phase Cleanup -EvidencePath $EvidencePath -FixtureRoot $runRoot -DataRoot $dataRoot
    } -Cleanup {
    if ($null -ne $script:cliExecutable -and (Test-Path -LiteralPath $script:cliExecutable)) {
        try {
            & $script:cliExecutable --json --developer-mode host stop 2>$null | Out-Null
        } catch {
        }
    }
    if ($null -ne $hostProcess -and -not $hostProcess.HasExited) {
        $hostProcess.Kill($true)
        $hostProcess.WaitForExit()
    }
    if ($webDavSource) {
        try {
            if (!$webDavSource.HasExited) {
                $webDavSource.Kill()
                if (!$webDavSource.WaitForExit(15000)) { throw 'Fixture origin was still running.' }
            }
        } finally { $webDavSource.Dispose() }
    }
    Remove-Item Env:\MIRRORPULSE_DATA_ROOT -ErrorAction SilentlyContinue
    Remove-Item Env:\MIRRORPULSE_SYNC_ROOT -ErrorAction SilentlyContinue
    Remove-Item Env:\MIRRORPULSE_HOST_PATH -ErrorAction SilentlyContinue
    Remove-Item Env:\MIRRORPULSE_DEVELOPER_MODE -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $runRoot) {
        $cleanupRoot = [IO.Path]::GetFullPath($runRoot)
        $cleanupParent = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
        if ([IO.Path]::GetDirectoryName($cleanupRoot) -cne $cleanupParent -or
            [IO.Path]::GetFileName($cleanupRoot) -cnotmatch '\AMirrorPulse-cli-integration-[0-9a-f]{32}\z' -or
            (Get-Item -LiteralPath $cleanupRoot -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw 'The cleanup target is outside the isolated CLI fixture.'
        }
        if (Test-Path -LiteralPath (Join-Path $cleanupRoot '.mp-cli-fixture.json')) {
            $cleanup = Invoke-CliFixtureProbe -Mode cleanup -Phase Teardown
            if ($cleanup.exclusiveCatalogOwner -ne $true -or
                ($cleanup.protectedNamespace -eq $true -and ($cleanup.validatedObjects -lt 1 -or
                    $cleanup.restoredObjects -ne $cleanup.validatedObjects -or $cleanup.cloudRootUnregistered -ne $true)) -or
                ($cleanup.protectedNamespace -eq $false -and ($cleanup.validatedObjects -ne 0 -or $cleanup.restoredObjects -ne 0)) -or
                $null -eq $cleanup.protectedNamespace) {
                throw 'The isolated fixture permission cleanup was incomplete.'
            }
        }
        Remove-Item -LiteralPath $cleanupRoot -Recurse -Force -ErrorAction Stop
        if (Test-Path -LiteralPath $cleanupRoot) { throw 'The isolated CLI fixture workspace was not removed.' }
    }
    }
}
if ($Coalescing) {
    $coalescingEvidence.teardownCompleted = $true
    $coalescingEvidence | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $EvidencePath -Encoding utf8
    if ($RequirePureMoveJournal -and
        ($coalescingEvidence.rawEffect -cne 'MoveFile' -or
         $coalescingEvidence.originalContentObservationCount -ne 0 -or
         $coalescingEvidence.originalCount -ne 2 -or
         @($coalescingEvidence.originalMoveJournalOperationIds).Count -ne 2)) {
        throw "Pure rename requires raw MoveFile and exactly two original Move notifications. Observed $($coalescingEvidence.rawEffect), $($coalescingEvidence.originalCount) originals and $($coalescingEvidence.originalContentObservationCount) content notifications."
    }
    return
}
if ($EvidencePath) {
    [ordered]@{
        schemaVersion=2;runtime=$Runtime;regression=$Regression.IsPresent;rangeRead=$true
        offlineQueueRetained=$Regression.IsPresent;uploadJournalDrained=$Regression.IsPresent
        conflictPersisted=$Regression.IsPresent;cursorPersisted=$Regression.IsPresent
        hydration=[ordered]@{reads=@($hydrationReads.ToArray());audits=@($hydrationAudits.ToArray())}
        namespace=[ordered]@{defaultHostIntegrated=$true;audits=@($namespaceAudits.ToArray())}
        rootLabels=$rootLabelLifecycle
        rootCancellations=$rootLabelCancellations
        activeReplacement=$activeReplacement
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $EvidencePath -Encoding utf8
}
