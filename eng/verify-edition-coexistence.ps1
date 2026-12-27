[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EvidencePath,
    [ValidateSet('X64', 'Arm64')][string]$ExpectedArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString(),
    [string]$DirectLocalPackagePath,
    [ValidatePattern('\A[0-9A-Fa-f]{64}\z')][string]$DirectLocalPackageSha256,
    [string]$StandardAdapterBundleDirectory,
    [ValidateSet('en-US','zh-CN','ar-SA','fr-FR','ru-RU','es-ES')][string]$FirstUseLocale,
    [ValidateSet('none','running','stopped','offline','remount','release','prepared')][string]$RemovalScenario = 'none',
    [switch]$RunInstalledSoak,
    [switch]$VerifyInstalledAuthorization,
    [switch]$VerifyDesktopLanguages,
    [switch]$VerifyDesktopTray,
    [switch]$VerifyDisplayScale,
    [switch]$VerifyDesktopAccessibility,
    [switch]$DesktopComparison
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'installed-process-images.ps1')
. (Join-Path $PSScriptRoot 'installed-startup-diagnostics.ps1')
. (Join-Path $PSScriptRoot 'installed-app-runtime.ps1')
$os = Get-CimInstance Win32_OperatingSystem
$architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
if ($os.ProductType -ne 1 -or [version]$os.Version -lt [version]'10.0.26100.0' -or
    $architecture -ine $ExpectedArchitecture -or $architecture -notin @('X64', 'Arm64')) {
    throw "Edition coexistence verification requires a clean Windows 11 $ExpectedArchitecture desktop test account."
}
$runtime = 'win-' + $architecture.ToLowerInvariant()
$localAdapterId = 'com.mirrorpulse.adapter.local'
if ([bool]$DirectLocalPackagePath -xor [bool]$DirectLocalPackageSha256) {
    throw 'A direct Local edition requires both the published package path and its SHA256.'
}
if ($RunInstalledSoak -and (!$DirectLocalPackagePath -or $VerifyInstalledAuthorization)) {
    throw 'The installed soak needs the signed direct Local test configuration.'
}
if ($DirectLocalPackagePath -and $VerifyInstalledAuthorization) {
    throw 'Run the installed authorization fixture separately so its catalog is empty.'
}
if ($StandardAdapterBundleDirectory -and ($DirectLocalPackagePath -or $VerifyInstalledAuthorization -or $RemovalScenario -ne 'none')) {
    throw 'Run the standard first-use fixture separately so its first deployment starts with an empty catalog.'
}
if ($RemovalScenario -ne 'none' -and (!$DirectLocalPackagePath -or $VerifyInstalledAuthorization -or
    $RunInstalledSoak -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $architecture -ine 'Arm64')) {
    throw 'Direct removal requires the signed Local fixture on a disposable hosted ARM64 desktop.'
}
$directPackage = $null
if ($FirstUseLocale -and (!$StandardAdapterBundleDirectory -or $VerifyDesktopLanguages -or $VerifyDesktopTray -or
    $VerifyDisplayScale -or $VerifyDesktopAccessibility -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted')) {
    throw 'Run localized first use separately on a disposable hosted desktop.'
}
$directManifest = $null
if ($DirectLocalPackagePath) {
    $directPackage = Get-Item -LiteralPath $DirectLocalPackagePath
    if ($directPackage.PSIsContainer -or $directPackage.Extension -ine '.mpadapter' -or
        (Get-FileHash -LiteralPath $directPackage.FullName).Hash -ine $DirectLocalPackageSha256) {
        throw 'The direct Local package does not match its published SHA256.'
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($directPackage.FullName)
    try {
        $entry = $archive.GetEntry('manifest.json')
        if (!$entry -or $entry.Length -gt 32KB) { throw 'The direct Local package has no bounded manifest.' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $directManifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $archive.Dispose() }
    if ($directManifest.adapterId -cne $localAdapterId -or $directManifest.schemaVersion -ne 2 -or
        $directManifest.instancePolicy.maximumRootDefinitions -ne 1 -or @($directManifest.rootDefinitions).Count -ne 1 -or
        !$directManifest.presentation -or !$directManifest.entrypoints.$runtime) {
        throw 'The direct edition needs a published schema 2 Local package with one root, a signed form and a matching Worker.'
    }
}
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$sourceSha = git -C $workspace rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $sourceSha -cnotmatch '^[a-f0-9]{40}$' -or
    ($env:GITHUB_SHA -and $env:GITHUB_SHA -cne $sourceSha)) {
    throw 'Could not bind the packages to the selected source commit.'
}
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $temp ('mp-editions-' + [guid]::NewGuid().ToString('N').Substring(0, 12))
$appProject = Join-Path $workspace 'src/MirrorPulse.App/MirrorPulse.App.csproj'
$probeProject = Join-Path $workspace 'tests/MirrorPulse.CfSharp.CrashProbe/MirrorPulse.CfSharp.CrashProbe.csproj'
$probeDirectory = Join-Path $scratch 'probe'
$probeAssembly = Join-Path $probeDirectory 'MirrorPulse.CfSharp.CrashProbe.dll'
$solution = Join-Path $workspace 'MirrorPulse.sln'
$local = [Environment]::GetFolderPath('LocalApplicationData')
$user = [Environment]::GetFolderPath('UserProfile')
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $sid = $identity.User.Value } finally { $identity.Dispose() }
$standard = @{
    Prefix='MirrorPulse'; PackageName='0B72358D-6DC9-479D-8C28-F0232B42A0B3'; Alias='mp.exe'
    ProviderId='d194eacd-c38c-49df-a238-49871f9c8d1b'; Name='MirrorPulse'; EnvironmentPrefix='MIRRORPULSE_'; Fixture='standard'
}
$custom = @{
    Prefix='MirrorPulse.sample-drive'; PackageName='MirrorPulse.SampleDrive'; Alias='sample-drive.exe'
    ProviderId='7e2494ee-f27a-44cd-a564-15dc2eee476e'; Name='Sample Drive'; EnvironmentPrefix='MIRRORPULSE_EDITION_SAMPLE_DRIVE_'; Fixture='custom'
}
$editions = @($standard, $custom)
$evidence = [ordered]@{ schemaVersion=1; sourceSha=$sourceSha; runtime=$runtime; phase='Preflight'; verified=$false; hosts=@() }
$hostAttempt = $null
$directInstallId = $null
$directInstanceId = $null
$directRootId = $null

function Invoke-ShellCheck($Edition, [switch]$Unregister) {
    $action = if ($Unregister) { 'unregister' } else { 'read' }
    $result = (& dotnet $probeAssembly --edition-shell-registration $Edition.Fixture $action | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $result -cnotin @('Present', 'Absent')) {
        throw 'Could not verify an edition Shell registration.'
    }
    $result
}

function Wait-EditionRegistration($Edition, [datetime]$Deadline) {
    # Activation may publish the Shell and native registrations at different times.
    # The final independent read still requires both identities to match.
    do {
        $observation = & dotnet $probeAssembly --edition-shell-registration $Edition.Fixture read 2>&1
        if ($LASTEXITCODE -eq 0 -and ($observation | Out-String).Trim() -ceq 'Present') { return }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $Deadline)
    if ((Invoke-ShellCheck $Edition) -cne 'Present') { throw 'Activation did not restore the edition registration.' }
}

function Wait-EditionHostExit($Edition) {
    $process = Get-Process -Id $Edition.HostId -ErrorAction SilentlyContinue
    if ($process) {
        try {
            if (!$process.WaitForExit(30000)) { throw 'The original edition Host did not exit.' }
        } finally { $process.Dispose() }
    }
}

function Assert-EditionIcon($Edition) {
    $actual = (& dotnet $probeAssembly --edition-shell-registration $Edition.Fixture icon | Out-String).Trim()
    $expected = Join-Path $Edition.Installed.InstallLocation 'Assets/AppIcon.ico'
    if ($LASTEXITCODE -ne 0 -or $actual -ine "$expected,0" -or !(Test-Path -LiteralPath $expected -PathType Leaf)) {
        throw "The $($Edition.Name) Shell icon is not bound to the current package."
    }
    (Get-FileHash -LiteralPath $expected).Hash
}

function Invoke-EditionCli($Edition, [string[]]$Arguments) {
    $result = & $Edition.AliasPath --json @Arguments 2>&1
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        $reason = 'unclassified'
        try {
            $failure = $result | Out-String | ConvertFrom-Json -ErrorAction Stop
            foreach ($value in $failure.code, $failure.data.errorCode, $failure.data.state) {
                if ($value -cmatch '^[a-zA-Z][a-zA-Z0-9._-]{0,100}$') { $reason = $value; break }
            }
        } catch { }
        throw "The $($Edition.Name) CLI command failed (exit $exitCode, $reason)."
    }
    $response = $result | ConvertFrom-Json
    if ($response.kind -cne 'result') { throw 'The installed CLI did not return a result.' }
    $response.data
}

function Start-EditionHostsConcurrently($Editions) {
    $clients = [Collections.Generic.List[object]]::new()
    try {
        foreach ($edition in $Editions) {
            foreach ($attempt in 1..3) {
                $start = [Diagnostics.ProcessStartInfo]::new($edition.AliasPath)
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardOutput = $true
                $start.RedirectStandardError = $true
                foreach ($argument in @('--json', 'host', 'start')) { $start.ArgumentList.Add($argument) }
                $process = [Diagnostics.Process]::Start($start)
                $clients.Add(@{edition=$edition.Name;process=$process;output=$process.StandardOutput.ReadToEndAsync()
                    errors=$process.StandardError.ReadToEndAsync()})
            }
        }
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(60)
        $reports = foreach ($client in $clients) {
            $remaining = [Math]::Max(0, ($deadline - [DateTimeOffset]::UtcNow).TotalMilliseconds)
            if (-not $client.process.WaitForExit([int]$remaining)) {
                throw "A simultaneous cold-start client timed out for $($client.edition)."
            }
            if ($client.process.ExitCode -ne 0) {
                $failure = $client.errors.GetAwaiter().GetResult() | ConvertFrom-Json -ErrorAction SilentlyContinue
                throw "A simultaneous cold-start client failed for $($client.edition) with exit $($client.process.ExitCode) and code $($failure.code)."
            }
            $response = $client.output.GetAwaiter().GetResult() | ConvertFrom-Json
            if ($response.kind -cne 'result' -or $response.data.state -cne 'Running' -or $response.data.processId -le 0) {
                throw 'A simultaneous cold-start client did not return a ready Host.'
            }
            [pscustomobject]@{edition=$client.edition;processId=$response.data.processId;pipe=$response.data.controlPipeName}
        }
        return $reports
    } finally {
        foreach ($client in $clients) {
            try { if (-not $client.process.HasExited) { $client.process.Kill() } }
            finally { $client.process.Dispose() }
        }
    }
}

function Get-EditionDataRoots($Edition) {
    $packageData = Join-Path (Join-Path $local 'Packages') $Edition.Installed.PackageFamilyName
    (Join-Path $local $Edition.Prefix)
    (Join-Path $packageData "LocalCache/Local/$($Edition.Prefix)")
    (Join-Path $packageData "LocalState/$($Edition.Prefix)")
}

function Get-EditionWorkerFailure($Edition, [string]$InstanceId, [DateTimeOffset]$Since, [switch]$Authorization) {
    $directory = if ($Authorization) { 'authorization-workers' } else { 'workers' }
    $records = foreach ($root in Get-EditionDataRoots $Edition) {
        $log = [IO.FileInfo]::new((Join-Path $root "logs/$directory/mirrorpulse.log"))
        if (!$log.Exists -or $log.Length -gt 4MB -or $log.LinkTarget -or $log.Directory.LinkTarget) { continue }
        foreach ($line in Get-Content -LiteralPath $log.FullName -Tail 32) {
            try { $event = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
            if ($event.Code -ceq 'WorkerSessionFailed' -and $event.Fields.instanceId -ceq $InstanceId -and
                [DateTimeOffset]$event.OccurredAt -ge $Since) {
                [pscustomobject]@{ time=$event.OccurredAt; category=$event.Fields.failureCategory
                    hresult=$event.Fields.hresult; nativeError=$event.Fields.workerNativeErrorCode
                    stage=$event.Fields.workerStage; failureCode=$event.Fields.workerFailureCode
                    exitCode=$event.Fields.workerProcessExitCode; deadline=$event.Fields.workerDeadlineExpired
                    pipeConnected=$event.Fields.workerPipeConnected }
            }
        }
    }
    $records | Sort-Object time -Descending | Select-Object -First 1
}

function Assert-EditionProcess($Edition, [int]$ProcessId, [string]$RelativePath) {
    $process = [Diagnostics.Process]::GetProcessById($ProcessId)
    try {
        [uint32]$nameLength = 0
        $result = [MirrorPulse.InstalledProcessImageNative]::GetPackageFullName($process.SafeHandle, [ref]$nameLength, $null)
        if ($result -ne 122 -or $nameLength -lt 2 -or $nameLength -gt 4096) { throw 'The process has no Windows package identity.' }
        $name = [Text.StringBuilder]::new([int]$nameLength)
        $result = [MirrorPulse.InstalledProcessImageNative]::GetPackageFullName($process.SafeHandle, [ref]$nameLength, $name)
        $image = [Text.StringBuilder]::new(32768)
        [uint32]$imageLength = $image.Capacity
        if ($result -ne 0 -or $name.ToString() -cne $Edition.Installed.PackageFullName -or
            -not [MirrorPulse.InstalledProcessImageNative]::QueryFullProcessImageNameW($process.SafeHandle, 0, $image, [ref]$imageLength) -or
            $image.ToString() -ine (Join-Path $Edition.Installed.InstallLocation $RelativePath)) {
            throw 'The process came from a different installed edition.'
        }
    } finally { $process.Dispose() }
}

function Wait-DirectHostAdmission([string]$Observation) {
    # The control plane can accept queries before the deployment is admitted.
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $current = Invoke-EditionCli $custom @('--no-start','host','status')
        if ($current.processId -ne $custom.HostId) { throw 'The restarted Host changed identity.' }
        if ($current.state -ceq 'Running') { break }
        $view = @(Invoke-EditionCli $custom @('--no-start','root','list') | Where-Object { $_.root.rootId -ceq $directRootId })
        $status = Invoke-EditionCli $custom @('--no-start','status')
        $evidence[$Observation] = @{
            state=$current.state; namespaceReady=$view.namespaceReady; recoveryCode=$view.namespaceRecoveryCode
            backgroundFailureCount=@($status.backgroundFailures | Where-Object { $_ }).Count
            workerPhase=$status.instances.phase; workerError=$status.instances.lastErrorCode
        }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'The restarted Host did not reach Running.' }
        Start-Sleep -Milliseconds 500
    } while ($true)
}

