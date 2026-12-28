[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [switch]$VerifyShell,
    [string]$EvidencePath
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot 'installed-startup-diagnostics.ps1')
. (Join-Path $PSScriptRoot 'installed-msi.ps1')
. (Join-Path $PSScriptRoot 'installed-shell-observations.ps1')
. (Join-Path $PSScriptRoot 'installed-shell-process-boundary.ps1')
. (Join-Path $PSScriptRoot 'installed-runtime-layout.ps1')
. (Join-Path $PSScriptRoot 'installed-runtime-originals.ps1')
if (-not $IsWindows) {
    throw "MSI Cloud Files verification requires Windows."
}
$os = Get-CimInstance -ClassName Win32_OperatingSystem
$version = [version]$os.Version
$osVersion = [version]::new($version.Major, $version.Minor, $version.Build, 0).ToString()
if ($os.ProductType -ne 1 -or [version]$osVersion -lt [version]"10.0.26100.0") {
    throw "Installed MSI verification requires a supported Windows 11 desktop test user."
}

$project = Join-Path $PSScriptRoot "..\src\MirrorPulse.App\MirrorPulse.App.csproj"
$packageRoot = Join-Path ([IO.Path]::GetTempPath()) "MirrorPulse-msi-$([guid]::NewGuid().ToString('N'))"
$scratch = $packageRoot
$package = $null
$installed = $null
$uninstallFailed = $false
$aliasPath = $null
$local = [Environment]::GetFolderPath('LocalApplicationData')
$edition = @{PackageName='standard';Prefix='MirrorPulse'}
$architecture = $Runtime.Substring(4)
$verificationPhase = 'Build'
$hostAttemptedAt = $null
$statusExitCode = $null
$shellAttemptedAt = $null
$probeProcess = $null
$shellOutputPrepared = $false
$shellEntryPointVerified = $false
$installedInputPreparation = $null
$installedInputCompletion = $null
$installedProcessImageBindings = @()
$installedProcessImageCompletion = $null
$installedManagedModuleBindings = @()
$installedManagedModuleCompletion = $null
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$installedSourceSha = $env:GITHUB_SHA
if ([string]::IsNullOrEmpty($installedSourceSha)) { $installedSourceSha = git -C $workspaceRoot rev-parse HEAD }
if ($installedSourceSha -cnotmatch '^[0-9a-f]{40}$' -or (git -C $workspaceRoot rev-parse HEAD) -cne $installedSourceSha) {
    throw 'Installed runtime verification requires the exact checked-out source revision.'
}

