# Engineering guide · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Build your first custom edition](en-US.md) · [Sample.props](Sample.props)

Review profiles as build code. The provider GUID identifies the MSI upgrade chain. Increment the version and use a fresh output folder per architecture and build. `-Version X.Y.Z`

`Directory.Build.props` → `eng/build-msi.ps1` → `eng/desktop.wxs` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

For direct navigation, set the direct flag to true and insert this item group before the closing Project tag. Use an absolute path to a verified package and keep its signature alongside it. Switch back to false before adding a second Adapter. The single-root rule applies per package. Multiple deployments remain independent.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSI

Run only on a clean disposable ARM64 machine with PowerShell 7 and authenticated GitHub CLI. Review the WiX license before building and installing both per-user MSIs. [WiX 7](https://docs.firegiant.com/wix/osmf/)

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

## Updates and privacy

Keep the sample offline for updates. For your own edition, add the following line inside `PropertyGroup` in your profile and replace `owner/repository` with your own public GitHub repository. Omit the line to disable checks. Never point it at the standard edition.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`

Each numeric field accepts 0–255. Preview numbers run from 1 to 255. Publish the exact asset name under the matching tag. Mark previews as prereleases. Keep the same provider GUID for upgrades.

`v1.0.0-preview.1` → `MirrorPulse.sample-drive-1.0.0-preview.1-arm64.msi`

`v1.0.0` → `MirrorPulse.sample-drive-1.0.0-arm64.msi`

`MSI = major.minor.(patch × 256 + slot)` · `preview.N → N − 1` · `stable → 255`