function Get-EditionHost($Edition) {
    $hostStatus = Invoke-EditionCli $Edition @('--no-start', 'host', 'status')
    Confirm-EditionHost $Edition $hostStatus
}

function Confirm-EditionHost($Edition, $hostStatus) {
    if ($hostStatus.state -cne 'Running') { throw "The installed Host has not reached Running. State $($hostStatus.state)." }
    Assert-EditionHostIdentity $Edition $hostStatus
    $hostStatus.processId
}

function Assert-EditionHostIdentity($Edition, $hostStatus) {
    if ($hostStatus.processId -le 0 -or
        $hostStatus.controlPipeName -cne "$($Edition.Prefix)-control-v1-$sid") {
        throw 'The installed CLI is not connected to the expected running edition Host.'
    }
    Assert-EditionProcess $Edition $hostStatus.processId 'host\MirrorPulse.Host.exe'
}

function Wait-EditionReady($Edition, [DateTime]$Deadline, [switch]$WaitForAdmission) {
    $observedPid = $null
    do {
        $responseText = & $Edition.AliasPath --json --no-start host status 2>&1
        $hostStatusExit = $LASTEXITCODE
        $startingResponse = $responseText | Out-String | ConvertFrom-Json
        if ($hostStatusExit -eq 0 -and $startingResponse.kind -ceq 'result') {
            $observed = $startingResponse.data
            Assert-EditionHostIdentity $Edition $observed
            if ($observedPid -and $observed.processId -ne $observedPid) { throw 'Host changed during startup.' }
            $observedPid = $observed.processId
            if ($WaitForAdmission -and $observed.state -ceq 'Degraded') {
                # A populated root can still be waiting for namespace admission.
                # Keep the original deadline and require Running from this PID.
                $view = @(Invoke-EditionCli $Edition @('--no-start','root','list'))
                $health = Invoke-EditionCli $Edition @('--no-start','status')
                $observation = if ($Edition -eq $custom) { 'upgradeRecovery' } else { 'localeRecovery' }
                $evidence[$observation] = @{
                    state=$observed.state; namespaceReady=$view.namespaceReady; recoveryCode=$view.namespaceRecoveryCode
                    backgroundFailureCount=@($health.backgroundFailures | Where-Object { $_ }).Count
                    workerPhase=$health.instances.phase; workerError=$health.instances.lastErrorCode
                }
            } elseif ($observed.state -cnotin 'Created','Starting') { break }
        } elseif ($startingResponse.kind -ceq 'error' -and
            $startingResponse.code -cin 'mp.control.hostUnavailable','mp.control.hostBusy','mp.control.requestTimeout') {
            # The UI also polls readiness. Only retry the read, within the original deadline.
            $evidence.coldHostLastTransient = $startingResponse.code
        } else {
            $evidence.coldHostExit = $hostStatusExit
            if ($startingResponse.code -cmatch '^mp\.[A-Za-z.]{1,80}$') { $evidence.coldHostError = $startingResponse.code }
            throw 'The reactivated Host returned a non-transient control error.'
        }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'The reactivated Host did not become available after registration.' }
        Start-Sleep -Milliseconds 250
    } while ($true)
    Confirm-EditionHost $Edition $startingResponse.data
}

function Start-EditionWindow($Edition) {
    $attempt = Get-Date
    $activationPid = [MirrorPulse.EditionActivation]::Start($Edition.Installed.PackageFamilyName + '!App')
    $activation = Get-Process -Id $activationPid -ErrorAction SilentlyContinue
    $image = Join-Path $Edition.Installed.InstallLocation 'MirrorPulse.App.exe'
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    try {
        if ($activation) { $null = $activation.Handle }
        do {
            $windows = @(Get-Process -Name MirrorPulse.App -ErrorAction SilentlyContinue | Where-Object {
                ($_.Id -eq $activationPid -or $_.Path -ieq $image) -and $_.MainWindowHandle -ne [IntPtr]::Zero
            })
            if ($windows.Count -gt 1) { throw 'Two windows claimed the same installed edition.' }
            if ($activation -and $activation.HasExited -and $activation.ExitCode -ne 0) {
                throw "The activation process exited with code $($activation.ExitCode)."
            }
            if ($windows.Count -eq 1 -and (!$activation -or $activation.Id -eq $windows[0].Id -or $activation.HasExited)) {
                Assert-EditionProcess $Edition $windows[0].Id 'MirrorPulse.App.exe'
                return $windows[0].Id
            }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        throw 'The activated edition did not open a window.'
    } catch {
        $log = Join-Path $local "Packages/$($Edition.Installed.PackageFamilyName)/LocalState/desktop-startup-status.txt"
        if (Test-Path -LiteralPath $log -PathType Leaf) {
            $diagnostic = Get-Content -LiteralPath $log -Raw
            if ($diagnostic -cmatch "\A$activationPid ([A-Za-z]+(?: [A-Za-z0-9_.+]+ [A-F0-9]{8})?)\z") {
                $evidence.desktopStartupStage = $Matches[1]
            }
        }
        $crashes = Get-WinEvent -FilterHashtable @{ LogName='Application'; Id=1000,1026; StartTime=$attempt } `
            -MaxEvents 20 -ErrorAction SilentlyContinue
        $evidence.desktopActivationFailure = @(
            foreach ($event in $crashes) {
                if ($event.Message -notmatch '(?i)MirrorPulse\.App\.exe') { continue }
                $exceptionTypes = @([regex]::Matches($event.Message, '\b(?:System|Microsoft|WinRT)(?:\.[A-Za-z_][A-Za-z0-9_]*)*Exception\b') |
                    ForEach-Object Value | Select-Object -Unique -First 10)
                $managedFrames = @([regex]::Matches($event.Message, '(?m)^\s*at\s+((?:MirrorPulse|WinRT|Microsoft\.UI|Microsoft\.Windows|System)\.[A-Za-z_0-9.+<>`]+)\(') |
                    ForEach-Object { $_.Groups[1].Value } | Select-Object -First 20)
                $codes = @([regex]::Matches($event.Message, '(?i)\b0x[0-9a-f]{8}\b') | ForEach-Object Value | Select-Object -Unique -First 8)
                $module = if ($event.Id -eq 1000 -and $event.Properties.Count -gt 7) {
                    $name = [string]$event.Properties[3].Value
                    if ($name -cmatch '\A[A-Za-z0-9_.-]+\z') { $name }
                }
                $offset = if ($module) {
                    $value = [string]$event.Properties[7].Value
                    if ($value -cmatch '\A(?:0x)?[0-9A-Fa-f]{1,16}\z') { $value }
                }
                @{ id=$event.Id; module=$module; offset=$offset; exceptionTypes=$exceptionTypes; frames=$managedFrames; codes=$codes }
            }
        )
        throw
    } finally {
        if ($activation) { $activation.Dispose() }
    }
}

function Hide-EditionWindow($Edition, [int]$WindowId) {
    $coldWindow = [Diagnostics.Process]::GetProcessById($WindowId)
    try {
        if (!$coldWindow.CloseMainWindow()) { throw 'Windows did not send the close request.' }
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $coldWindow.Refresh()
            if ($coldWindow.HasExited) { throw 'Closing the window stopped the tray process.' }
            if ($coldWindow.MainWindowHandle -eq [IntPtr]::Zero) { break }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'The closed window was not hidden.' }
            Start-Sleep -Milliseconds 150
        } while ($true)
    } finally { $coldWindow.Dispose() }
    if ((Get-EditionHost $Edition) -ne $Edition.HostId) { throw 'Closing WinUI stopped the background Host.' }
}

function Show-EditionWindow($Edition) {
    $previous = $Edition.WindowId
    $observed = Start-EditionWindow $Edition
    if ($previous -and $observed -ne $previous) {
        throw "Activation did not reuse the existing $($Edition.Name) application owner."
    }
    $Edition.WindowId = $observed
}

function Stop-EditionFromWindow($Edition, [string]$CurrentLanguage = 'en-US') {
    Show-EditionWindow $Edition
    & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') `
        -ProcessId $Edition.WindowId -Quit -CurrentLanguage $CurrentLanguage
    if ($LASTEXITCODE -ne 0) { throw 'The installed quit command did not complete.' }
    Wait-EditionHostExit $Edition
    $null = & $Edition.AliasPath --json --no-start host status 2>&1
    if ($LASTEXITCODE -eq 0) { throw 'The Host was still running after the edition quit.' }
    $Edition.WindowId = $null
}

