# Build your first custom edition

[English](en-US.md) · [中文](zh-CN.md) · [Français](fr-FR.md) · [Español](es-ES.md) · [Русский](ru-RU.md) · [العربية](ar-SA.md)

Use a disposable Windows 11 24H2 or newer ARM64 test machine with a clean account. Take a VM snapshot. Never run the installation exercise on a computer with personal sync roots. The sample is a test identity. Do not distribute it.

## 1 · Git + PowerShell 7

Install Git for Windows and PowerShell 7. Open PowerShell 7 from Start. Run each block in order. Stop on the first error. Choose another empty short path if the folder already exists. The final line prints the exact .NET SDK version to install.

```powershell
git --version
git clone --branch develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
if ($LASTEXITCODE) { throw 'git clone' }
Set-Location C:\MP
(Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
```

## 2 · .NET SDK + MSI

Install the indicated ARM64 .NET SDK and Windows SDK. Reopen PowerShell 7. Review and accept the license before running the build. [WiX 7](https://docs.firegiant.com/wix/osmf/) · `-AcceptWix7`

```powershell
Set-Location C:\MP
$ErrorActionPreference = 'Stop'
if ((dotnet --version) -ne (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version) { throw 'SDK' }
New-Item -ItemType Directory -Path artifacts\brand
Copy-Item docs\editions\Sample.props artifacts\brand\Sample.props
Copy-Item src\MirrorPulse.App\Assets artifacts\brand\EditionAssets -Recurse
notepad.exe artifacts\brand\Sample.props
```

## 3 · [Sample.props](Sample.props)

In Explorer choose View → Show → File name extensions. Open the file below in Notepad. Keep the .props extension. Each row names one XML element. Replace only the text between its tags. First use the sample unchanged. The comparison shows the standard setting and the value in the sample.

`C:\MP\artifacts\brand\Sample.props`

| XML | MirrorPulse | Sample Drive |
|---|---|---|
| Internal ID · `MirrorPulseEditionId` | `standard` | `sample-drive` |
| Window name · `MirrorPulseEditionName` | `MirrorPulse` | `Sample Drive` |
| Command without .exe · `MirrorPulseEditionCommand` | `mp` | `sample-drive` |
| Explorer provider · `MirrorPulseEditionProviderId` | `d194eacd-c38c-49df-a238-49871f9c8d1b` | `7e2494ee-f27a-44cd-a564-15dc2eee476e` |
| Publisher label · `MirrorPulseEditionPublisherName` | `MirrorPulse Team` | `MirrorPulse Team` |
| Artwork folder · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Direct navigation · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Bundled Adapter · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

Use a unique ID and command starting with a lowercase letter, with lowercase letters, digits and single internal hyphens (48 characters maximum). Generate the provider GUID once. Keep these three values stable. Set your publisher and replace the icon. `[guid]::NewGuid()` · `EditionAssets\AppIcon.ico` · ⛔ `standard` / `mp`

## 4 · Build without installing

```powershell
$profilePath = (Resolve-Path .\artifacts\brand\Sample.props).Path
$rid = 'win-arm64'
$output = Join-Path $PWD "artifacts\brand\$rid"
$brand = @("-p:MirrorPulseEditionProfile=$profilePath", "-p:ArtifactsPath=$output")
pwsh ./eng/restore-adapter-sdk.ps1
if ($LASTEXITCODE) { throw 'SDK restore' }
dotnet restore MirrorPulse.sln --locked-mode @brand
if ($LASTEXITCODE) { throw 'restore' }
$msi = ./eng/build-msi.ps1 -Architecture $rid.Substring(4) -Destination "$output/installer" -Version 1.0.1 -BuildProperties $brand -AcceptWix7
if (!(Test-Path $msi.FullName)) { throw 'MSI' }
"OK $($msi.FullName)"
```

The final line must report success. The output stays in the brand folder. If restore fails, check network access and the SDK version. If a logo is missing, restore the complete asset folder. For an identity error, restore the profile and change one field at a time. Keep all signature and lock checks enabled.

## 5 · Try both editions

Use a clean hosted Windows ARM64 runner in a trusted copy with Actions enabled. Open Actions → Installed edition coexistence → Run workflow. Select your reviewed branch. Run once with only signed direct Local enabled and again with only standard first use enabled. Leave unrelated switches off. Each run builds its own copy of the checked-in sample. Local edits are excluded. The direct run adds one signed Local package and switches direct navigation on.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

Check separate commands, icons and folders. Both flags must be true. Compare versions after the direct upgrade. Inspect the phase on failure.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

In the installed app open Quick start, choose Local and enter a disposable source outside both sync folders. Save a unique label and open it in Explorer. Even direct mode keeps a label subfolder. To remove an edition, finish sync, prepare to uninstall in Settings and check local files. Remove only that edition in Windows Settings → Apps → Installed apps. Check the other alias and open its test file again. Restore the VM snapshot if cleanup fails.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Engineering guide](en-US-engineering.md) · [CLI](../cli.md)

## Updates and privacy

Keep the sample offline for updates. For your own edition, add the following line inside `PropertyGroup` in your profile and replace `owner/repository` with your own public GitHub repository. Omit the line to disable checks. Never point it at the standard edition.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`
