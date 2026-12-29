param([Parameter(Mandatory)][string]$Scenario)
$ErrorActionPreference = 'Stop'
$plan = Get-Content eng/release/plan.json -Raw | ConvertFrom-Json
$version = $plan.version
$arch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
./eng/restore-adapter-sdk.ps1 -RequireCachedPackage
dotnet restore MirrorPulse.sln --locked-mode
if ($LASTEXITCODE) { throw 'Locked restore failed.' }
$lock = 'artifacts/official-adapter-releases.json'
if ($Scenario -eq 'native') {
    dotnet build tests/MirrorPulse.CloudFiles.CfSharp.Tests -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Native build failed.' }
    $env:MIRRORPULSE_NAMESPACE_TEST_ARCHITECTURE = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    ./eng/prepare-native-ci-volume.ps1
    ./eng/verify-native.ps1
    return
}
./eng/aggregate-official-adapters.ps1 -ReleaseLockPath $lock -OutputDirectory artifacts/official
if ($Scenario -eq 'build') {
    $props = ./eng/prepare-standard-adapter-bundle.ps1 -AggregateDirectory artifacts/official -OutputPath artifacts/bundle.props
    $package = ./eng/build-msi.ps1 -Architecture $arch -Destination artifacts/build -Version $version -AcceptWix7 -BuildProperties @("-p:MirrorPulseStandardAdapterBundle=$props")
    ./eng/desktop-check.ps1 -Package $package.FullName -Architecture $arch
    if ((Get-AuthenticodeSignature $package.FullName).Status -ne 'NotSigned') { throw 'Unexpected signing state.' }
    New-Item -Type Directory out | Out-Null
    Copy-Item $package.FullName out
    Copy-Item $lock "out/$arch.json"
    "hash=$((Get-FileHash $package.FullName).Hash)" >> $env:GITHUB_OUTPUT
    return
}
if ($Scenario -eq 'workers') {
    ./eng/prepare-native-ci-volume.ps1
    $env:MIRRORPULSE_OFFICIAL_AGGREGATE = (Resolve-Path artifacts/official).Path
    $env:MIRRORPULSE_SMB_TEST_BACKING = Join-Path $env:RUNNER_TEMP 'mirrorpulse-smb-test'
    $env:MIRRORPULSE_SMB_TEST_SHARE = '\\localhost\MirrorPulseCiTest'
    New-Item -Type Directory $env:MIRRORPULSE_SMB_TEST_BACKING | Out-Null
    New-SmbShare -Name MirrorPulseCiTest -Path $env:MIRRORPULSE_SMB_TEST_BACKING -FullAccess $env:USERNAME | Out-Null
    try {
        $tests = (Get-Content eng/test-suites.json -Raw | ConvertFrom-Json).required.signedWorkers
        if ($tests.Count -ne 3) { throw 'Missing signed Worker tests.' }
        $filter = ($tests | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
        dotnet test tests/MirrorPulse.Core.Tests -c Release --no-restore --filter $filter --logger trx --results-directory artifacts/test-results/signed-workers
        if ($LASTEXITCODE) { throw 'Signed Worker tests failed.' }
        ./eng/verify-test-results.ps1 -Suite signedWorkers -ResultsDirectory artifacts/test-results/signed-workers
    } finally { Remove-SmbShare -Name MirrorPulseCiTest -Force }
    $test = 'MirrorPulse.Core.Tests.SignedThirdPartyPackageTests.ExplicitlyTrustedPublisherCanInstallOnlyCompatibleStandalonePackage'
    $cases = (Get-Content eng/test-suites.json -Raw | ConvertFrom-Json).requiredCases.$test
    if ($cases.Count -ne 9) { throw 'Unexpected third-party trust contract.' }
    dotnet test tests/MirrorPulse.Core.Tests -c Release --no-build --filter "FullyQualifiedName=$test" --logger 'trx;LogFileName=trust.trx' --results-directory artifacts/test-results/trust
    if ($LASTEXITCODE) { throw 'Third-party package contract failed.' }
    [xml]$report = Get-Content artifacts/test-results/trust/trust.trx -Raw
    $executed = @($report.TestRun.Results.UnitTestResult)
    if ($executed.Count -ne $cases.Count -or @($executed | Where-Object outcome -CNE 'Passed').Count -or
        (Compare-Object $cases $executed.testName -CaseSensitive)) { throw 'Incomplete third-party trust results.' }
    return
}
$msi = Get-Item "out/MirrorPulse-$version-arm64.msi"
if ((Get-FileHash $msi.FullName).Hash -cne $env:ARM_HASH -or
    (Get-FileHash out/arm64.json).Hash -cne (Get-FileHash $lock).Hash) { throw 'Candidate inputs changed.' }
if ($Scenario -eq 'upgrade') {
    Copy-Item $msi.FullName artifacts/upgraded.msi
    $previous = ./eng/build-msi.ps1 -Architecture arm64 -Destination artifacts/base -Version 1.0.0-preview.1 -AcceptWix7
    Copy-Item $previous.FullName artifacts/desktop.msi
    Copy-Item artifacts/official/com.mirrorpulse.adapter.local artifacts/edition-local -Recurse
    dotnet build tests/MirrorPulse.CfSharp.CrashProbe -c Release --no-restore -o artifacts/probe
    if ($LASTEXITCODE) { throw 'Probe build failed.' }
    ./eng/desktop-account.ps1 -Baseline 1.0.0-preview.1 -TargetVersion $version
    return
}
$options = @{ ExpectedArchitecture='Arm64'; EvidencePath='artifacts/edition-coexistence.json'; CandidateMsi=$msi.FullName }
if ($Scenario -eq 'setup') {
    $options.StandardAdapterBundleDirectory = 'artifacts/official'
} else {
    $local = @(Get-Content artifacts/official/official-adapters.manifest.json -Raw | ConvertFrom-Json |
        Where-Object adapterId -CEQ 'com.mirrorpulse.adapter.local')
    if ($local.Count -ne 1) { throw 'Expected one Local release.' }
    $options.DirectLocalPackagePath = Join-Path artifacts/official/com.mirrorpulse.adapter.local $local[0].package
    $options.DirectLocalPackageSha256 = $local[0].packageSha256
    if ($Scenario -eq 'soak') { $options.RunInstalledSoak = $true }
    else { $options.RemovalScenario = $Scenario }
}
./eng/verify-edition-coexistence.ps1 @options
if ((Get-FileHash $msi.FullName).Hash -cne $env:ARM_HASH) { throw 'Changed MSI after installation.' }
