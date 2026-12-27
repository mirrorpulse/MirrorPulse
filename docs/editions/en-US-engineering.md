# Engineering guide · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Build your first custom edition](en-US.md) · [Sample.props](Sample.props)

Treat the profile as trusted build code. Review it before import. Keep identity, provider GUID, publisher and alias stable. Set a higher four-part package version for upgrades. Use separate output folders per edition and architecture. Build both targets by changing the runtime in the first-build commands. Verify a signed package on the corresponding architecture before distribution.

`Directory.Build.props` → `src/MirrorPulse.App/MirrorPulse.EditionPackaging.targets` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

For direct navigation, set the direct flag to true and insert this item group before the closing Project tag. Use an absolute path to a verified package and keep its signature alongside it. Switch back to false before adding a second Adapter. The single-root rule applies per package. Multiple deployments remain independent.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSIX

For a local installation exercise run the following from the repository root in an elevated PowerShell 7 on a disposable ARM64 machine only. Install GitHub CLI and sign in for public release downloads. Review the scripts before granting certificate trust. Use a clean checkout without user data. This exercises the checked-in profile. For a separate branded deliverable use your own signing identity, certificate store and reviewed profile.

```powershell
Set-Location C:\MP
$ErrorActionPreference = 'Stop'
gh auth status
if ($LASTEXITCODE) { throw 'GitHub CLI' }
./eng/restore-adapter-sdk.ps1
./eng/resolve-official-adapter-releases.ps1
$id = 'com.mirrorpulse.adapter.local'
$dir = 'artifacts/edition-local'
./eng/aggregate-official-adapters.ps1 -ReleaseLockPath artifacts/official-adapter-releases.json -OutputDirectory $dir -AdapterIds $id
$entries = @(Get-Content "$dir/official-adapters.manifest.json" -Raw | ConvertFrom-Json | Where-Object adapterId -CEQ $id)
if ($entries.Count -ne 1) { throw 'Local' }
$package = Join-Path "$dir/$id" $entries[0].package
./eng/verify-edition-coexistence.ps1 -ExpectedArchitecture Arm64 -EvidencePath artifacts/edition-coexistence.json -DirectLocalPackagePath $package -DirectLocalPackageSha256 $entries[0].packageSha256
$result = Get-Content artifacts/edition-coexistence.json -Raw | ConvertFrom-Json
if (!$result.verified -or !$result.cleanedUp -or !$result.standardStillRunningAfterCustomUninstall) { throw 'Lifecycle' }
$result.directLocal.upgrade
$result.standardUpgrade
```

Inspect the generated manifest, alias, assets and package hash. Test startup, saved settings and credential separation. Never copy a catalog across editions. If an upgrade fails keep user data, preserve the installed identity and ship a corrected higher version. Restore the isolated test snapshot to roll back the exercise.

[CLI](../cli.md) · [Windows](../windows-support.md)
