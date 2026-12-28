# Guide technique · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Créer sa première édition personnalisée](fr-FR.md) · [Sample.props](Sample.props)

Vérifiez le profil comme du code. Le GUID du fournisseur définit la chaîne de mise à niveau MSI. Augmentez la version et utilisez un dossier neuf par compilation et architecture. `-Version X.Y.Z`

`Directory.Build.props` → `eng/build-msi.ps1` → `eng/desktop.wxs` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

Pour la navigation directe, activez true et insérez ce groupe avant la balise fermante Project. Indiquez le chemin absolu d’un paquet vérifié et gardez sa signature à côté. Revenez à false avant d’ajouter un second Adapter. Chaque paquet déclare une racine et peut avoir plusieurs déploiements indépendants.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSI

Utilisez une machine de test ARM64 vierge avec PowerShell 7 et GitHub CLI connecté. Acceptez la licence WiX avant de compiler et installer les deux MSI pour votre compte. [WiX 7](https://docs.firegiant.com/wix/osmf/)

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

Contrôlez le manifeste, l’alias, les images et le condensat du paquet. Vérifiez le démarrage, les réglages et l’isolation des identifiants. Ne copiez jamais un catalogue entre éditions. En cas d’échec, conservez les données et l’identité installée et publiez un correctif de version supérieure. Restaurez l’instantané pour annuler l’essai.

[CLI](../cli.md) · [Windows](../windows-support.md)

## Mises à jour et confidentialité

La vérification est désactivée dans l’exemple. Pour votre édition, ajoutez cette ligne dans `PropertyGroup` et remplacez `owner/repository` par votre dépôt GitHub public. Omettez la ligne pour désactiver la vérification. N’utilisez pas le dépôt standard.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`

Chaque champ numérique va de 0 à 255 et le numéro de préversion de 1 à 255. Respectez le nom du fichier et l’étiquette. Marquez les préversions comme telles. Conservez le GUID du fournisseur lors des mises à niveau.

`v1.0.0-preview.1` → `MirrorPulse.sample-drive-1.0.0-preview.1-arm64.msi`

`v1.0.0` → `MirrorPulse.sample-drive-1.0.0-arm64.msi`

`MSI = major.minor.(patch × 256 + slot)` · `preview.N → N − 1` · `stable → 255`
