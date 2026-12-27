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

## 2 · .NET SDK + MSIX

Install that Windows ARM64 SDK, the Windows SDK with MSIX packaging tools and the Windows application development workload in Visual Studio Installer. Reopen PowerShell 7. Confirm the SDK numbers match before continuing. The next commands create your working copy and copy the complete image set.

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
| MSIX identity · `MirrorPulseEditionPackageName` | `0B72358D-6DC9-479D-8C28-F0232B42A0B3` | `MirrorPulse.SampleDrive` |
| Certificate subject · `MirrorPulseEditionPublisher` | `CN=AppPublisher` | `CN=AppPublisher` |
| Publisher label · `MirrorPulseEditionPublisherName` | `AppPublisher` | `MirrorPulse Team` |
| Artwork folder · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Direct navigation · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Package version · `MirrorPulseEditionPackageVersion` | `1.0.0.0` | `1.0.0.0 → 1.0.1.0` |
| Bundled Adapter · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

For your own brand choose new IDs, a unique command and your own publisher. Generate the provider ID once with `[guid]::NewGuid()` and keep it for upgrades. The sample uses the test publisher. Copy your artwork over the nine files, keeping names, formats and sizes. Keep a backup of the original profile.  Start the ID with a lowercase letter. Use lowercase letters and digits separated into groups by single hyphens, up to 48 characters. Reserve `standard` and `mp`. For the package name use 3–50 ASCII letters, digits, periods or hyphens. Match Publisher exactly to the certificate subject. The last two rows are optional overrides. Put the version in PropertyGroup and the Adapter in ItemGroup as in the engineering guide. A second package requires normal navigation. Scroll down to save the form.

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
dotnet build src/MirrorPulse.App/MirrorPulse.App.csproj -c Release -r $rid --no-restore @brand
if ($LASTEXITCODE) { throw 'build' }
"OK $output"
```

The final line must report success. The output stays in the brand folder. If restore fails, check network access and the SDK version. If a logo is missing, restore the complete asset folder. For an identity error, restore the profile and change one field at a time. Keep all signature and lock checks enabled.

## 5 · Try both editions

Use a clean hosted Windows ARM64 runner in a trusted copy with Actions enabled. Open Actions → Installed edition coexistence → Run workflow. Select your reviewed branch. Run once with only signed direct Local enabled and again with only standard first use enabled. Leave unrelated switches off. Each run builds its own copy of the checked-in sample. Local edits are excluded. The direct run adds one signed Local package and switches direct navigation on.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

The runner creates a temporary code-signing certificate for CN=AppPublisher, trusts it on that machine, builds and installs both MSIX packages and checks separate aliases, icons and sync roots. The direct run upgrades the editions, removes and reinstalls the standard edition and checks the custom deployment throughout. Cleanup removes the test packages and temporary certificate. Download the artifact below. Confirm both flags are true and compare the upgrade versions. If a step fails, read the phase, fix the cause and use a fresh runner.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

In the installed app open Quick start, choose Local and enter a disposable source outside both sync folders. Save a unique label and open it in Explorer. Even direct mode keeps a label subfolder. To remove an edition, finish sync, prepare to uninstall in Settings and check local files. Remove only that edition in Windows Settings → Apps → Installed apps. Check the other alias and open its test file again. Restore the VM snapshot if cleanup fails.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Engineering guide](en-US-engineering.md) · [CLI](../cli.md)