function Assert-SignedFormLanguage($Archive, $Labels, $Presentation) {
    $resource = $Archive.GetEntry('forms/config.xml')
    if (!$resource -or $resource.Length -gt 1MB) { throw 'Missing or oversized official form.' }
    $stream = $resource.Open()
    try {
        $reader = [Xml.XmlReader]::Create($stream, [Xml.XmlReaderSettings]@{ DtdProcessing='Prohibit'; XmlResolver=$null })
        try {
            $document = [Xml.XmlDocument]::new()
            $document.Load($reader)
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
    $nodes = $document.SelectNodes('/form/*')
    if (!$nodes.Count -or $nodes.Count -ne $Presentation.controls.Count) { throw 'Unexpected signed form control count.' }
    for ($i = 0; $i -lt $nodes.Count; $i++) {
        $node = $nodes[$i]
        $actual = $Presentation.controls[$i]
        $key = $node.GetAttribute('key')
        $label = if ($key) { $node.GetAttribute('labelKey') } else { $node.GetAttribute('textKey') }
        if (!$label -or !($Labels.$label) -or $actual.label -cne $Labels.$label -or [string]$actual.key -cne $key) {
            throw 'The Host did not preserve the signed field identity and localized label.'
        }
        $options = $node.SelectNodes('option')
        if ($options.Count -ne $actual.options.Count) { throw 'Unexpected signed form option count.' }
        for ($j = 0; $j -lt $options.Count; $j++) {
            $option = $options[$j]
            $label = $option.GetAttribute('labelKey')
            if (!$label -or !($Labels.$label) -or $actual.options[$j].id -cne $option.GetAttribute('id') -or
                $actual.options[$j].label -cne $Labels.$label) { throw 'The Host returned an unexpected signed option.' }
        }
    }
    return $nodes.Count
}

function Get-DeploymentSite($HostFolder, [string]$Site) {
    if ($Site -cnotmatch '\A(Core|CloudFiles|Host):06([0-9A-F]{6}):([0-9A-F]{8})\z') { return }
    $module = if ($Matches[1] -ceq 'CloudFiles') { 'CloudFiles.CfSharp' } else { $Matches[1] }
    $row = [Convert]::ToInt32($Matches[2], 16)
    $offset = $Matches[3]
    $stream = [IO.File]::OpenRead((Join-Path $HostFolder "MirrorPulse.$module.dll"))
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            if ($row -lt 1 -or $row -gt $metadata.MethodDefinitions.Count) { return }
            $method = $metadata.GetMethodDefinition([Reflection.Metadata.Ecma335.MetadataTokens]::MethodDefinitionHandle($row))
            $type = $metadata.GetTypeDefinition($method.GetDeclaringType())
            return @{ type=$metadata.GetString($type.Name); method=$metadata.GetString($method.Name); il=$offset }
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}

function Assert-ConflictMember($Edition, $Original, [switch]$Disabled) {
    if (!$Original.memberId -or !$Original.actualParentMemberId -or !$Original.rootId -or
        !$Original.nativeItemId -or !$Original.relativePath -or $Original.isDirectory -ne $false) {
        throw 'The original first-use member lacks a file identity.'
    }
    $observed = Invoke-EditionCli $Edition @('--no-start','namespace','member','inspect',$Original.relativePath)
    if ($observed.memberId -cne $Original.memberId -or $observed.actualParentMemberId -cne $Original.actualParentMemberId -or
        $observed.rootId -cne $Original.rootId -or $observed.relativePath -cne $Original.relativePath -or
        $observed.isDirectory -ne $false -or ($observed.nativeItemId -and $observed.nativeItemId -cne $Original.nativeItemId)) {
        throw 'The conflict no longer belongs to the original file and parent.'
    }
    if (!$Disabled -and (!$observed.nativeItemId -or $observed.contentAvailability -cne 'FullyAvailable')) {
        throw 'The reconnected file did not retain its original resident placeholder.'
    }
    return [bool]$observed.nativeItemId
}

function Get-FirstUseConflictSnapshots($List, [string]$Instance, $Member) {
    # A single conditional rejection retains a separate conflict for every
    # coalesced journal member. This isolated deployment has only one file.
    if (!$List.items.Count -or $List.nextCursor) { return }
    $reference = $null
    $snapshots = @{}
    foreach ($row in $List.items) {
        if (!$row.relativePath -or $row.instanceId -cne $Instance -or $row.rootId -cne $Member.rootId -or
            $row.relativePath.Replace('\','/') -cne $Member.relativePath.Replace('\','/') -or
            $row.status -cne 'Pending' -or !$row.enabled -or !$row.snapshot -or
            !$row.conflictId -or $snapshots.ContainsKey($row.conflictId)) { return }
        # Remote observations retain their own snapshot and may lack upload
        # revisions. Only the actual rejected upload can supply the actions.
        if ($row.source -ceq 'Upload') {
            if ($row.reason -cne 'StaleRemoteRevision' -or !$row.localRevision -or !$row.remoteRevision) { return }
            if (!$reference) { $reference = $row }
            if ($row.localRevision -cne $reference.localRevision -or $row.remoteRevision -cne $reference.remoteRevision) { return }
        } elseif ($row.source -cnotin 'CfSharpRemote','Protocol') { return }
        $snapshots[$row.conflictId] = $row.snapshot
    }
    if ($reference) { return $snapshots }
}

function New-FirstUseConflict($Edition, [string]$Instance, [string]$LocalPath, [string]$SourcePath, $OriginalMember) {
    $evidence.phase = 'Queue a disabled Local edit for conflict review'
    $baseline = 'Edited from the standard sync folder'
    if (!$Instance -or [IO.File]::ReadAllText($LocalPath) -cne $baseline -or [IO.File]::ReadAllText($SourcePath) -cne $baseline) {
        throw 'The installed first-use fixture is no longer at its confirmed edit.'
    }
    $null = Invoke-EditionCli $Edition @('--no-start','instance','disable','--instance-id',$Instance)
    $until = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $status = Invoke-EditionCli $Edition @('--no-start','status')
        $row = @($status.instances | Where-Object instanceId -CEQ $Instance)
        if ($row.Count -eq 1 -and $row[0].enabled -eq $false -and $row[0].workerConnected -eq $false -and $status.pendingUploads -eq 0) { break }
        if ([DateTime]::UtcNow -ge $until) { throw 'Expected a disabled first-use instance with an empty upload queue.' }
        Start-Sleep -Milliseconds 300
    } while ($true)
    [IO.File]::WriteAllText($LocalPath, 'Pending local review')
    $until = [DateTime]::UtcNow.AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 400
        $status = Invoke-EditionCli $Edition @('--no-start','status')
        if ([DateTime]::UtcNow -ge $until) { throw 'No local edit was queued while disabled.' }
    } while ($status.pendingUploads -lt 1)
    if ([IO.File]::ReadAllText($SourcePath) -cne $baseline) { throw 'The disabled edit reached the source.' }
    $evidence.conflictReview = @{ disabledPending=$status.pendingUploads }
    $evidence.conflictReview.disabledHasNativeIdentity = Assert-ConflictMember $Edition $OriginalMember -Disabled
    $evidence.phase = 'Reconnect signed Local after divergent edits'
    [IO.File]::WriteAllText($SourcePath, 'Independent source review')
    $attempt = [DateTimeOffset]::UtcNow
    try {
        $null = Invoke-EditionCli $Edition @('--no-start','instance','enable','--instance-id',$Instance)
    } catch {
        $failure = $_
        foreach ($root in Get-EditionDataRoots $Edition) {
            $log = [IO.FileInfo]::new((Join-Path $root 'logs/deployments/mirrorpulse.log'))
            if (!$log.Exists -or $log.Length -gt 4MB -or $log.LinkTarget -or $log.Directory.LinkTarget) { continue }
            foreach ($line in Get-Content -LiteralPath $log.FullName -Tail 8) {
                try { $entry = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
                if ($entry.Code -ceq 'DeploymentTransitionFailed' -and $entry.Fields.instanceId -eq $Instance -and
                    [DateTimeOffset]$entry.OccurredAt -ge $attempt -and
                    $entry.Fields.deploymentStage -cin 'StopWorker','RefreshRoot','StartWorker','DrainJournal' -and
                    $entry.Fields.deploymentCheck -cin 'MemberBinding','Anchor','RootLayout','Inventory','Placeholder',
                        'PublicIdentity','Descriptor','Parent','Catalog','Argument','Other') {
                    $evidence.conflictReview.stage = $entry.Fields.deploymentStage
                    $evidence.conflictReview.check = $entry.Fields.deploymentCheck
                    try {
                        $evidence.conflictReview.site = Get-DeploymentSite (Join-Path $Edition.Installed.InstallLocation 'host') $entry.Fields.deploymentSite
                    } catch { $evidence.conflictReview.siteUnavailable = $true }
                }
            }
        }
        try {
            $current = Invoke-EditionCli $Edition @('--no-start','status')
            $active = @($current.instances | Where-Object instanceId -CEQ $Instance)
            if ($active.Count -eq 1) {
                $evidence.conflictReview.reconnect = @{ enabled=$active[0].enabled; connected=$active[0].workerConnected
                    pending=$current.pendingUploads; uploads=$current.pendingUploadConflicts; remote=$current.pendingRemoteConflicts }
            }
        } catch { $evidence.conflictReview.statusUnavailable = $true }
        throw $failure
    }
    $until = [DateTime]::UtcNow.AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 400
        $evidence.phase = 'List conflicts after the Local reconnect'
        $list = Invoke-EditionCli $Edition @('--no-start','conflict','list')
        $evidence.conflictReview.count = @($list.items).Count
        $evidence.conflictReview.staleUploads = @($list.items | Where-Object { $_.source -ceq 'Upload' -and $_.reason -ceq 'StaleRemoteRevision' }).Count
        $evidence.conflictReview.versioned = @($list.items | Where-Object { $_.localRevision -and $_.remoteRevision }).Count
        $evidence.conflictReview.sameRoot = @($list.items | Where-Object { $_.instanceId -ceq $Instance -and $_.rootId -ceq $OriginalMember.rootId }).Count
        $evidence.conflictReview.sources = @($list.items | ForEach-Object { if ($_.source -cin 'Upload','CfSharpRemote','Protocol') { $_.source } })
        $evidence.conflictReview.samePath = @($list.items | Where-Object { $_.relativePath.Replace('\','/') -ceq $OriginalMember.relativePath.Replace('\','/') }).Count
        $snapshots = Get-FirstUseConflictSnapshots $list $Instance $OriginalMember
        if ($snapshots) {
            $evidence.phase = 'Inspect the rejected upload and its available actions'
            $selected = @($list.items | Where-Object source -CEQ 'Upload')[0].conflictId
            $detail = Invoke-EditionCli $Edition @('--no-start','conflict','show','--conflict-id',$selected)
            $evidence.conflictReview.actions = @($detail.actions | Where-Object { $_ -cin 'Retry','DeleteLocal','DeleteRemote' })
            if ($detail.conflictId -ceq $selected -and $detail.snapshot -ceq $snapshots[$selected] -and
                $detail.localRevision -and $detail.remoteRevision -and
                $detail.actions -ccontains 'Retry' -and $detail.actions -ccontains 'DeleteLocal' -and $detail.actions -ccontains 'DeleteRemote') {
                $evidence.conflictReview.originalIdentityVerified = Assert-ConflictMember $Edition $OriginalMember
                return @{ detail=$detail; local=$LocalPath; source=$SourcePath; member=$OriginalMember; snapshots=$snapshots }
            }
        }
    } while ([DateTime]::UtcNow -lt $until)
    throw 'The installed Host did not expose the three expected actions on the original upload.'
}

function Verify-EditionDisplayLanguages($Edition, $Review = $null) {
    $navigation = Join-Path $PSScriptRoot 'verify-installed-navigation.ps1'
    $evidence.displayLanguages = @()
    $current = 'en-US'
    foreach ($next in @('zh-CN','ar-SA','fr-FR','ru-RU','es-ES','en-US','System')) {
        $evidence.phase = "Verify installed display language $current"
        $check = $next -cne 'System'
        $options = @(if ($check) { '-VerifyDisplayLanguage' })
        if ($Review) {
            $evidence.phase = "Open the pending conflict from its $current notification"
            $status = Invoke-EditionCli $Edition @('--no-start','status')
            $notices = @($status.notifications | Where-Object { !$_.snoozed })
            if (!$notices.Count -or @($notices | Where-Object { !$Review.snapshots.ContainsKey($_.conflictId) }).Count -or
                $Review.detail.conflictId -cnotin $notices.conflictId) {
                throw 'The pending upload was not represented in the active notification set.'
            }
            $options += @('-NoticePath', $Review.detail.relativePath, '-NoticeCount', $notices.Count,
                '-NoticeIds', ($notices.conflictId -join ','))
        }
        $result = & powershell.exe -NoLogo -NoProfile -NonInteractive -File $navigation -ProcessId $Edition.WindowId `
            -CurrentLanguage $current -SetDisplayLanguage $next @options
        if ($LASTEXITCODE -ne 0) { throw 'Installed locale verification failed.' }
        # The initial notification can arrive before namespace admission settles,
        # just as it can after a locale restart. Require Running on the same Host.
        $expectedHost = $Edition.HostId
        $evidence.phase = "Confirm the installed Host after $current navigation to $next"
        $readyHost = Wait-EditionReady $Edition ([DateTime]::UtcNow.AddSeconds(45)) -WaitForAdmission
        if ($readyHost -ne $expectedHost) { throw 'Locale navigation replaced the installed Host.' }
        if (!$check) { break }
        $direction = if ($current -ceq 'ar-SA') { 'rtl' } else { 'ltr' }
        $expected = if ($current -ceq 'ar-SA') { "$current|$direction|live-region" } else { "$current|$direction" }
        if (@($result).Count -ne 1 -or [string]$result -cne $expected) {
            throw 'The installed locale did not report the verified layout direction.'
        }
        $observation = @{ locale=$current; direction=$direction; appProcessId=$Edition.WindowId; hostProcessId=$Edition.HostId }
        if ($current -ceq 'ar-SA') { $observation.storeLiveRegion = $true }
        $linkId = [guid]::NewGuid()
        $linkOwner = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-conflict-link.ps1') `
            -Family $Edition.Installed.PackageFamilyName -Edition standard -ConflictId $linkId -CurrentLanguage $current
        if ($LASTEXITCODE -ne 0 -or @($linkOwner).Count -ne 1 -or [int]$linkOwner -ne $Edition.WindowId) {
            throw "Conflict navigation failed in the current owner for $current."
        }
        $observation.localizedMissingConflict = $true
        if ($Review) {
            $original = $Review.detail
            $observation.noticeOpened = $true
            $observation.noticeCount = $notices.Count
            $observation.cancelledActions = @()
            # Activate once. Reopening the same link between actions replaces
            # the page while automation can still see the previous controls.
            $continueOwner = 0
            foreach ($action in 'Retry','DeleteLocal','DeleteRemote') {
                $evidence.phase = "Review $action in $current"
                $owner = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-conflict-link.ps1') `
                    -Family $Edition.Installed.PackageFamilyName -Edition standard -ConflictId $original.conflictId -CurrentLanguage $current `
                    -ReviewAction $action -ExpectedPath $original.relativePath -ExpectedInstance $original.instanceId -ContinueOwner $continueOwner
                if ($LASTEXITCODE -or @($owner).Count -ne 1 -or [int]$owner -ne $Edition.WindowId) {
                    throw "The $action confirmation was not reviewed in the current window."
                }
                $after = Invoke-EditionCli $Edition @('--no-start','conflict','show','--conflict-id',$original.conflictId)
                if ($after.snapshot -cne $original.snapshot -or $after.operation -or $after.status -cne 'Pending' -or
                    $after.actions -cnotcontains $action -or [IO.File]::ReadAllText($Review.local) -cne 'Pending local review' -or
                    [IO.File]::ReadAllText($Review.source) -cne 'Independent source review') {
                    throw 'Cancellation changed a conflict snapshot, submitted an operation or changed file contents.'
                }
                $observation.cancelledActions += $action
                $continueOwner = $Edition.WindowId
            }
            $observation.originalIdentityVerified = Assert-ConflictMember $Edition $Review.member
            $page = Invoke-EditionCli $Edition @('--no-start','conflict','list')
            $remaining = Get-FirstUseConflictSnapshots $page $original.instanceId $Review.member
            if (!$remaining -or $remaining.Count -ne $Review.snapshots.Count) { throw 'The pending upload set changed during review.' }
            foreach ($id in $Review.snapshots.Keys) {
                if ($remaining[$id] -cne $Review.snapshots[$id]) { throw 'Review changed a pending upload snapshot.' }
            }
            $observation.verifiedSnapshots = $remaining.Count
        }
        $evidence.displayLanguages += $observation
        Stop-EditionFromWindow $Edition -CurrentLanguage $current
        $Edition.WindowId = Start-EditionWindow $Edition
        $evidence.phase = "Wait for the installed Host after leaving $current"
        $Edition.HostId = Wait-EditionReady $Edition ([DateTime]::UtcNow.AddSeconds(45)) -WaitForAdmission
        $current = $next
    }
    if (@($evidence.displayLanguages.locale | Sort-Object -Unique).Count -ne 6) {
        throw 'Installed navigation and layout direction were not verified in six languages.'
    }
}

function Build-EditionPackage([string]$PackageDirectory, [string[]]$Overrides) {
    & dotnet build $appProject --configuration Release --runtime $runtime --no-restore `
        -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=true `
        "-p:PackageCertificateThumbprint=$($certificate.Thumbprint)" "-p:AppxPackageDir=$PackageDirectory/" @Overrides | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'An edition MSIX build failed.' }
    $packages = @(Get-ChildItem -LiteralPath $PackageDirectory -Directory | ForEach-Object {
        Get-ChildItem -LiteralPath $_.FullName -Filter '*.msix' -File
    })
    if ($packages.Count -ne 1) { throw 'Expected one product MSIX for an edition.' }
    $archive = [IO.Compression.ZipFile]::OpenRead($packages[0].FullName)
    try {
        if ($archive.Entries.FullName -match '(?i)(^|[/\\])(draft|AGENTS\.md|ROADMAP\d*\.md)([/\\]|$)') {
            throw 'An edition includes private planning or contributor files.'
        }
        $entry = $archive.GetEntry('MirrorPulse.App.dll')
        if (!$entry) { throw 'The MSIX is missing the WinUI managed entry assembly.' }
        $stream = $entry.Open()
        $buffer = [IO.MemoryStream]::new()
        try {
            $stream.CopyTo($buffer)
            $entryPoint = [Reflection.Assembly]::Load($buffer.ToArray()).EntryPoint
            if ($entryPoint.GetCustomAttributesData().AttributeType.FullName -notcontains 'System.STAThreadAttribute') {
                throw 'The packaged WinUI executable entry point must carry STAThread.'
            }
        } finally { $stream.Dispose(); $buffer.Dispose() }
    } finally { $archive.Dispose() }
    $packages[0]
}

function Assert-DirectDeployment($Edition, [string]$InstallId, [string]$InstanceId, [string]$RootId, [string]$Source, [string]$Label) {
    $topology = Invoke-EditionCli $Edition @('--no-start', 'adapter', 'list')
    if (@($topology.installations).Count -ne 1 -or $topology.installations[0].installId -cne $InstallId -or
        @($topology.instances).Count -ne 1 -or $topology.instances[0].instanceId -cne $InstanceId -or
        $topology.instances[0].configuration.sourceDirectory -ine $Source -or @($topology.roots).Count -ne 1 -or
        $topology.roots[0].rootId -cne $RootId -or $topology.roots[0].label -cne $Label) {
        throw 'The signed direct Local deployment and root did not survive the lifecycle change.'
    }
}

$certificate = $null
$cleanupFailed = $false
try {
    New-Item -ItemType Directory -Path $scratch | Out-Null
    & dotnet restore $solution --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed for the standard edition and registration probe.' }
    & dotnet build $probeProject --configuration Release --no-restore --output $probeDirectory
    if ($LASTEXITCODE -ne 0) { throw 'The edition registration probe did not build.' }
    foreach ($edition in $editions) {
        $edition.AliasPath = Join-Path $local "Microsoft/WindowsApps/$($edition.Alias)"
        if ((Get-AppxPackage -Name $edition.PackageName) -or (Test-Path -LiteralPath $edition.AliasPath) -or
            (Test-Path -LiteralPath (Join-Path $user $edition.Prefix)) -or
            (Test-Path -LiteralPath (Join-Path $local $edition.Prefix)) -or (Invoke-ShellCheck $edition) -cne 'Absent' -or
            [Environment]::GetEnvironmentVariable($edition.EnvironmentPrefix + 'SYNC_ROOT') -or
            [Environment]::GetEnvironmentVariable($edition.EnvironmentPrefix + 'DATA_ROOT')) {
            throw 'Use a clean test account with the default paths for both editions.'
        }
    }

    Initialize-InstalledProcessImageReader
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace MirrorPulse {
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IApplicationActivationManager {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string applicationId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    }

    public static class EditionActivation {
        public static int Start(string applicationId) {
            var type = Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"), true);
            var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
            try {
                uint processId;
                manager.ActivateApplication(applicationId, null, 0, out processId);
                return checked((int)processId);
            } finally { Marshal.ReleaseComObject(manager); }
        }
    }
}
'@
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=AppPublisher' `
        -CertStoreLocation 'Cert:\CurrentUser\My' -HashAlgorithm SHA256 -KeyLength 2048
    $cer = Join-Path $scratch 'signing.cer'
    Export-Certificate -Cert $certificate -FilePath $cer | Out-Null
    Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
    $profile = Join-Path $scratch 'edition.props'
    # Give the disposable edition a visibly distinct Windows test icon.
    $testAssets = Join-Path $scratch 'EditionAssets'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../src/MirrorPulse.App/Assets') -Destination $testAssets -Recurse
    Add-Type -AssemblyName System.Drawing
    $iconStream = [IO.File]::Create((Join-Path $testAssets 'AppIcon.ico'))
    try { [Drawing.SystemIcons]::Information.Save($iconStream) } finally { $iconStream.Dispose() }
    [xml]$editionProfile = Get-Content -LiteralPath (Join-Path $workspace 'docs/editions/Sample.props') -Raw
    if ($directPackage) {
        $stagedPackage = Join-Path $scratch 'local.mpadapter'
        Copy-Item -LiteralPath $directPackage.FullName -Destination $stagedPackage
        if ((Get-FileHash -LiteralPath $stagedPackage).Hash -ine $DirectLocalPackageSha256) {
            throw 'The direct Local package changed before staging the MSIX.'
        }
        $signature = $directPackage.FullName + '.signature.json'
        if (Test-Path -LiteralPath $signature -PathType Leaf) {
            Copy-Item -LiteralPath $signature -Destination ($stagedPackage + '.signature.json')
        }
        $editionProfile.Project.PropertyGroup.MirrorPulseEditionDirectAdapter = 'true'
        $group = $editionProfile.Project.AppendChild($editionProfile.CreateElement('ItemGroup'))
        $item = $group.AppendChild($editionProfile.CreateElement('MirrorPulseEditionDefaultAdapter'))
        $item.SetAttribute('Include', $stagedPackage)
        $item.SetAttribute('AdapterId', $localAdapterId)
    }
    $editionProfile.Save($profile)
    $customBuild = @("-p:MirrorPulseEditionProfile=$profile", "-p:ArtifactsPath=$(Join-Path $scratch 'ed')")
    $standardBuild = @()
    if ($StandardAdapterBundleDirectory) {
        $props = & (Join-Path $PSScriptRoot 'prepare-standard-adapter-bundle.ps1') `
            -AggregateDirectory $StandardAdapterBundleDirectory -OutputPath (Join-Path $scratch 'standard-adapters.props')
        $standardBuild = @("-p:MirrorPulseStandardAdapterBundle=$props")
    }
    foreach ($edition in $editions) {
        $evidence.phase = "Build $($edition.Name)"
        $overrides = $standardBuild
        if ($edition -eq $custom) {
            $overrides = $customBuild
            & dotnet restore $solution --locked-mode @overrides
            if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed for the custom edition.' }
        }
        $package = Build-EditionPackage (Join-Path $scratch $edition.Prefix) $overrides
        if ($FirstUseLocale -and $edition.Fixture -ceq 'standard') { $firstUseMsix = $package.FullName }
        $edition.Sha256 = (Get-FileHash -LiteralPath $package.FullName).Hash
        $evidence.phase = "Install $($edition.Name)"
        $edition.InstallAttempted = $true
        Install-EditionWithRuntime -Path $package.FullName -Runtime $runtime
        $edition.Installed = Get-AppxPackage -Name $edition.PackageName
        if (-not $edition.Installed -or $edition.Installed.Architecture.ToString() -ine $architecture -or
            -not (Test-Path -LiteralPath $edition.AliasPath)) {
            throw 'The edition did not register its CLI alias and expected package architecture.'
        }
        $version = & $edition.AliasPath --version
        $expectedBanner = "$($edition.Name) $([IO.Path]::GetFileNameWithoutExtension($edition.Alias)) "
        if ($LASTEXITCODE -ne 0 -or -not $version.StartsWith($expectedBanner, [StringComparison]::Ordinal)) {
            throw 'The installed CLI alias resolved to the wrong edition.'
        }
    }

    $evidence.phase = 'Concurrent cold starts of both installed editions'
    $hostAttempt = [DateTimeOffset]::UtcNow
    $evidence.coldStart = @(Start-EditionHostsConcurrently $editions)
    foreach ($edition in $editions) {
        $evidence.phase = 'Host startup ' + $edition.Name
        $edition.HostId = Get-EditionHost $edition
        $calls = @($evidence.coldStart | Where-Object edition -CEQ $edition.Name)
        if ($calls.Count -ne 3 -or @($calls | Where-Object {
                $_.processId -ne $edition.HostId -or $_.pipe -cne "$($edition.Prefix)-control-v1-$sid"
            }).Count) { throw 'Simultaneous startup clients did not converge on their own edition Host.' }
        $evidence.phase = 'Shell registration ' + $edition.Name
        if ((Invoke-ShellCheck $edition) -cne 'Present') { throw 'A running edition has no Shell root.' }
        $evidence.hosts += @{ identity=$edition.PackageName; packageBound=$true; shellRegistered=$true }
    }
    $hostAttempt = $null
    if ($standard.HostId -eq $custom.HostId) { throw 'Both CLI aliases route to the same Host.' }
    $evidence.phase = 'Read-only help examples'
    $queries = 'host status', 'root list', 'conflict list'
    $locales = 'en-US', 'zh-CN', 'ar-SA', 'fr-FR', 'ru-RU', 'es-ES'
    foreach ($locale in $locales) {
        $lines = Get-Content -LiteralPath (Join-Path $workspace "docs/help/$locale.md")
        $examples = @($lines -cmatch '^mp ')
        $expected = @($queries | ForEach-Object { "mp --json --no-start $_" })
        if (($examples -join "`n") -cne ($expected -join "`n")) {
            throw "Read-only help examples differ in $locale."
        }
    }
    # Execute only the fixed read-only queries, never commands parsed from Markdown.
    foreach ($edition in $editions) {
        foreach ($query in $queries) {
            $null = Invoke-EditionCli $edition (@('--no-start') + $query.Split(' '))
        }
    }
    $evidence.helpExamples = @{ locales=$locales; queries=$queries; editions=$editions.Count }
    $evidence.phase = 'Edition Shell resources'
    $evidence.icons = @{ standard=(Assert-EditionIcon $standard); custom=(Assert-EditionIcon $custom) }
    if ($evidence.icons.standard -eq $evidence.icons.custom) { throw 'The edition fixture must exercise distinct packaged icons.' }
    $evidence.phase = 'Empty edition disconnect'
    $null = Invoke-EditionCli $standard @('config','--locale','zh-CN','--theme','Light')
    $disconnected = Invoke-EditionCli $standard @('--no-start','config','--unregister-empty-root','--confirm')
    Wait-EditionHostExit $standard
    if ($disconnected.unregisteredHostProcessId -ne $standard.HostId -or
        (Invoke-ShellCheck $standard) -cne 'Absent' -or (Invoke-ShellCheck $custom) -cne 'Present' -or
        (Get-EditionHost $custom) -ne $custom.HostId) { throw 'Disconnect did not isolate the empty edition.' }
    $evidence.phase = 'Activate the disconnected empty edition'
    $coldApp = Start-EditionWindow $standard
    $evidence.winUiColdStart = $true
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    Wait-EditionRegistration $standard $deadline
    $standard.HostId = Wait-EditionReady $standard $deadline
    $evidence.phase = 'Close WinUI while keeping sync'
    Hide-EditionWindow $standard $coldApp
    $evidence.phase = 'Redirect successive activations to the existing window'
    if ((Start-EditionWindow $standard) -ne $coldApp -or (Start-EditionWindow $standard) -ne $coldApp) {
        throw 'Rapid activation did not reuse the same edition window.'
    }
    $standard.WindowId = $coldApp
    if ($DesktopComparison) {
        if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable desktop required.' }
        $env:DESKTOP_READBACK='1'
        $Mode='msix'
        $root=Join-Path $user MirrorPulse
        $install=$standard.Installed.InstallLocation
        function Invoke-Client([string[]]$Arguments) { Invoke-EditionCli $standard $Arguments }
        function Read-Shell([string]$Action) {
            & dotnet $probeAssembly --edition-shell-registration standard $Action
            if($LASTEXITCODE){ throw 'Control registration mismatch' }
        }
        Write-Host "WinUI window verified $coldApp"
        $evidence.phase='Desktop comparison'
        . ./eng/desktop-scenario.ps1
        if(!$navigation){throw 'Explorer navigation missing'}
        $evidence.verified=$true
        return
    }
    $evidence.singleWindowReactivated = $true
    $restored = Invoke-EditionCli $standard @('config')
    if ((Invoke-ShellCheck $standard) -cne 'Present' -or $restored.locale -cne 'zh-CN' -or $restored.theme -cne 'Light') {
        throw 'Reconnection failed to preserve the edition settings.'
    }
    $reset = Invoke-EditionCli $standard @('config','--reset-preferences','--confirm')
    if ($reset.locale -cne 'en-US' -or $reset.theme -cne 'System' -or (Get-EditionHost $custom) -ne $custom.HostId) {
        throw 'Preference reset affected another edition or did not restore defaults.'
    }
    $evidence.emptyRootReconnected = $true
    if (!$RunInstalledSoak) {
        $evidence.phase = 'Edition file activation'
        $sample = Join-Path $scratch 'unsigned test.mpadapter'
        if ($directPackage) {
            Copy-Item -LiteralPath $DirectLocalPackagePath -Destination $sample
            $archive = [IO.Compression.ZipFile]::Open($sample, [IO.Compression.ZipArchiveMode]::Update)
            try {
                $signature = $archive.GetEntry('META-INF/mirrorpulse/signature.json')
                if ($signature) { $signature.Delete() }
            } finally { $archive.Dispose() }
        } else {
            [IO.Compression.ZipFile]::Open($sample, [IO.Compression.ZipArchiveMode]::Create).Dispose()
        }
        foreach ($target in $editions) {
            $before = @( (Invoke-EditionCli $target @('adapter','list')).installations | ForEach-Object installId )
            $fileApp = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'activate-edition-package.ps1') -Family $target.Installed.PackageFamilyName -PackagePath $sample
            if ($LASTEXITCODE -ne 0 -or @($fileApp).Count -ne 1) { throw "Windows failed to activate $($target.Name)." }
            Assert-EditionProcess $target ([int]$fileApp) 'MirrorPulse.App.exe'
            if ($target.WindowId -and $target.WindowId -ne [int]$fileApp) {
                throw "File activation replaced the existing application owner for $($target.Name)."
            }
            $target.WindowId = [int]$fileApp
            $mode = if ($target.Name -ceq $standard.Name) { 'Reject' } else { 'Cancel' }
            & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') -ProcessId $fileApp -PackagePath $sample -InstallMode $mode
            if ($LASTEXITCODE -ne 0) { throw "File activation failed for $($target.Name)." }
            $after = @( (Invoke-EditionCli $target @('adapter','list')).installations | ForEach-Object installId )
            if (($before -join ',') -cne ($after -join ',')) { throw 'File activation changed installed packages.' }
        }
        $evidence.packageActivation = @{ rejectedUnsigned=$true; cancelled=$true; bothEditions=$true }
    }
    if ($directPackage) {
        $evidence.phase = 'Configure the signed direct Local bundle'
        $embedded = Join-Path $custom.Installed.InstallLocation "host/edition-adapters/adapter.$localAdapterId.mpadapter"
        if ((Get-FileHash -LiteralPath $embedded).Hash -ine $DirectLocalPackageSha256) {
            throw 'The installed MSIX does not contain the frozen Local package.'
        }
        $customTopology = Invoke-EditionCli $custom @('--no-start', 'adapter', 'list')
        $installations = @($customTopology.installations)
        if ($installations.Count -ne 1 -or $installations[0].adapterId -cne $localAdapterId -or
            $installations[0].version -cne $directManifest.version -or $installations[0].packageSha256 -ine $DirectLocalPackageSha256 -or
            !$installations[0].isSigned -or !$installations[0].form.presentation -or $installations[0].source -cne 'EditionBundle' -or
            @($customTopology.instances).Count -ne 0) {
            throw 'The custom Host did not import the exact signed Local default for first configuration.'
        }
        $directInstallId = $installations[0].installId
        $source = Join-Path $scratch 'direct-source'
        New-Item -ItemType Directory -Path $source | Out-Null
        $leaf = 'edition-file.txt'
        $content = 'Signed Local edition fixture'
        $sourceFile = Join-Path $source $leaf
        [IO.File]::WriteAllText($sourceFile, $content)
        . (Join-Path $PSScriptRoot 'installed-media.ps1')
        if (!$RunInstalledSoak) {
            Initialize-InstalledMediaReader
            $mediaNames = @(New-InstalledMedia $source)
            $mediaHashes = @{}
            foreach ($name in $mediaNames) { $mediaHashes[$name] = (Get-FileHash -LiteralPath (Join-Path $source $name)).Hash }
        }
        Show-EditionWindow $custom
        $directName = 'Direct Local'
        $directLabel = 'Direct Local folder'
        $uiProbe = Join-Path $PSScriptRoot 'verify-direct-edition-ui.ps1'
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File $uiProbe -ProcessId $custom.WindowId `
            -SourcePath $source -RootKey ($directManifest.rootDefinitions[0].key) -RootLabel $directLabel -InstanceName $directName
        if ($LASTEXITCODE -ne 0) { throw 'The installed WinUI direct setup did not complete.' }
        $customTopology = Invoke-EditionCli $custom @('--no-start', 'adapter', 'list')
        $standardTopology = Invoke-EditionCli $standard @('--no-start', 'adapter', 'list')
        $directInstanceId = @($customTopology.instances)[0].instanceId
        if (!$directInstanceId -or @($customTopology.instances).Count -ne 1 -or @($customTopology.roots).Count -ne 1 -or
            $customTopology.instances[0].displayName -cne $directName -or $customTopology.instances[0].installId -cne $directInstallId -or
            $customTopology.roots[0].instanceId -cne $directInstanceId -or
            $customTopology.roots[0].uniquenessKey -cne $directManifest.rootDefinitions[0].key -or
            $customTopology.roots[0].label -cne $directLabel -or
            $standardTopology.installations.installId -contains $directInstallId -or
            $standardTopology.instances.instanceId -contains $directInstanceId) {
            throw 'The signed single-root deployment was not saved independently in the custom edition.'
        }
        $directRootId = $customTopology.roots[0].rootId
        $duplicate = & $custom.AliasPath --json --no-start instance create --first-deployment-only --install-id $directInstallId `
            --name 'Repeated quick start request' --root "$($directManifest.rootDefinitions[0].key)=Repeated" `
            --config "sourceDirectory=$source" 2>&1
        if ($LASTEXITCODE -eq 0) { throw 'A repeated first deployment request was accepted.' }
        $rejected = ($duplicate | Out-String).Trim() | ConvertFrom-Json
        if ($rejected.code -cne 'mp.control.firstDeploymentAlreadyExists') { throw 'First deployment was rejected at the wrong boundary.' }
        Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        $evidence.firstDeploymentReplay = @{ duplicateRejected=$true; sameInstance=$true; sameRoot=$true }
        $null = & $custom.AliasPath --json --no-start config --unregister-empty-root --confirm 2>&1
        if ($LASTEXITCODE -eq 0 -or (Get-EditionHost $custom) -ne $custom.HostId -or
            (Invoke-ShellCheck $custom) -cne 'Present') {
            throw 'A connected deployment must prevent unregistering this edition.'
        }
    }
    $evidence.phase = 'Independent configuration'
    $standardBefore = (Invoke-EditionCli $standard @('config')).locale
    $customBefore = (Invoke-EditionCli $custom @('config')).locale
    $updated = if ($customBefore -ceq 'zh-CN') { 'en-US' } else { 'zh-CN' }
    $null = Invoke-EditionCli $custom @('config', '--locale', $updated, '--theme', 'Dark')
    if ((Invoke-EditionCli $custom @('config')).locale -cne $updated -or
        (Invoke-EditionCli $custom @('config')).theme -cne 'Dark' -or
        (Invoke-EditionCli $standard @('config')).theme -cne 'System' -or
        (Invoke-EditionCli $standard @('config')).locale -cne $standardBefore) {
        throw 'A configuration write did not stay within the selected edition.'
    }
    $evidence.configurationIsolated = $true
    $evidence.phase = 'Independent Windows startup tasks'
    if ((Invoke-EditionCli $standard @('startup')).startupState -cne 'Disabled' -or
        (Invoke-EditionCli $custom @('startup')).startupState -cne 'Disabled') {
        throw 'Both clean installations must start with an opt-in Windows task.'
    }
    try {
        $enabled = Invoke-EditionCli $custom @('startup','--start-with-windows','true')
        if (-not $enabled.startWithWindows -or $enabled.startupState -cne 'Enabled' -or
            (Invoke-EditionCli $standard @('startup')).startupState -cne 'Disabled') {
            throw 'The custom sign-in task did not enable independently.'
        }
    } finally {
        $disabled = Invoke-EditionCli $custom @('startup','--start-with-windows','false')
        if ($disabled.startWithWindows -or $disabled.startupState -cne 'Disabled') {
            throw 'Windows did not confirm the sign-in task was disabled.'
        }
    }
    $evidence.startupIsolated = $true
    $firstCustomHost = $custom.HostId
    $evidence.phase = 'Custom restart'
    $workerStart = [DateTimeOffset]::UtcNow
    $restarted = Invoke-EditionCli $custom @('host', 'restart')
    if ($restarted.processId -le 0 -or $restarted.processId -eq $firstCustomHost -or
        $restarted.state -cnotin @('Running','Degraded') -or (Get-Process -Id $firstCustomHost -ErrorAction SilentlyContinue)) {
        throw 'The restart did not drain the original custom Host and return a ready replacement.'
    }
    Assert-EditionProcess $custom $restarted.processId 'host\MirrorPulse.Host.exe'
    $custom.HostId = $restarted.processId
    if ($directPackage) {
        Wait-DirectHostAdmission 'restartObservation'
    }
    $custom.HostId = Get-EditionHost $custom
    if ($custom.HostId -ne $restarted.processId -or (Get-EditionHost $standard) -ne $standard.HostId -or
        (Invoke-EditionCli $custom @('config')).locale -cne $updated -or (Invoke-EditionCli $custom @('config')).theme -cne 'Dark' -or (Invoke-ShellCheck $custom) -cne 'Present') {
        throw 'Restart did not preserve the custom configuration independently of the standard Host.'
    }
    $evidence.customRestartIsolated = $true
    if ($directPackage) {
        Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        $evidence.directLocal = @{ version=$directManifest.version; packageSha256=$DirectLocalPackageSha256.ToLowerInvariant(); winUiConfigured=$true; persisted=$true; directNavigation=$true }
        $evidence.phase = 'Verify the registered Local root'
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        do {
            $rootView = @(Invoke-EditionCli $custom @('--no-start', 'root', 'list') |
                Where-Object { $_.root.rootId -ceq $directRootId })
            $deployment = @((Invoke-EditionCli $custom @('--no-start', 'status')).instances |
                Where-Object instanceId -CEQ $directInstanceId)
            $evidence.directLocal.readiness = @{
                rootState=$rootView.root.state; namespaceReady=$rootView.namespaceReady
                namespaceRecoveryCode=$rootView.namespaceRecoveryCode; enabled=$deployment.enabled
                workerConnected=$deployment.workerConnected; workerPhase=$deployment.phase; workerErrorCode=$deployment.lastErrorCode
            }
            if ($rootView.Count -eq 1 -and $rootView[0].namespaceReady -eq $true) { break }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'The signed Local root did not become ready with its Worker.' }
            Start-Sleep -Milliseconds 250
        } while ($true)
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File $uiProbe -ProcessId $custom.WindowId -VerifyRegisteredRoot `
            -SourcePath $source -RootKey ($directManifest.rootDefinitions[0].key) -RootLabel $directLabel -InstanceName $directName
        if ($LASTEXITCODE -ne 0) { throw 'The installed WinUI form did not protect the registered root.' }
        Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        $evidence.directLocal.registeredRootProtected = $true

        $evidence.phase = 'Verify optional update discovery for official Local'
        $deadline = [DateTime]::UtcNow.AddSeconds(40)
        do {
            $deployment = @((Invoke-EditionCli $custom @('--no-start', 'status')).instances |
                Where-Object instanceId -CEQ $directInstanceId)
            if ($deployment.Count -eq 1 -and $deployment[0].workerConnected -eq $true) { break }
            if ([DateTime]::UtcNow -ge $deadline) {
                $evidence.directLocal.updateReadiness = @{ workerPhase=$deployment.phase; workerErrorCode=$deployment.lastErrorCode }
                $evidence.directLocal.workerFailure = Get-EditionWorkerFailure $custom $directInstanceId $workerStart
                throw 'The signed Local Worker did not connect for update discovery.'
            }
            Start-Sleep -Milliseconds 250
        } while ($true)
        $observedRuntime = $deployment[0].deployment
        $standardDeployments = (Invoke-EditionCli $standard @('--no-start', 'status')).instances
        if ($observedRuntime.desiredState -cne 'Enabled' -or $observedRuntime.effectiveState -cne 'Connected' -or
            $observedRuntime.desiredInstallId -cne $directInstallId -or $observedRuntime.effectiveInstallId -cne $directInstallId -or
            $observedRuntime.desiredVersion -cne $directManifest.version -or $observedRuntime.effectiveVersion -cne $directManifest.version -or
            -not $observedRuntime.workerSessionId -or @($standardDeployments | Where-Object instanceId -CEQ $directInstanceId).Count) {
            throw 'The installed editions did not report isolated deployment runtime and the actual signed Worker version.'
        }
        $evidence.directLocal.deploymentRuntime = $observedRuntime
        $update = Invoke-EditionCli $custom @('--no-start', 'instance', 'check-update', '--instance-id', $directInstanceId)
        # The CLI JSON contract serializes AdapterUpdateAvailability as an integer.
        $availability = switch ($update.availability) { 0 { 'Unsupported' } 2 { 'Current' } }
        $evidence.directLocal.optionalUpdate = @{
            availability=$availability; cliAvailability=$update.availability; currentVersion=$update.currentVersion
        }
        if ($null -eq $availability -or $update.currentVersion -cne $directManifest.version -or
            $null -ne $update.offerId -or $null -ne $update.availableVersion) {
            throw 'The optional update check did not return an accurate no-offer result for the official Local Worker.'
        }
        Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        $evidence.phase = 'Verify the direct root across disable and reenable'
        $originalBinding = (Invoke-EditionCli $custom @('--no-start', 'adapter', 'list')).roots[0]
        $relative = "$directLabel/$leaf"
        $rootPath = Join-Path $user $custom.Prefix
        $managed = Join-Path $rootPath $relative
        $evidence.phase = 'Verify the signed file under the deployment label'
        $null = Invoke-EditionCli $custom @('--no-start','sync','refresh','--force','--wait')
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        while (!(Test-Path -LiteralPath $managed -PathType Leaf)) {
            if ([DateTime]::UtcNow -gt $deadline) { throw 'Missing file under the deployment label.' }
            Start-Sleep -Milliseconds 500
        }
        if ($originalBinding.directoryName -cne $directLabel -or (Test-Path -LiteralPath (Join-Path $rootPath $leaf)) -or
            (Test-Path -LiteralPath (Join-Path (Join-Path $user $standard.Prefix) $relative)) -or
            [IO.File]::ReadAllText($managed) -cne $content) { throw 'The file did not resolve exclusively under its label.' }
        $inspect = @('--no-start','namespace','member','inspect',$relative)
        $resident = Invoke-EditionCli $custom $inspect
        if (!$resident.memberId -or !$resident.nativeItemId) { throw 'Missing file identity.' }
        $evidence.directLocal.availability = @{}
        foreach ($action in 'free-space','pin') {
            $operationId = [guid]::NewGuid().ToString('D')
            $evidence.phase = "Verify the signed file under the deployment label ($action)"
            $evidence.directLocal.availability[$action] = @{ operationId=$operationId; state='requested' }
            try {
                $change = Invoke-EditionCli $custom @('--no-start','sync',$action,'--path',$relative,'--wait','--operation-id',$operationId)
            } catch {
                $failure = $_
                foreach ($dataRoot in Get-EditionDataRoots $custom) {
                    $log = [IO.FileInfo]::new((Join-Path $dataRoot 'logs/availability/mirrorpulse.log'))
                    if (!$log.Exists -or $log.Length -gt 4MB -or $log.LinkTarget -or $log.Directory.LinkTarget) { continue }
                    foreach ($line in Get-Content -LiteralPath $log.FullName -Tail 8 -ErrorAction SilentlyContinue) {
                        try { $entry = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
                        if ($entry.Code -ceq 'AvailabilityFailed' -and $entry.Fields.operationId -ceq $operationId -and
                            $entry.Fields.availabilityStage -cin 'Admission','Membership','Binding','Identity','Recovery','Synchronization',
                                'ModifiedBytes','Mutation','CatalogConflict','OfficialItem','OfficialBinding','OfficialPath','OfficialRevision',
                                'Journal','OfficialConflict','Revalidation','NativeChange','Confirmation' -and
                            $entry.Fields.hresult -cmatch '^[0-9A-F]{8}$') {
                            $evidence.directLocal.availability[$action] = @{ operationId=$operationId; state='failed'
                                stage=$entry.Fields.availabilityStage; hresult=$entry.Fields.hresult }
                        }
                    }
                }
                throw $failure
            }
            $actual = Invoke-EditionCli $custom $inspect
            $availability = if ($action -eq 'pin') { 'FullyAvailable' } else { 'OnlineOnly' }
            $pin = if ($action -eq 'pin') { 'Pinned' } else { 'Unpinned' }
            if ($change.state -cne 'completed' -or $change.operationId -cne $operationId -or
                $actual.memberId -cne $resident.memberId -or $actual.nativeItemId -cne $resident.nativeItemId -or
                $actual.contentAvailability -cne $availability -or $actual.pinState -cne $pin) {
                throw "Unexpected native file state after $action."
            }
            $evidence.directLocal.availability[$action] = @{ content=$availability; pin=$pin }
        }
        $mediaRoot = Join-Path $rootPath $directLabel
        if ($RunInstalledSoak) {
            # The dedicated durability workload keeps the pinned sentinel and every queued edit.
            $records = @([pscustomobject]@{ Name=$leaf; Sha256=(Get-FileHash -LiteralPath $sourceFile).Hash })
        } else {
            $evidence.phase = 'Concurrent installed range reads'
            try {
                $records = [MirrorPulse.Acceptance.InstalledMediaReads]::Check($source, $mediaRoot, $mediaNames)
                foreach ($record in $records) {
                    if ($record.Sha256 -cne $mediaHashes[$record.Name]) { throw 'Media source changed during hydration.' }
                }
                $bulk = $records[0]
                $previews = @($records | Where-Object Thumbnail)
                if ($previews.Count -ne 2 -or @($previews | Where-Object { $_.StartMs -gt $bulk.FinishMs }).Count) {
                    throw 'Thumbnail reads did not overlap the bulk workload.'
                }
                $evidence.directLocal.media = $records
                Assert-ResidentMedia $records $source $mediaRoot
                $evidence.directLocal.secondReadWithoutSource = $true
            } catch {
                $evidence.directLocal.mediaFailure = @{
                    hresult=$_.Exception.GetBaseException().HResult
                    worker=Get-EditionWorkerFailure $custom $directInstanceId $workerStart
                }
                throw
            }
        }
        $evidence.phase = 'Verify pinned bytes across disable and reenable'
        foreach ($enabled in @($false, $true)) {
            $action = if ($enabled) { 'enable' } else { 'disable' }
            $expectedRootState = if ($enabled) { 'Active' } else { 'Disabled' }
            $null = Invoke-EditionCli $custom @('--no-start', 'instance', $action, '--instance-id', $directInstanceId)
            $custom.HostId = (Invoke-EditionCli $custom @('host', 'restart')).processId
            Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
            $binding = (Invoke-EditionCli $custom @('--no-start', 'adapter', 'list')).roots[0]
            if ($binding.state -cne $expectedRootState -or $binding.directoryName -cne $originalBinding.directoryName -or
                $binding.uniquenessKey -cne $originalBinding.uniquenessKey -or (Get-EditionHost $standard) -ne $standard.HostId) {
                throw 'Changing the direct deployment state changed its stable route or the standard edition.'
            }
            if ([IO.File]::ReadAllText($managed) -cne $content) { throw "Pinned bytes changed after $action." }
            Assert-ResidentMedia $records $source $mediaRoot
            $evidence.directLocal[$action + 'Binding'] = @{
                residentMediaCount=$records.Count
                pinnedBytesVerified=$true
                rootId=$binding.rootId;directoryName=$binding.directoryName;state=$binding.state;hostProcessId=$custom.HostId
            }
        }
    }

    if ($RunInstalledSoak) {
        $evidence.phase = 'Two-hour signed Local recovery soak'
        . (Join-Path $PSScriptRoot 'installed-soak.ps1')
        $report = Join-Path (Split-Path -Parent $EvidencePath) 'installed-soak.json'
        $evidence.soak = Invoke-InstalledSoak $custom $standard $directInstanceId $mediaRoot $source $records $report
    }

    if (!$directPackage -and !$VerifyInstalledAuthorization) {
        $evidence.phase = 'Activate edition-specific conflict links'
        $evidence.conflictLinks = @()
        foreach ($target in $editions) {
            $name = if ($target.Fixture -ceq 'standard') { 'standard' } else { 'sample-drive' }
            $conflict = [guid]::NewGuid().ToString('D')
            $result = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-conflict-link.ps1') `
                -Family $target.Installed.PackageFamilyName -Edition $name -ConflictId $conflict
            if ($LASTEXITCODE -ne 0 -or @($result).Count -ne 1) { throw "Conflict navigation failed for $name." }
            if ($target.WindowId -and $target.WindowId -ne [int]$result) { throw 'Conflict activation replaced the application owner.' }
            $target.WindowId = [int]$result
            Assert-EditionProcess $target $target.WindowId 'MirrorPulse.App.exe'
            $evidence.conflictLinks += @{ edition=$name; conflictId=$conflict; exactDetail=$true; processId=$target.WindowId }
        }
    }

    $evidence.phase = 'Concurrent application activation'
    Show-EditionWindow $standard
    Show-EditionWindow $custom
    Assert-EditionProcess $custom $custom.WindowId 'MirrorPulse.App.exe'
    Assert-EditionProcess $standard $standard.WindowId 'MirrorPulse.App.exe'
    if ($standard.WindowId -eq $custom.WindowId) { throw 'Both application activations returned the same process.' }
    $evidence.concurrentApps = $true
    if (!$directPackage -and !$VerifyInstalledAuthorization) {
        $evidence.phase = 'Observe an installed WinUI operation from the CLI'
        $homeStatus = Invoke-EditionCli $standard @('--no-start','status')
        $expectedCounts = @($homeStatus.pendingUploads,$homeStatus.pendingRemoteConflicts,$homeStatus.pendingUploadConflicts)
        $report = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') `
            -ProcessId $standard.WindowId -ExpectedHomeCounts ($expectedCounts -join ',')
        if ($LASTEXITCODE -ne 0 -or @($report).Count -ne 1) { throw 'Installed navigation verification failed.' }
        $navigation = $report | ConvertFrom-Json
        if ($navigation.storeState -cnotin @('NotListed','StoreUnavailable') -or
            ($navigation.homeCounts -join ',') -cne ($expectedCounts -join ',') -or
            $navigation.dpi -le 0 -or $navigation.narrowWidthDip -le 0 -or $navigation.narrowWidthDip -gt 640) {
            throw 'Installed navigation did not report the CLI counters and the observed Store state.'
        }
        $exportId = [guid]::ParseExact($navigation.operationId, 'D').ToString('D')
        $receipt = Invoke-EditionCli $standard @('--no-start', 'operation', 'get', '--operation-id', $exportId)
        $expectedName = 'mirrorpulse-' + ([guid]$exportId).ToString('N') + '.zip'
        $exports = @(foreach ($dataRoot in Get-EditionDataRoots $standard) {
            $candidate = Join-Path $dataRoot "diagnostics/$expectedName"
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $candidate }
        })
        if ($receipt.operationId -cne $exportId -or $receipt.action -cne 'diagnostics.collect' -or
            $receipt.state -cne 'completed' -or $exports.Count -ne 1 -or [IO.Path]::GetFileName($receipt.resultReference) -cne $expectedName) {
            throw 'The CLI could not confirm the exact WinUI export.'
        }
        $evidence.navigation = @{ processId=$standard.WindowId; operationId=$exportId; state=$receipt.state
            dpi=$navigation.dpi; narrowWidthDip=$navigation.narrowWidthDip
            emptyStatus=$true; missingFileFeedback=$true; loadingCompleted=$true; homeCounts=$expectedCounts; storeState=$navigation.storeState }
    }

    if ($StandardAdapterBundleDirectory) {
        $setupLanguage = 'en-US'
        $setupOptions = @()
        if ($FirstUseLocale) {
            $setupLanguage = $FirstUseLocale
            $evidence.phase = "Reinstall the empty standard edition for $setupLanguage"
            $empty = Invoke-EditionCli $standard @('--no-start','adapter','list')
            if (@($empty.instances).Count -or @($empty.roots).Count -or (Get-FileHash $firstUseMsix).Hash -cne $standard.Sha256) {
                throw 'Reinstall requires the original package and an empty first-use catalog.'
            }
            Stop-EditionFromWindow $standard
            if ((Invoke-ShellCheck $standard -Unregister) -cne 'Absent') { throw 'The empty test registration remained.' }
            Remove-AppxPackage -Package $standard.Installed.PackageFullName
            if ((Get-AppxPackage -Name $standard.PackageName) -or (Test-Path -LiteralPath $standard.AliasPath)) {
                throw 'The empty edition retained its package or alias.'
            }
            Add-AppxPackage -Path $firstUseMsix -ErrorAction Stop
            $standard.Installed = Get-AppxPackage -Name $standard.PackageName
            $null = Invoke-EditionCli $standard @('--timeout','120','config','--locale',$setupLanguage)
            Wait-EditionRegistration $standard ([DateTime]::UtcNow.AddSeconds(90))
            $standard.HostId = Get-EditionHost $standard
            $standard.WindowId = Start-EditionWindow $standard
            $navigationScript = Join-Path $PSScriptRoot 'verify-installed-navigation.ps1'
            & powershell.exe -NoLogo -NoProfile -NonInteractive -File $navigationScript -ProcessId $standard.WindowId -SetDisplayLanguage $setupLanguage
            if ($LASTEXITCODE) { throw 'Could not select the setup language after reinstall.' }
            Stop-EditionFromWindow $standard
            $standard.WindowId = Start-EditionWindow $standard
            $null = Invoke-EditionCli $standard @('--timeout','120','status')
            $standard.HostId = Get-EditionHost $standard
            $evidence.localizedSetup = @{ locale=$setupLanguage; reinstalled=$true; packages=@() }
        }
        $evidence.phase = 'Standard edition first deployed Local folder'
        $initial = Invoke-EditionCli $standard @('--no-start','adapter','list')
        $expected = Get-Content -LiteralPath (Join-Path $StandardAdapterBundleDirectory 'official-adapters.manifest.json') -Raw | ConvertFrom-Json
        if (@($initial.installations).Count -ne 3 -or @($initial.instances).Count -ne 0) {
            throw 'The standard edition should begin with three registered bundles and no deployment.'
        }
        foreach ($entry in $expected) {
            $installedAdapter = @($initial.installations | Where-Object adapterId -CEQ $entry.adapterId)
            $payload = Join-Path $standard.Installed.InstallLocation "host/edition-adapters/adapter.$($entry.adapterId).mpadapter"
            if ($installedAdapter.Count -ne 1 -or $installedAdapter[0].source -cne 'EditionBundle' -or
                !$installedAdapter[0].isSigned -or $installedAdapter[0].packageSha256 -ine $entry.packageSha256 -or
                (Get-FileHash -LiteralPath $payload).Hash -ine $entry.packageSha256) {
                throw "The installed bundle does not match the frozen release for $($entry.adapterId)."
            }
            if ($FirstUseLocale) {
                $archive = [IO.Compression.ZipFile]::OpenRead($payload)
                try {
                    $resource = $archive.GetEntry("locales/$setupLanguage.json")
                    if (!$resource -or $resource.Length -gt 1MB) { throw "Missing signed $setupLanguage resources for $($entry.adapterId)." }
                    $reader = [IO.StreamReader]::new($resource.Open())
                    try { $labels = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                    $prefix = if ($entry.adapterId -ceq $localAdapterId) { 'local' } else { 'adapter' }
                    $presentation = $installedAdapter[0].form.presentation
                    if (!$presentation.title -or !$presentation.description -or $presentation.title -cne $labels."$prefix.title" -or
                        $presentation.description -cne $labels."$prefix.description") {
                        throw 'The installed Host did not resolve the signed localized presentation.'
                    }
                    if ($prefix -ceq 'local') { $setupOptions = @('-LocalizedTitle',$presentation.title,'-SetupLanguage',$setupLanguage) }
                    $resourceStream = $resource.Open()
                    try { $resourceHash = (Get-FileHash -InputStream $resourceStream).Hash } finally { $resourceStream.Dispose() }
                    $count = Assert-SignedFormLanguage $archive $labels $presentation
                    $evidence.localizedSetup.packages += @{ id=$entry.adapterId; sha256=$entry.packageSha256; localeSha256=$resourceHash; controls=$count }
                } finally { $archive.Dispose() }
            }
        }
        $localEntry = $initial.installations | Where-Object adapterId -CEQ $localAdapterId
        if ($FirstUseLocale -and ($setupOptions.Count -ne 4 -or $evidence.localizedSetup.packages.Count -ne 3)) {
            throw 'Localized first use requires three signed bundles including Local.'
        }
        $origin = (New-Item -ItemType Directory -Path (Join-Path $scratch 'standard-local-source')).FullName
        $originalFile = Join-Path $origin 'first-file.txt'
        [IO.File]::WriteAllText($originalFile, 'Original Local source')
        $label = 'First Local folder'
        $configured = Invoke-EditionCli $standard @('--no-start','config')
        if ($configured.startWithWindows) { throw 'First use must leave sign-in startup disabled.' }
        $firstPath = Join-Path $configured.syncRootPath $label
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-direct-edition-ui.ps1') `
            -ProcessId $standard.WindowId -SourcePath $origin -RootKey $localEntry.form.rootDefinitions[0].key `
            -RootLabel $label -InstanceName 'First Local' -StandardSyncPath $firstPath @setupOptions
        if ($LASTEXITCODE -ne 0) { throw 'Standard first-use UI did not complete.' }
        $evidence.standardFirstUse = @{ signedBundles=3; emptyBeforeSetup=$true; pathPreviewed=$true; explorerOpened=$true
            skipAndReopen=$true; requiredSourceFocused=$true; requirementCanBeRetried=$true; configuredQuickStartCanReopen=$true
            setupCreatedOneDeployment=$false; originalBytesRead=$false; editedBytesReachedLocalSource=$false
            signInStartupOptIn=$true; customStillRunning=$false }
        $final = Invoke-EditionCli $standard @('--no-start','adapter','list')
        if (@($final.instances).Count -ne 1 -or @($final.roots).Count -ne 1 -or
            $final.instances[0].installId -cne $localEntry.installId -or $final.roots[0].label -cne $label) {
            throw 'The first-use flow did not create a single deployment under the expected root.'
        }
        $evidence.standardFirstUse.setupCreatedOneDeployment = $true
        $firstFile = Join-Path $firstPath 'first-file.txt'
        if ([IO.File]::ReadAllText($firstFile) -cne 'Original Local source') { throw 'The first hydration returned unexpected bytes.' }
        $evidence.standardFirstUse.originalBytesRead = $true
        $memberPath = "$label/first-file.txt"
        $before = Invoke-EditionCli $standard @('--no-start','namespace','member','inspect',$memberPath)
        if ($before.rootId -cne $final.roots[0].rootId -or $before.contentAvailability -cne 'FullyAvailable' -or
            $before.memberId -cnotmatch '^[a-fA-F0-9-]{36}$' -or !$before.nativeItemId) {
            throw 'The freshly hydrated file did not have registered, fully resident namespace membership.'
        }
        $evidence.standardFirstUse.memberBeforeWrite = @{ memberId=$before.memberId; rootId=$before.rootId
            nativeItemId=$before.nativeItemId; contentAvailability=$before.contentAvailability }
        $evidence.phase = 'Standard edition first direct file edit'
        [IO.File]::WriteAllText($firstFile, 'Edited from the standard sync folder')
        $until = [DateTime]::UtcNow.AddSeconds(90)
        # Local stages the previous file for recovery before renaming the candidate.
        # Allow both renames while sampling and still require exact bytes by the deadline.
        while ($true) {
            try {
                $stream = [IO.File]::Open($originalFile, 'Open', 'Read', [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
                try {
                    $reader = [IO.StreamReader]::new($stream)
                    try { $observedBytes = $reader.ReadToEnd() } finally { $reader.Dispose() }
                } finally { $stream.Dispose() }
                if ($observedBytes -ceq 'Edited from the standard sync folder') { break }
            } catch [IO.IOException] {
                if (($_.Exception.HResult -band 0xffff) -notin @(2,32,33)) { throw }
            }
            if ([DateTime]::UtcNow -ge $until) {
                . (Join-Path $PSScriptRoot 'cli-transfer-failure-observations.ps1')
                $observation = @{ CliPath=$standard.AliasPath; SourceSha=$sourceSha; RunId=$env:GITHUB_RUN_ID
                    Phase='Standard edition first direct file edit'; RootIds=@($final.roots[0].rootId) }
                $evidence.standardFirstUse.editObservation = Get-CliTransferFailureObservations @observation -Installed
                try {
                    $after = Invoke-EditionCli $standard @('--no-start','namespace','member','inspect',$memberPath)
                    $evidence.standardFirstUse.memberAfterWrite = @{ memberId=$after.memberId; rootId=$after.rootId
                        nativeItemId=$after.nativeItemId; contentAvailability=$after.contentAvailability }
                } catch {
                    $evidence.standardFirstUse.memberAfterWrite = @{ observationUnavailable=$true }
                }
                $evidence.standardFirstUse.identityReview = @(
                    foreach ($dataRoot in Get-EditionDataRoots $standard) {
                        $log = [IO.FileInfo]::new((Join-Path $dataRoot 'logs/mirrorpulse.log'))
                        if (!$log.Exists -or $log.Length -gt 4MB -or $log.LinkTarget -or $log.Directory.LinkTarget) { continue }
                        foreach ($line in Get-Content -LiteralPath $log.FullName -Tail 300) {
                            try { $entry = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
                            if ($entry.Code -cne 'JournalDispatchBoundary' -or $entry.Category -cne 'CloudFiles.Upload' -or
                                $entry.Fields.operationId -cnotmatch '^[a-f0-9-]{36}$' -or
                                $entry.Fields.dispatchPhase -cnotmatch '^[A-Za-z][A-Za-z0-9]{0,63}$' -or
                                $entry.Fields.kind -cnotin @('Create','ContentUpdate','MetadataUpdate','Move','Delete') -or
                                $entry.Fields.hasItemReference -cnotin @('True','False')) { continue }
                            @{ operationId=$entry.Fields.operationId; phase=$entry.Fields.dispatchPhase
                                kind=$entry.Fields.kind; hasItemReference=$entry.Fields.hasItemReference }
                        }
                    }
                ) | Group-Object operationId,phase,kind,hasItemReference | Select-Object -Last 20 | ForEach-Object { $_.Group[0] }
                throw 'The first local edit did not reach the Local source.'
            }
            Start-Sleep -Milliseconds 300
        }
        $evidence.standardFirstUse.editedBytesReachedLocalSource = $true
        $evidence.phase = 'Verify the first edit retained the original file and deployment'
        $until = [DateTime]::UtcNow.AddSeconds(45)
        do {
            $after = Invoke-EditionCli $standard @('--no-start','namespace','member','inspect',$memberPath)
            $evidence.standardFirstUse.memberAfterWrite = @{ memberId=$after.memberId; rootId=$after.rootId
                nativeItemId=$after.nativeItemId; contentAvailability=$after.contentAvailability }
            if ($after.memberId -cne $before.memberId -or $after.rootId -cne $before.rootId -or
                ($after.nativeItemId -and $after.nativeItemId -cne $before.nativeItemId)) {
                throw 'The first edit changed the registered file identity.'
            }
            if ($after.nativeItemId -and $after.contentAvailability -ceq 'FullyAvailable') { break }
            if ([DateTime]::UtcNow -ge $until) { throw 'The edited file did not regain its resident placeholder identity.' }
            Start-Sleep -Milliseconds 500
        } while ($true)
        $rechecked = Invoke-EditionCli $standard @('--no-start','adapter','list')
        if (@($rechecked.instances).Count -ne 1 -or @($rechecked.roots).Count -ne 1 -or
            $rechecked.instances[0].installId -cne $localEntry.installId -or $rechecked.roots[0].rootId -cne $before.rootId -or
            [IO.File]::ReadAllText($firstFile) -cne 'Edited from the standard sync folder') {
            throw 'The edited bytes or the original deployment did not survive confirmation.'
        }
        $evidence.standardFirstUse.confirmedEditReadBack = $true
        $evidence.phase = 'Recover a locked settings file without recreating the deployment'
        Stop-EditionFromWindow $standard -CurrentLanguage $setupLanguage
        $settingsFiles = @(foreach ($dataRoot in Get-EditionDataRoots $standard) {
            $path = Join-Path $dataRoot 'config.json'
            if (Test-Path -LiteralPath $path -PathType Leaf) { $path }
        })
        if ($settingsFiles.Count -ne 1) { throw 'Expected one standard settings file.' }
        $settingsHash = (Get-FileHash -LiteralPath $settingsFiles[0]).Hash
        $checkUi = Join-Path $PSScriptRoot 'verify-installed-navigation.ps1'
        $lease = [IO.File]::Open($settingsFiles[0], 'Open', 'Read', 'None')
        try {
            $rejection = & $standard.AliasPath --json status 2>&1
            if ($LASTEXITCODE -ne 9 -or ($rejection | Out-String | ConvertFrom-Json).code -cne 'mp.configuration.readFailed') {
                throw 'A locked configuration did not produce the expected storage error.'
            }
            $standard.WindowId = Start-EditionWindow $standard
            & powershell.exe -NoLogo -NoProfile -NonInteractive -File $checkUi -ProcessId $standard.WindowId -SettingsRecovery Observe -CurrentLanguage $setupLanguage
            if ($LASTEXITCODE) { throw 'Could not observe settings recovery in WinUI.' }
        } finally { $lease.Dispose() }
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File $checkUi -ProcessId $standard.WindowId -SettingsRecovery Retry -CurrentLanguage $setupLanguage
        if ($LASTEXITCODE) { throw 'WinUI could not resume startup after the settings lock was released.' }
        # WinUI can navigate as soon as the control pipe is live. The signed
        # Worker and Cloud Files registration still have to finish admission.
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        $recoveryHost = Invoke-EditionCli $standard @('--no-start','host','status')
        Assert-EditionHostIdentity $standard $recoveryHost
        $standard.HostId = $recoveryHost.processId
        while ($recoveryHost.state -cne 'Running') {
            $evidence.standardFirstUse.recoveryHostState = $recoveryHost.state
            if ([DateTime]::UtcNow -ge $deadline) { throw 'The settings recovery Host did not reach Running.' }
            Start-Sleep -Milliseconds 500
            $recoveryHost = Invoke-EditionCli $standard @('--no-start','host','status')
            if ($recoveryHost.processId -ne $standard.HostId) { throw 'The settings recovery Host changed identity.' }
        }
        $standard.HostId = Confirm-EditionHost $standard $recoveryHost
        $restored = Invoke-EditionCli $standard @('--no-start','adapter','list')
        $member = Invoke-EditionCli $standard @('--no-start','namespace','member','inspect',$memberPath)
        if ((Get-FileHash -LiteralPath $settingsFiles[0]).Hash -cne $settingsHash -or
            @($restored.installations).Count -ne 3 -or @($restored.instances).Count -ne 1 -or @($restored.roots).Count -ne 1 -or
            !$restored.instances[0].instanceId -or $restored.instances[0].instanceId -cne $final.instances[0].instanceId -or
            $member.rootId -cne $before.rootId -or $member.memberId -cne $before.memberId -or
            $member.nativeItemId -cne $before.nativeItemId -or [IO.File]::ReadAllText($firstFile) -cne 'Edited from the standard sync folder') {
            throw 'Configuration recovery changed settings, deployment identity or file content.'
        }
        $evidence.standardFirstUse.settingsRecovery = @{ cliRejected=$true; windowRetried=$true; preserved=$true }
        if ($FirstUseLocale) {
            & powershell.exe -NoLogo -NoProfile -NonInteractive -File $checkUi -ProcessId $standard.WindowId -VerifyDisplayLanguage -CurrentLanguage $setupLanguage
            if ($LASTEXITCODE) { throw 'The reinstalled edition lost its localized navigation or offline help.' }
            $evidence.localizedSetup.helpVerified = $true
        }
        if ((Get-EditionHost $custom) -ne $custom.HostId) { throw 'The standard setup disturbed the custom edition.' }
        $evidence.standardFirstUse.customStillRunning = $true
    }

    if ($directPackage) {
        $evidence.phase = 'Upgrade the running custom edition'
        $previousPackage = $custom.Installed
        $previousVersion = [version]$previousPackage.Version
        $nextVersion = [version]::new($previousVersion.Major, $previousVersion.Minor, ($previousVersion.Build + 1), 0)
        $upgrade = Build-EditionPackage (Join-Path $scratch 'upgrade') ($customBuild + "-p:MirrorPulseEditionPackageVersion=$nextVersion")
        $upgradeHash = (Get-FileHash -LiteralPath $upgrade.FullName).Hash
        Stop-EditionFromWindow $custom
        if ((Get-EditionHost $standard) -ne $standard.HostId) { throw 'Quitting the custom edition disturbed standard.' }
        $evidence.quit = @{ customHostStopped=$true; standardStillRunning=$true; noAutomaticRestart=$true }

        Add-AppxPackage -Path $upgrade.FullName
        $custom.Installed = Get-AppxPackage -Name $custom.PackageName
        if (!$custom.Installed -or [version]$custom.Installed.Version -ne $nextVersion -or
            $custom.Installed.PackageFamilyName -cne $previousPackage.PackageFamilyName -or
            $custom.Installed.Architecture.ToString() -ine $architecture) { throw 'The same custom family did not upgrade to the new version.' }
        # The upgraded Host reopens the complete retained history, including all soak cycles.
        # Bound cold startup like a recovery restart, then verify the live owner independently.
        $upgradeStartup = [Diagnostics.Stopwatch]::StartNew()
        $upgradeDeadline = [DateTime]::UtcNow.AddSeconds(120)
        $null = Invoke-EditionCli $custom @('--timeout','120','status')
        $custom.HostId = Wait-EditionReady $custom $upgradeDeadline -WaitForAdmission
        if ([DateTime]::UtcNow -ge $upgradeDeadline) { throw 'The upgraded Host exceeded its startup deadline.' }
        $evidence.upgradeStartupSeconds = $upgradeStartup.Elapsed.TotalSeconds
        $custom.WindowId = Start-EditionWindow $custom
        Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        if ((Invoke-EditionCli $custom @('config')).locale -cne $updated -or (Invoke-ShellCheck $custom) -cne 'Present' -or
            (Get-EditionHost $standard) -ne $standard.HostId -or (Invoke-ShellCheck $standard) -cne 'Present') {
            throw 'The edition upgrade failed to preserve independent configuration and Shell registrations.'
        }
        Assert-EditionProcess $standard $standard.WindowId 'MirrorPulse.App.exe'
        if ((Assert-EditionIcon $custom) -cne $evidence.icons.custom -or
            (Assert-EditionIcon $standard) -cne $evidence.icons.standard) { throw 'Upgrade changed the edition icons.' }
        if ([IO.File]::ReadAllText($managed) -cne $content) { throw 'Upgrade changed pinned bytes.' }
        $evidence.directLocal.upgrade = @{ pinnedBytesVerified=$true; previousVersion=$previousVersion.ToString(); installedVersion=$nextVersion.ToString()
            packageSha256=$upgradeHash; retainedDeployment=$true; standardStillRunning=$true }
    }

    if ($directPackage -and !$RunInstalledSoak) {
        function Assert-CustomContinuity {
            Assert-EditionProcess $custom $custom.WindowId 'MirrorPulse.App.exe'
            if ((Get-EditionHost $custom) -ne $custom.HostId -or (Invoke-ShellCheck $custom) -cne 'Present' -or
                (Assert-EditionIcon $custom) -cne $evidence.icons.custom -or
                (Invoke-EditionCli $custom @('--no-start','config')).theme -cne 'Dark' -or
                [IO.File]::ReadAllText($managed) -cne $content) { throw 'Standard maintenance disturbed the custom edition.' }
            Assert-DirectDeployment $custom $directInstallId $directInstanceId $directRootId $source $directLabel
        }

        $evidence.phase = 'Upgrade standard while custom remains online'
        $original = $standard.Installed
        $version = [version]$original.Version
        $replacement = [version]::new($version.Major, $version.Minor, ($version.Build + 1), 0)
        $standardPackage = Build-EditionPackage (Join-Path $scratch 'standard-upgrade') @("-p:MirrorPulseEditionPackageVersion=$replacement")
        $null = Invoke-EditionCli $standard @('--no-start','config','--theme','Light')
        Stop-EditionFromWindow $standard
        Add-AppxPackage -Path $standardPackage.FullName
        $standard.Installed = Get-AppxPackage -Name $standard.PackageName
        if (!$standard.Installed -or [version]$standard.Installed.Version -ne $replacement -or
            $standard.Installed.PackageFamilyName -cne $original.PackageFamilyName -or
            $standard.Installed.Architecture.ToString() -ine $architecture -or
            (Invoke-EditionCli $standard @('config')).theme -cne 'Light' -or
            (Assert-EditionIcon $standard) -cne $evidence.icons.standard) { throw 'Standard upgrade lost its identity or settings.' }
        $standard.HostId = Get-EditionHost $standard
        Assert-CustomContinuity
        $evidence.standardUpgrade = @{ packageSha256=(Get-FileHash -LiteralPath $standardPackage.FullName).Hash
            previousVersion=$version.ToString(); installedVersion=$replacement.ToString(); customStillRunning=$true }

        $evidence.phase = 'Remove standard while custom remains online'
        $null = Invoke-EditionCli $standard @('--no-start','host','stop')
        if ((Invoke-ShellCheck $standard -Unregister) -cne 'Absent') { throw 'Could not remove the standard test registration.' }
        Remove-AppxPackage -Package $standard.Installed.PackageFullName
        if ((Get-AppxPackage -Name $standard.PackageName) -or (Test-Path -LiteralPath $standard.AliasPath) -or
            (Invoke-ShellCheck $standard) -cne 'Absent') { throw 'Standard uninstall retained its package, alias or registration.' }
        Assert-CustomContinuity
        $evidence.customStillRunningAfterStandardUninstall = $true

        $evidence.phase = 'Reinstall standard alongside the upgraded direct edition'
        # The live custom edition already owns a reference to the installed framework.
        # Re-deploying that framework can terminate the very process we must preserve.
        Add-AppxPackage -Path $standardPackage.FullName -ErrorAction Stop
        Assert-CustomContinuity
        $standard.Installed = Get-AppxPackage -Name $standard.PackageName
        $edition = $standard
        $hostAttempt = [DateTimeOffset]::UtcNow
        $launch = Invoke-EditionCli $standard @('--timeout','120','host','start')
        $standard.WindowId = Start-EditionWindow $standard
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        Wait-EditionRegistration $standard $deadline
        do {
            $lifecycle = Invoke-EditionCli $standard @('--no-start','host','status')
            if ($lifecycle.processId -ne $launch.processId) { throw 'The reinstalled Host changed during startup.' }
            if ($lifecycle.state -ceq 'Running') { break }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($lifecycle.state -cne 'Running') { throw "The reinstalled Host remained $($lifecycle.state)." }
        $null = Invoke-EditionCli $standard @('--no-start','status')
        $standard.HostId = Get-EditionHost $standard
        $hostAttempt = $null
        Assert-CustomContinuity

        # MSIX removal discards the catalog, but leaves user folders behind. Exercise
        # empty-root reinstall first, then restart with the populated catalog intact.
        $evidence.phase = 'Scroll the standard deployment list'
        $install = Invoke-EditionCli $standard @('--no-start','adapter','install','--package',$directPackage.FullName)
        if (!$install.installedAdapterId) { throw 'The standard edition did not install signed Local.' }
        foreach ($index in 1..24) {
            $label = 'Offline sample {0:D2}' -f $index
            $folder = New-Item -ItemType Directory -Path (Join-Path $scratch $label)
            $null = Invoke-EditionCli $standard @('--no-start','instance','create','--install-id',$install.installedAdapterId,
                '--name',$label,'--root',('local=' + $label),'--config',('sourceDirectory=' + $folder.FullName),'--disabled')
        }
        $rows = @((Invoke-EditionCli $standard @('--no-start','status')).instances)
        if ($rows.Count -ne 24 -or @($rows | Where-Object enabled).Count) { throw 'Expected 24 disabled deployments.' }
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') -ProcessId $standard.WindowId -LongList
        if ($LASTEXITCODE) { throw 'Installed long list did not scroll.' }
        $evidence.longList = @{ count=$rows.Count; reachedBothEdges=$true }
        $evidence.phase = 'Restart the populated standard edition'
        $hostAttempt = [DateTimeOffset]::UtcNow
        $restart = Invoke-EditionCli $standard @('--timeout','120','host','restart')
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(90)
        do {
            $life = Invoke-EditionCli $standard @('--no-start','host','status')
            if ($life.processId -ne $restart.processId) { throw 'The populated Host changed during restart.' }
            if ($life.state -ceq 'Running') { break }
            Start-Sleep -Milliseconds 400
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        $newHost = Get-EditionHost $standard
        if ($newHost -eq $standard.HostId -or $newHost -ne $restart.processId) { throw 'The populated Host did not restart.' }
        $standard.HostId = $newHost
        $restored = @((Invoke-EditionCli $standard @('--no-start','status')).instances)
        if ($restored.Count -ne 24 -or @($restored | Where-Object enabled).Count -or
            @($rows.instanceId | Sort-Object -Unique).Count -ne 24 -or
            (Compare-Object $rows.instanceId $restored.instanceId)) { throw 'Restart changed the disabled deployment list.' }
        $hostAttempt = $null
        $evidence.longList.restoredAfterRestart = $true
        Assert-CustomContinuity
    }

    $evidence.phase = 'Custom edition uninstall'
    if ($RemovalScenario -ne 'none') {
        . (Join-Path $PSScriptRoot 'installed-direct-removal.ps1')
        Invoke-InstalledDirectRemoval
    } else {
        $null = Invoke-EditionCli $custom @('--no-start', 'host', 'stop')
        if ((Invoke-ShellCheck $custom -Unregister) -cne 'Absent') { throw 'Could not remove the test registration.' }
        Remove-AppxPackage -Package $custom.Installed.PackageFullName
    }
    if ((Get-AppxPackage -Name $custom.PackageName) -or (Test-Path -LiteralPath $custom.AliasPath) -or
        (Get-EditionHost $standard) -ne $standard.HostId -or (Invoke-ShellCheck $standard) -cne 'Present') {
        throw 'Uninstall left the custom alias or disturbed the running standard edition.'
    }
    Assert-EditionProcess $standard $standard.WindowId 'MirrorPulse.App.exe'
    if ((Assert-EditionIcon $standard) -cne $evidence.icons.standard) { throw 'Uninstall changed the standard icon.' }
    if ($directPackage -and $RemovalScenario -ne 'offline' -and [IO.File]::ReadAllText($sourceFile) -cne $content) { throw 'Uninstall changed source bytes.' }
    $evidence.standardStillRunningAfterCustomUninstall = $true
    if ($RemovalScenario -eq 'running') {
        Test-PopulatedReinstall
    }
    if ($VerifyInstalledAuthorization) {
        $evidence.phase = 'Installed WinUI authorization'
        . (Join-Path $PSScriptRoot 'installed-authorization-fixture.ps1')
        Invoke-InstalledAuthorization $standard
    }
    if ($VerifyDesktopTray) {
        $evidence.phase = 'Verify notification area interaction and Explorer restart'
        Show-EditionWindow $standard
        $report = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-tray.ps1') `
            -ProcessId $standard.WindowId -ProductName $standard.Name
        if ($LASTEXITCODE -ne 0 -or @($report).Count -ne 1) {
            $trayMarker = Join-Path $local "Packages/$($standard.Installed.PackageFamilyName)/LocalState/desktop-tray-status.txt"
            if (Test-Path -LiteralPath $trayMarker -PathType Leaf) {
                $observation = Get-Content -LiteralPath $trayMarker -Raw
                if ($observation -cmatch "\A$($standard.WindowId) (Registered|SubclassFailed|IconLoadFailed|AddFailed|ModifyFailed)\z") {
                    $evidence.trayRegistration = $Matches[1]
                }
            }
            throw 'Installed tray verification failed.'
        }
        $tray = $report | ConvertFrom-Json
        if ($tray.processId -ne $standard.WindowId -or $tray.left -ne $true -or $tray.right -ne $true -or
            $tray.explorerRestarted -ne $true -or $tray.dpi -le 0 -or (Get-EditionHost $standard) -ne $standard.HostId) {
            throw 'The tray did not retain the same WinUI and Host owners across Explorer restart.'
        }
        $evidence.tray = $tray
    }
    if ($VerifyDesktopLanguages) {
        $review = $null
        if ($StandardAdapterBundleDirectory) {
            # Keep the same WinUI process in the tray while the worker reconnects.
            # Only present notifications from the reconciled conflict set.
            $evidence.phase = 'Keep sync running in the background during conflict preparation'
            Hide-EditionWindow $standard $standard.WindowId
            $review = New-FirstUseConflict $standard $final.instances[0].instanceId $firstFile $originalFile $before
            $evidence.phase = 'Restore the original window after the conflict set is ready'
            Show-EditionWindow $standard
        }
        Verify-EditionDisplayLanguages $standard $review
    }
    if ($StandardAdapterBundleDirectory -and $env:TUTORIAL_IMAGES -ceq 'true' -and !$VerifyDesktopLanguages) {
        $evidence.phase = 'Render the signed deployment in Explorer'
        $null = Invoke-EditionCli $standard @('--no-start','sync','pin','--path',$memberPath,'--wait','--operation-id',[guid]::NewGuid().ToString('D'))
        $item = Invoke-EditionCli $standard @('--no-start','namespace','member','inspect',$memberPath)
        if ($item.pinState -cne 'Pinned' -or $item.contentAvailability -cne 'FullyAvailable') { throw 'Tutorial file was not pinned.' }
        & powershell.exe -NoLogo -NoProfile -NonInteractive -STA -File (Join-Path $PSScriptRoot 'save-tutorial-explorer.ps1') -Folder $firstPath
        if ($LASTEXITCODE) { throw 'Explorer tutorial rendering failed.' }
    }
    if ($VerifyDesktopAccessibility) {
        $evidence.phase = 'Verify Windows accessibility preferences'
        Show-EditionWindow $standard
        $report = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-accessibility.ps1') -ProcessId $standard.WindowId
        if ($LASTEXITCODE -ne 0 -or @($report).Count -ne 1) { throw 'Installed accessibility verification failed.' }
        $accessibility = $report | ConvertFrom-Json
        if ($accessibility.processId -ne $standard.WindowId -or $accessibility.highContrast -ne $true -or
            $accessibility.reducedMotion -ne $true -or $accessibility.narrowNavigation -ne $true -or
            $accessibility.restored -ne $true -or (Get-EditionHost $standard) -ne $standard.HostId) {
            throw 'The installed owners did not survive the accessibility preference matrix.'
        }
        $evidence.accessibility = $accessibility
    }
    if ($VerifyDisplayScale) {
        $evidence.phase = 'Verify Windows display scale changes'
        Show-EditionWindow $standard
        $report = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-display-scale.ps1') -ProcessId $standard.WindowId
        if ($LASTEXITCODE -ne 0 -or @($report).Count -ne 1) { throw 'Installed display scale verification failed.' }
        $scale = $report | ConvertFrom-Json
        if ($scale.processId -ne $standard.WindowId -or $scale.initialDpi -ne $scale.restoredDpi -or
            ($scale.observations.dpi -join ',') -cne '96,144,192' -or @($scale.observations | Where-Object narrow -ne $true).Count -or
            (Get-EditionHost $standard) -ne $standard.HostId) {
            throw 'The installed window did not complete and restore the actual Windows DPI matrix.'
        }
        $evidence.displayScale = $scale
    }
    $evidence.packages = @($editions | ForEach-Object { @{ identity=$_.PackageName; alias=$_.Alias; sha256=$_.Sha256 } })
    $evidence.phase = 'Complete'
    $evidence.verified = $true
} catch {
    $evidence.failure = @{ line=$_.InvocationInfo.ScriptLineNumber; type=$_.Exception.GetType().Name
        hresult=$_.Exception.GetBaseException().HResult }
    Write-Warning "Edition failure in $($evidence.phase) at line $($evidence.failure.line)."
    if ($hostAttempt -and $edition.Installed) {
        try {
            $roots = @(Get-EditionDataRoots $edition)
            $evidence.startupDiagnostics = Get-InstalledHostStartupDiagnostics -DataRoots $roots -Since $hostAttempt
            $evidence.processObservations = @(Get-InstalledHostExitObservation -ExpectedExecutable `
                (Join-Path $edition.Installed.InstallLocation 'host/MirrorPulse.Host.exe'))
        } catch { Write-Warning 'Bounded Host startup diagnostics could not be collected.' }
    }
    throw
} finally {
    foreach ($edition in $editions) {
        try {
            $installed = if ($edition.InstallAttempted) { Get-AppxPackage -Name $edition.PackageName -PackageTypeFilter Main }
            if ($installed) {
                if (!$edition.HostId -or !(Get-Process -Id $edition.HostId -ErrorAction SilentlyContinue)) {
                    try {
                        $owner = Invoke-EditionCli $edition @('--no-start', 'host', 'status')
                        Assert-EditionProcess $edition $owner.processId 'host\MirrorPulse.Host.exe'
                        $edition.HostId = $owner.processId
                    } catch { Write-Warning "Could not observe a running Host for $($edition.Name) after startup failure." }
                }
                if ($edition.HostId -and (Get-Process -Id $edition.HostId -ErrorAction SilentlyContinue)) {
                    $null = Invoke-EditionCli $edition @('--no-start', 'host', 'stop')
                }
                $null = Invoke-ShellCheck $edition -Unregister
                Remove-AppxPackage -Package $installed.PackageFullName
                if ((Get-AppxPackage -Name $edition.PackageName) -or (Test-Path -LiteralPath $edition.AliasPath)) {
                    throw 'The edition or its alias remained installed.'
                }
            }
        } catch { $cleanupFailed = $true; Write-Warning "Could not clean up $($edition.Name) verification state." }
    }
    if ($certificate) {
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)" -Force -ErrorAction SilentlyContinue
    }
    $evidence.cleanedUp = -not $cleanupFailed
    if ($cleanupFailed) { $evidence.verified = $false }
    $evidence | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $EvidencePath -Encoding utf8
    if ($cleanupFailed -and !$evidence.failure) { throw 'The edition coexistence fixture was not fully uninstalled.' }
}
