[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet("build-and-test", "official-package-arm64", "official-adapters")][string]$Job,
    [Parameter(Mandatory)][ValidateSet("win-x64", "win-arm64")][string]$Runtime,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][string[]]$TestManifests,
    [string]$PublishDirectory,
    [string]$AdapterDirectory,
    [string]$AdapterReleaseLockPath,
    [string]$IntegrationPath,
    [string]$TransferIntegrationPath,
    [string]$CrossPackageTransferIntegrationPath,
    [string]$InstalledPath,
    [string]$RejectedPath,
    [string]$NamespaceNonAdminPath,
    [switch]$RequireNative,
    [switch]$RequireNamespace,
    [switch]$RequireInstalled,
    [switch]$RequireInstalledShell
)

$ErrorActionPreference = "Stop"
$sourceSha = (& git -C (Join-Path $PSScriptRoot "..") rev-parse HEAD | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceSha -notmatch '^[0-9a-f]{40}$') { throw "The source commit is unavailable." }
if ($env:GITHUB_SHA -and $sourceSha -cne $env:GITHUB_SHA) { throw "Evidence must describe the checked-out GitHub commit." }
if ($env:GITHUB_SHA) {
    & git -C (Join-Path $PSScriptRoot "..") diff --quiet HEAD --
    if ($LASTEXITCODE -ne 0) { throw "CI evidence cannot describe modified tracked source files." }
}
$suites = @()
foreach ($path in $TestManifests) {
    $test = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($test.schemaVersion -ne 1 -or $test.suite -notin @("managed", "native", "official", "signed", "packaged", "namespace") -or
        $test.executed -le 0 -or $test.skipped -lt 0 -or $test.selected -ne ($test.executed + $test.skipped)) {
        throw "A test evidence manifest has invalid execution counts."
    }
    if ($test.suite -ceq 'namespace') {
        . (Join-Path $PSScriptRoot 'namespace-evidence-policy.ps1')
        Assert-NamespaceTestExecution $test (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'test-suites.json') -Raw | ConvertFrom-Json)
    }
    $categories = @($test.categories | ForEach-Object {
        if ($_.category -notin @("managed", "native", "official", "signed", "packaged") -or
            $_.executed -lt 0 -or $_.skipped -lt 0 -or $_.selected -ne ($_.executed + $_.skipped)) {
            throw "A test category has invalid execution counts."
        }
        [pscustomobject][ordered]@{category=$_.category;selected=[int]$_.selected;executed=[int]$_.executed;skipped=[int]$_.skipped}
    })
    if (($categories | Measure-Object selected -Sum).Sum -ne $test.selected -or
        ($categories | Measure-Object executed -Sum).Sum -ne $test.executed) { throw "Test category totals do not match." }
    $suite = [ordered]@{suite=$test.suite;selected=[int]$test.selected;executed=[int]$test.executed;skipped=[int]$test.skipped;categories=$categories}
    if ($test.suite -cin @('native', 'namespace')) { $suite.results = @($test.results) }
    $suites += [pscustomobject]$suite
}
if (@($suites.suite | Select-Object -Unique).Count -ne $suites.Count) { throw "Duplicate test suites cannot be counted twice." }
$requiredSuite = switch ($Job) { "build-and-test" { "managed" }; "official-package-arm64" { "signed" }; "official-adapters" { "official" } }
if ($suites.suite -notcontains $requiredSuite) { throw "The job's required test suite is missing." }
if ($RequireNamespace -and ($Job -cne 'official-package-arm64' -or $suites.suite -notcontains 'namespace')) {
    throw 'Dedicated ARM64 namespace verification is missing.'
}
if ($RequireNative) {
    . (Join-Path $PSScriptRoot 'test-execution-policy.ps1')
    $suiteCatalog = Get-Content -LiteralPath (Join-Path $PSScriptRoot "test-suites.json") -Raw | ConvertFrom-Json
    $native = @($suites | Where-Object suite -eq "native")
    if ($native.Count -ne 1) { throw 'The dedicated native suite is missing or repeated.' }
    Assert-NativeTestExecution -Evidence $native[0] -Catalog $suiteCatalog
}
$artifacts = @()
function Add-Artifact([string]$Root, [string]$RelativePath, [string]$Prefix, [string]$ExpectedHash, [long]$ExpectedLength) {
    if ($RelativePath -notmatch '^[A-Za-z0-9._/-]+$' -or $RelativePath.StartsWith('/') -or
        @($RelativePath.Split('/') | Where-Object { $_ -in @('', '.', '..') }).Count -ne 0) {
        throw "An artifact path is not a safe relative path."
    }
    $file = Get-Item -LiteralPath (Join-Path $Root $RelativePath) -ErrorAction Stop
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($file.PSIsContainer -or $file.Length -ne $ExpectedLength -or $hash -cne $ExpectedHash) {
        throw "A published artifact no longer matches its manifest."
    }
    [ordered]@{path="$Prefix/$RelativePath";length=$file.Length;sha256=$hash}
}
if ($PublishDirectory) {
    $publish = Get-Content -LiteralPath (Join-Path $PublishDirectory "publish-manifest.json") -Raw | ConvertFrom-Json
    if ($publish.schemaVersion -ne 1 -or $publish.runtime -ne $Runtime -or $publish.files.Count -eq 0) { throw "Invalid publish manifest." }
    foreach ($file in $publish.files) { $artifacts += Add-Artifact $PublishDirectory $file.path "cli-host" $file.sha256 $file.length }
    if ($publish.files.path -notcontains "mp.exe" -or $publish.files.path -notcontains "host/MirrorPulse.Host.exe") { throw "CLI or Host payload is missing." }
}
if ($AdapterDirectory) {
    $aggregate = @(Get-Content -LiteralPath (Join-Path $AdapterDirectory "official-adapters.manifest.json") -Raw | ConvertFrom-Json)
    $catalog = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'official-adapters.json') -Raw | ConvertFrom-Json
    if ($aggregate.Count -ne @($catalog.adapters).Count -or
        @(Compare-Object -ReferenceObject @($catalog.adapters.adapterId) -DifferenceObject @($aggregate.adapterId) -CaseSensitive).Count -ne 0) {
        throw 'The official aggregate must contain exactly the packages in the official Adapter catalog.'
    }
    foreach ($adapter in $aggregate) {
        $relative = "$($adapter.adapterId)/$($adapter.package)"
        $artifacts += Add-Artifact $AdapterDirectory $relative "official-adapters" $adapter.packageSha256 $adapter.packageLength
    }
}
$candidateHash = $null
if ($AdapterReleaseLockPath) {
    . (Join-Path $PSScriptRoot 'official-adapter-release-policy.ps1')
    $null = Read-OfficialAdapterReleaseCandidate -Path $AdapterReleaseLockPath -SourceSha $sourceSha
    $candidateFile = Get-Item -LiteralPath $AdapterReleaseLockPath
    $candidateHash = (Get-FileHash -LiteralPath $candidateFile.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $artifacts += Add-Artifact $candidateFile.Directory.FullName $candidateFile.Name 'official-candidate' $candidateHash $candidateFile.Length
}
if ($artifacts.Count -eq 0) { throw "No artifact hashes were verified." }
$checks = @()
if ($NamespaceNonAdminPath) {
    if ($Job -cne 'official-package-arm64') { throw 'The ordinary-user namespace gate belongs to the ARM64 job.' }
    $ordinary = Get-Content -LiteralPath $NamespaceNonAdminPath -Raw | ConvertFrom-Json
    . (Join-Path $PSScriptRoot 'namespace-nonadmin-evidence-policy.ps1')
    Assert-OrdinaryUserNamespaceEvidence $ordinary (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'test-suites.json') -Raw | ConvertFrom-Json) 'Arm64'
    if ($ordinary.sourceSha -cne $sourceSha) { throw 'The ordinary-user evidence describes another source commit.' }
    $ordinaryRoot = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($NamespaceNonAdminPath))
    foreach ($item in @(@{path='context.json';hash=$ordinary.contextSha256}, @{path='namespace.trx';hash=$ordinary.trxSha256})) {
        $original = Get-Item -LiteralPath (Join-Path $ordinaryRoot $item.path)
        $artifacts += Add-Artifact $ordinaryRoot $item.path 'namespace-nonadmin' $item.hash $original.Length
    }
    $checks += [ordered]@{name='namespace-nonadmin';executed=$true;observations=$ordinary}
}
if ($IntegrationPath) {
    $integration = Get-Content -LiteralPath $IntegrationPath -Raw | ConvertFrom-Json
    if ($integration.schemaVersion -ne 2 -or $integration.runtime -ne $Runtime -or $integration.regression -ne $true) {
        throw "The CLI regression verification is incomplete."
    }
    . (Join-Path $PSScriptRoot 'cli-regression-evidence-policy.ps1')
    Assert-CliRegressionObservations $integration
    $checks += [ordered]@{name="signed-local-cli-regression";executed=$true;rangeRead=$true;offlineQueueRetained=$true;uploadJournalDrained=$true;conflictPersisted=$true;cursorPersisted=$true;hydration=$integration.hydration;namespace=$integration.namespace}
} elseif ($Job -eq "official-package-arm64") { throw "The signed Local CLI regression evidence is missing." }
if ($TransferIntegrationPath) {
    $transfers = Get-Content -LiteralPath $TransferIntegrationPath -Raw | ConvertFrom-Json
    if ($transfers.runtime -cne $Runtime -or $transfers.sourceSha -cne $sourceSha) { throw 'The signed CLI transfer evidence belongs to another source or runtime.' }
    . (Join-Path $PSScriptRoot 'cli-transfer-evidence-policy.ps1')
    Assert-CliTransferObservations $transfers -RequireSingleRoot -RequireDirectory -RequirePreparedRestart
    $checks += [ordered]@{name='signed-local-cli-transfers';executed=$true;observations=$transfers}
}
if ($CrossPackageTransferIntegrationPath) {
    $transfers = Get-Content -LiteralPath $CrossPackageTransferIntegrationPath -Raw | ConvertFrom-Json
    if ($transfers.schemaVersion -ne 3 -or $transfers.runtime -cne $Runtime -or $transfers.sourceSha -cne $sourceSha) {
        throw 'The signed cross-package transfer evidence belongs to another source or runtime.'
    }
    . (Join-Path $PSScriptRoot 'cli-transfer-evidence-policy.ps1')
    Assert-CliTransferObservations $transfers -RequireSingleRoot -RequirePreparedRestart
    $checks += [ordered]@{name='signed-cross-package-cli-transfers';executed=$true;observations=$transfers}
}
if ($InstalledPath) {
    $installed = Get-Content -LiteralPath $InstalledPath -Raw | ConvertFrom-Json
    if ($installed.schemaVersion -ne 1 -or $installed.runtime -ne $Runtime -or $installed.installedIdentity -ne $true -or
        $installed.cliAlias -ne $true -or $installed.hostAutoStart -ne $true -or $installed.uninstalled -ne $true -or
        $installed.cloudFilesRegistration -ne $true -or $installed.adapterAssociation -ne $true -or
        $installed.packageSha256 -notmatch '^[0-9a-f]{64}$' -or $installed.osProductType -ne 1 -or
        $installed.osVersion -notmatch '^10\.0\.\d+\.\d+$' -or
        [version]$installed.osVersion -lt [version]'10.0.26100.0' -or $installed.minimumVersion -ne '10.0.26100.0') {
        throw "The installed MSI evidence is incomplete or is not from a supported desktop build."
    }
    $shellRegistered = $installed.shellRegistration -is [bool] -and $installed.shellRegistration
    $shellEntryPointVerified = $installed.shellEntryPointVerified -is [bool] -and $installed.shellEntryPointVerified
    if ($RequireInstalledShell -and (-not $shellRegistered -or -not $shellEntryPointVerified -or
        $installed.sourceSha -cne $sourceSha -or ($env:GITHUB_RUN_ID -and $installed.runId -cne $env:GITHUB_RUN_ID))) {
        throw "The installed Shell registration and entry-point proof must come from this source and workflow run."
    }
    $checks += [ordered]@{name="installed-msi";executed=$true;packageSha256=$installed.packageSha256;installedIdentity=$true;cliAlias=$true;hostAutoStart=$true;uninstalled=$true;cloudFilesRegistration=$true;adapterAssociation=$true;shellRegistration=$shellRegistered;shellEntryPointVerified=$shellEntryPointVerified;osVersion=$installed.osVersion;osProductType=1;minimumVersion=$installed.minimumVersion}
} elseif ($RequireInstalled -or $RequireInstalledShell) { throw "The installed MSI evidence is missing." }
if ($RejectedPath) {
    $rejected = Get-Content -LiteralPath $RejectedPath -Raw | ConvertFrom-Json
    if ($rejected.schemaVersion -ne 1 -or $rejected.runtime -ne $Runtime -or $rejected.osProductType -notin @(2,3) -or
        $rejected.osVersion -notmatch '^10\.0\.\d+\.\d+$' -or $rejected.cliRejected -ne $true -or
        $rejected.hostRejected -ne $true -or $rejected.stateUntouched -ne $true) { throw "Windows Server rejection evidence is incomplete." }
    $checks += [ordered]@{name="unsupported-server";executed=$true;osVersion=$rejected.osVersion;osProductType=[int]$rejected.osProductType;cliRejected=$true;hostRejected=$true;stateUntouched=$true}
} elseif ($Job -eq 'build-and-test' -and $env:GITHUB_SHA) { throw "Windows Server rejection evidence is required in CI." }
[ordered]@{
    schemaVersion=1;sourceSha=$sourceSha;job=$Job;runtime=$Runtime
    officialAdapterCandidateSha256=$candidateHash
    tests=$suites;checks=$checks;artifacts=$artifacts
} | ConvertTo-Json -Depth 16 -WarningAction Stop | Set-Content -LiteralPath $OutputPath -Encoding utf8
Write-Output "Saved verified $Job evidence for $sourceSha ($Runtime)."