if ((Get-InstalledEdition $edition) -or (Test-Path "$local\Programs\MirrorPulse") -or
    (Test-Path "$local\MirrorPulse") -or (Test-Path "$env:USERPROFILE\MirrorPulse")) {
    throw 'Use a clean test account.'
}
try {
    $package = Build-EditionPackage $packageRoot @("-p:MirrorPulseShellProbe=$($VerifyShell.IsPresent.ToString().ToLowerInvariant())")
    $packageSha256 = (Get-FileHash $package.FullName).Hash.ToLowerInvariant()
    $originals = Join-Path $packageRoot 'payload.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory("$packageRoot\payload",$originals,[IO.Compression.CompressionLevel]::Fastest,$false)
    Invoke-InstallerTransaction i $package.FullName
    $installed = Get-InstalledEdition $edition
    if (!$installed -or $installed.Architecture -ine $architecture -or (Get-FileHash $package.FullName).Hash -ine $packageSha256) {
        throw 'The installed architecture or input package changed.'
    }
    $installedInputPreparation = Start-InstalledRuntimeOriginals -Workspace $workspaceRoot -PackagePath $originals `
        -InstallLocation $installed.InstallLocation -Runtime $Runtime -SourceSha $installedSourceSha `
        -OutputDirectory (Join-Path $workspaceRoot 'artifacts/test-results/installed-msi-originals')
    # The ZIP indexes individual payload files. Preserve the separate installer
    # that Windows actually consumed, including its MSI tables and upgrade identity.
    $retainedMsi = Join-Path $installedInputPreparation.outputDirectory 'installer.msi'
    $installer = Copy-InstalledRuntimeOriginal $package.FullName $packageRoot $retainedMsi `
        $workspaceRoot $installedInputPreparation.outputDirectory 512MB
    if ($installer.sha256 -ine $packageSha256) { throw 'The retained MSI differs from the installed package.' }
    . (Join-Path $PSScriptRoot 'installed-process-images.ps1')
    . (Join-Path $PSScriptRoot 'installed-managed-modules.ps1')
    Initialize-InstalledProcessImageReader
    $installedInputManifest = Get-Content -LiteralPath (Join-Path $installedInputPreparation.outputDirectory 'prepared.json') -Raw | ConvertFrom-Json -DateKind String

    $expected = '"' + $installed.InstallLocation + '\MirrorPulse.App.exe" --open "%1"'
    foreach ($name in 'MirrorPulse.Adapter','mirrorpulse-standard') {
        if ((Get-Item "HKCU:\Software\Classes\$name\shell\open\command").GetValue('') -ine $expected) {
            throw 'Wrong installed activation target.'
        }
    }
    $originalPath = $env:Path
    $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
    $mpCommand = Get-Command mp.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $mpCommand -or $mpCommand.Source -ine (Join-Path $installed.InstallLocation mp.exe)) {
        throw "The installed MSI did not register the mp.exe app execution alias."
    }
    $env:Path = $originalPath
    $aliasPath = $mpCommand.Source
    $versionOutput = (& $mpCommand.Source --version 2>&1 | Out-String).Trim()
    if ($versionOutput -notmatch "MirrorPulse mp") {
        throw "The registered mp.exe alias did not return the CLI version: $versionOutput"
    }
    $verificationPhase = 'HostAutoStart'
    $hostAttemptedAt = [DateTimeOffset]::UtcNow
    $statusProcess = Invoke-InstalledStatusWithImageBinding -AliasPath $mpCommand.Source -Prepared $installedInputManifest `
        -ExpectedPackageFullName $installed.ProductCode -PreparedSha256 $installedInputPreparation.preparedSha256 -ObserveManagedModules
    $statusOutput = $statusProcess.output
    $statusExitCode = $statusProcess.exitCode
    $installedProcessImageBindings += $statusProcess.imageBinding
    $installedManagedModuleBindings += $statusProcess.managedModuleBinding
    if ($statusExitCode -ne 0) {
        throw "The installed CLI did not auto-start its installed Host: $statusOutput"
    }
    $status = $statusOutput | ConvertFrom-Json
    if ($status.kind -ne "result" -or $null -eq $status.data.instances) {
        throw "The packaged CLI status result is invalid."
    }
    $hostStatusOutput = (& $mpCommand.Source --json host status 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'The original installed Host lifecycle status could not identify its running process.' }
    $hostStatus = $hostStatusOutput | ConvertFrom-Json
    if ($hostStatus.kind -cne 'result' -or $hostStatus.data.processId -le 0) { throw 'The original installed Host lifecycle status has no process identity.' }
    $installedHostProcess = [Diagnostics.Process]::GetProcessById([int]$hostStatus.data.processId)
    try {
        $installedProcessImageBindings += Get-InstalledProcessImageBinding -Process $installedHostProcess -Prepared $installedInputManifest `
            -Role Host -RelativePath 'host/MirrorPulse.Host.exe' -ExpectedPackageFullName $installed.ProductCode `
            -PreparedSha256 $installedInputPreparation.preparedSha256
        $installedManagedModuleBindings += Get-InstalledManagedModuleBinding -Process $installedHostProcess -Prepared $installedInputManifest `
            -Role Host -RelativePath 'host/MirrorPulse.Host.exe' -ExpectedPackageFullName $installed.ProductCode `
            -PreparedSha256 $installedInputPreparation.preparedSha256
    } finally { $installedHostProcess.Dispose() }
    $registration = "MirrorPulse!$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)!Default"
    $manager = "SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\$registration"
    if (!(Test-Path "HKLM:\$manager") -and !(Test-Path "HKCU:\$manager")) { throw 'Missing installed Explorer registration.' }
    & $mpCommand.Source --json host stop 2>$null | Out-Null
    if ($LASTEXITCODE) { throw 'The installed Host did not stop.' }
    $verificationPhase = 'Shell'

    if ($VerifyShell) {
        $resultPath = Join-Path $packageRoot "packaged-shell-probe.result"
        $appExe = Join-Path $installed.InstallLocation "MirrorPulse.App.exe"
        if (-not (Test-Path -LiteralPath $appExe)) {
            throw "The installed MirrorPulse app executable was not found."
        }

        $shellAttemptedAt = [DateTimeOffset]::UtcNow
        $entryPoint=Get-InstalledManagedEntryPoint -AssemblyPath (Join-Path $installed.InstallLocation 'MirrorPulse.App.dll')
        if ($entryPoint.type -cne 'MirrorPulse.App.MirrorPulsePackagedShellProbeEntryPoint' -or $entryPoint.method -cne 'Main') {
            throw 'The installed App assembly does not contain the requested Shell probe entry point.'
        }
        $shellEntryPointVerified = $true

        Initialize-InstalledShellProbeOutput -ResultPath $resultPath
        $shellOutputPrepared = $true
        $env:MIRRORPULSE_PACKAGED_SHELL_PROBE_RESULT = $resultPath
        try {
            $expectedHostRoot = Join-Path $env:USERPROFILE MirrorPulse
            $probeProcess = [Diagnostics.Process]::Start((New-InstalledShellProbeStartInfo -ExecutablePath $appExe -ResultPath $resultPath -ExpectedHostRoot $expectedHostRoot))
            $deadline = [DateTime]::UtcNow.AddMinutes(2)
            $installedProcessImageBindings += Get-InstalledProcessImageBinding -Process $probeProcess -Prepared $installedInputManifest `
                -Role App -RelativePath 'MirrorPulse.App.exe' -ExpectedPackageFullName $installed.ProductCode `
                -PreparedSha256 $installedInputPreparation.preparedSha256
            $installedManagedModuleBindings += Get-InstalledManagedModuleBinding -Process $probeProcess -Prepared $installedInputManifest `
                -Role App -RelativePath 'MirrorPulse.App.exe' -ExpectedPackageFullName $installed.ProductCode `
                -PreparedSha256 $installedInputPreparation.preparedSha256
            $probeObservation = Wait-InstalledShellProbeResult -Process $probeProcess -ResultPath $resultPath -DeadlineUtc $deadline
        }
        finally {
            Remove-Item Env:\MIRRORPULSE_PACKAGED_SHELL_PROBE_RESULT -ErrorAction SilentlyContinue
        }

        if ($probeObservation.resultState -cnotin @('Success','Failure')) {
            throw "The packaged App process did not report a Shell probe result."
        }

        $probeResult = (Get-Content -LiteralPath $resultPath -Raw).Trim()
        if ($probeResult -ne "success") {
            throw "The packaged App Shell probe failed: $probeResult"
        }

        Write-Output "Verified packaged Shell registration for $($installed.ProductCode)."
    }

    $installedInputCompletion = Complete-InstalledRuntimeOriginals -Workspace $workspaceRoot -SourceSha $installedSourceSha `
        -InstallLocation $installed.InstallLocation -OutputDirectory $installedInputPreparation.outputDirectory `
        -PreparedSha256 $installedInputPreparation.preparedSha256
    $installedProcessImageCompletion = Complete-InstalledProcessImageBindings -Workspace $workspaceRoot `
        -OutputDirectory $installedInputPreparation.outputDirectory -Prepared $installedInputManifest -Bindings $installedProcessImageBindings `
        -PreparedSha256 $installedInputPreparation.preparedSha256 -CollectedSha256 $installedInputCompletion.collectedSha256 `
        -ExpectedPackageFullName $installed.ProductCode -VerifyShell $VerifyShell.IsPresent
    $installedManagedModuleCompletion = Complete-InstalledManagedModuleBindings -Workspace $workspaceRoot `
        -OutputDirectory $installedInputPreparation.outputDirectory -Prepared $installedInputManifest -Bindings $installedManagedModuleBindings `
        -PreparedSha256 $installedInputPreparation.preparedSha256 -CollectedSha256 $installedInputCompletion.collectedSha256 `
        -ExpectedPackageFullName $installed.ProductCode -VerifyShell $VerifyShell.IsPresent
    if ((Get-FileHash -LiteralPath $retainedMsi).Hash -ine $packageSha256) { throw 'The original MSI changed.' }
    Write-Output "Verified installed MSI $($installed.ProductCode), mp.exe alias, installed Host auto-start, Cloud Files, and .mpadapter identities."
}
catch {
    if ($verificationPhase -eq 'HostAutoStart' -and $EvidencePath -and $null -ne $hostAttemptedAt) {
        try {
            $roots=[Collections.Generic.List[string]]::new()
            if ($env:MIRRORPULSE_DATA_ROOT) { $roots.Add([IO.Path]::GetFullPath($env:MIRRORPULSE_DATA_ROOT)) }
            $local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
            $roots.Add((Join-Path $local 'MirrorPulse'))
            if ($null -ne $installed) {
                $processes=@(Get-InstalledHostExitObservation -ExpectedExecutable (Join-Path $installed.InstallLocation 'host/MirrorPulse.Host.exe'))
            } else { $processes=@() }
            $diagnostics=Get-InstalledHostStartupDiagnostics -DataRoots $roots.ToArray() -Since $hostAttemptedAt
            $directory=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))
            New-Item -ItemType Directory -Path $directory -Force|Out-Null
            [ordered]@{schemaVersion=1;sourceSha=$env:GITHUB_SHA;runId=$env:GITHUB_RUN_ID;runtime=$Runtime;
                phase='HostAutoStart';verified=$false;hostAutoStart=$false;cliExitCode=$statusExitCode;
                attemptedAt=$hostAttemptedAt.ToString('O');processes=$processes;diagnostics=$diagnostics}|
                ConvertTo-Json -Depth 7|Set-Content -LiteralPath (Join-Path $directory 'installed-startup-failure.json') -Encoding utf8
            Write-Host "Installed startup diagnostics retained: $($diagnostics.records.Count) bounded Host records."
        } catch { Write-Host 'Installed startup diagnostics were unavailable; the original verification failure is retained.' }
    }
    if ($verificationPhase -eq 'Shell' -and $VerifyShell -and $EvidencePath -and $null -ne $shellAttemptedAt) {
        try {
            $observation=Get-InstalledShellProbeObservation -Process $probeProcess -ResultPath $resultPath
            $directory=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($EvidencePath))
            New-Item -ItemType Directory -Path $directory -Force|Out-Null
            [ordered]@{schemaVersion=1;sourceSha=$env:GITHUB_SHA;runId=$env:GITHUB_RUN_ID;runtime=$Runtime;
                phase='Shell';verified=$false;shellRegistration=$false;entryPointVerified=$shellEntryPointVerified;outputPrepared=$shellOutputPrepared;attemptedAt=$shellAttemptedAt.ToString('O');probe=$observation;
                processBoundary=(Get-InstalledShellProbeProcessBoundary -Process $probeProcess)}|
                ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $directory 'installed-shell-failure.json') -Encoding utf8
            Write-Host 'Installed Shell failure observations retained.'
        } catch { Write-Host 'Installed Shell observations were unavailable; the original verification failure is retained.' }
    }
    throw
}
finally {
    if ($null -ne $installed) {
        if ($probeProcess -and !$probeProcess.HasExited -and !$probeProcess.WaitForExit(30000)) {
            throw 'The desktop probe did not exit.'
        }
        $null = & "$($installed.InstallLocation)\mp.exe" --json config --unregister-empty-root --confirm
        if ($LASTEXITCODE) { throw 'The installed test root did not disconnect.' }
        Invoke-InstallerTransaction x $installed.ProductCode
        if ((Get-InstalledEdition $edition) -or ($aliasPath -and (Test-Path $aliasPath))) { $uninstallFailed = $true }
    }
    if (Test-Path -LiteralPath $packageRoot) {
        Remove-Item -LiteralPath $packageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($uninstallFailed) {
        throw "The test MSI package or mp.exe app execution alias remained registered after uninstall."
    }
}
if ($EvidencePath) {
    [ordered]@{
        schemaVersion=1;runtime=$Runtime;packageSha256=$packageSha256;sourceSha=$installedSourceSha;runId=$env:GITHUB_RUN_ID
        osVersion=$osVersion;osProductType=[int]$os.ProductType;minimumVersion="10.0.26100.0"
        installedIdentity=$true;cliAlias=$true;hostAutoStart=$true
        cloudFilesRegistration=$true;adapterAssociation=$true;uninstalled=$true
        shellRegistration=$VerifyShell.IsPresent
        shellEntryPointVerified=$shellEntryPointVerified
        installerOriginal=@{archivePath=$installer.archivePath;length=$installer.length;sha256=$packageSha256}
        runtimeInputOriginals=$installedInputCompletion
        processImageOriginals=$installedProcessImageCompletion
        managedModuleOriginals=$installedManagedModuleCompletion
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $EvidencePath -Encoding utf8
}
