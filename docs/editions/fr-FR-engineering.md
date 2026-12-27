# Guide technique · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Créer sa première édition personnalisée](fr-FR.md) · [Sample.props](Sample.props)

Le profil contient des instructions de compilation. Vérifiez-le avant importation. Gardez l’identité, le GUID, l’éditeur et l’alias stables. Augmentez la version à quatre composantes pour chaque mise à jour. Séparez les sorties par édition et architecture. Adaptez le runtime des commandes initiales pour compiler les deux cibles. Vérifiez chaque paquet signé sur son architecture.

`Directory.Build.props` → `src/MirrorPulse.App/MirrorPulse.EditionPackaging.targets` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

Pour la navigation directe, activez true et insérez ce groupe avant la balise fermante Project. Indiquez le chemin absolu d’un paquet vérifié et gardez sa signature à côté. Revenez à false avant d’ajouter un second Adapter. Chaque paquet déclare une racine et peut avoir plusieurs déploiements indépendants.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSIX

Pour l’essai local, ouvrez PowerShell 7 en administrateur à la racine du dépôt sur une machine ARM64 jetable. Installez GitHub CLI et connectez-vous pour les téléchargements publics. Examinez les scripts avant d’approuver le certificat. Utilisez une copie vierge sans données personnelles. Cet essai utilise le profil du dépôt. Pour votre marque, utilisez votre identité, votre magasin de certificats et un profil vérifié.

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
