# Créer sa première édition personnalisée

[English](en-US.md) · [中文](zh-CN.md) · [Français](fr-FR.md) · [Español](es-ES.md) · [Русский](ru-RU.md) · [العربية](ar-SA.md)

Utilisez une machine ARM64 jetable sous Windows 11 24H2 ou ultérieur et un compte vierge. Prenez un instantané de la machine virtuelle. Évitez tout poste avec des dossiers personnels synchronisés. L’identité fournie est réservée aux essais. Ne la distribuez pas.

## 1 · Git + PowerShell 7

Installez Git for Windows et PowerShell 7. Ouvrez PowerShell 7 depuis Démarrer. Exécutez les blocs dans l’ordre et arrêtez-vous dès la première erreur. Si le dossier existe, choisissez un autre chemin court et vide. La dernière ligne indique la version exacte du SDK .NET.

```powershell
git --version
git clone --branch develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
if ($LASTEXITCODE) { throw 'git clone' }
Set-Location C:\MP
(Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
```

## 2 · .NET SDK + MSI

Installez le SDK .NET ARM64 indiqué et le SDK Windows. Rouvrez PowerShell 7. Lisez et acceptez la licence avant la compilation. [WiX 7](https://docs.firegiant.com/wix/osmf/) · `-AcceptWix7`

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

Dans l’Explorateur, activez Affichage → Afficher → Extensions de noms de fichiers. Ouvrez le fichier indiqué dans le Bloc-notes et gardez le suffixe .props. Chaque ligne correspond à un élément XML. Ne modifiez que le texte entre les balises. Gardez l’exemple intact au premier essai. Comparez l’édition standard et l’exemple.

`C:\MP\artifacts\brand\Sample.props`

| XML | MirrorPulse | Sample Drive |
|---|---|---|
| Identifiant interne · `MirrorPulseEditionId` | `standard` | `sample-drive` |
| Nom de fenêtre · `MirrorPulseEditionName` | `MirrorPulse` | `Sample Drive` |
| Commande sans .exe · `MirrorPulseEditionCommand` | `mp` | `sample-drive` |
| Fournisseur de l’Explorateur · `MirrorPulseEditionProviderId` | `d194eacd-c38c-49df-a238-49871f9c8d1b` | `7e2494ee-f27a-44cd-a564-15dc2eee476e` |
| Éditeur affiché · `MirrorPulseEditionPublisherName` | `MirrorPulse Team` | `MirrorPulse Team` |
| Dossier des images · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Navigation directe · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Adapter intégré · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

Choisissez un identifiant et une commande uniques commençant par une minuscule, avec minuscules, chiffres et traits d’union simples internes (48 caractères maximum). Générez le GUID une fois. Conservez les trois valeurs. Indiquez l’éditeur et remplacez l’icône. `[guid]::NewGuid()` · `EditionAssets\AppIcon.ico` · ⛔ `standard` / `mp`

## 4 · Compiler sans installer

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

Vérifiez le succès à la dernière ligne. Les résultats restent dans le dossier de la marque. Si la restauration échoue, vérifiez le réseau et le SDK. Restaurez toutes les images en cas d’icône manquante. En cas d’erreur d’identité, restaurez le profil et changez un champ à la fois. Gardez les contrôles de signature et de verrouillage.

## 5 · Essayer les deux éditions

Utilisez un exécuteur Windows ARM64 hébergé vierge dans un dépôt fiable avec Actions activé. Ouvrez Actions → Installed edition coexistence → Run workflow. Choisissez la branche vérifiée. Lancez une fois avec signed direct Local seul puis avec standard first use seul. Laissez les autres options désactivées. Chaque essai compile le profil du dépôt, sans vos modifications locales. Le premier ajoute un seul paquet Local signé et active la navigation directe.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

Vérifiez les commandes, icônes et dossiers distincts. Les deux indicateurs doivent valoir true. Comparez les versions après la mise à niveau directe. En cas d’échec consultez la phase.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

Dans le démarrage rapide, choisissez Local et un dossier jetable hors des deux racines. Enregistrez un libellé unique et ouvrez le dossier dans l’Explorateur. Même en mode direct le sous-dossier porte ce libellé. Avant de retirer une édition, terminez la synchronisation, préparez la désinstallation dans les paramètres et vérifiez les fichiers locaux. Retirez uniquement cette édition dans Paramètres Windows → Applications → Applications installées. Vérifiez l’autre alias et son fichier. Restaurez l’instantané si le nettoyage échoue.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Guide technique](fr-FR-engineering.md) · [CLI](../cli.md)

## Mises à jour et confidentialité

La vérification est désactivée dans l’exemple. Pour votre édition, ajoutez cette ligne dans `PropertyGroup` et remplacez `owner/repository` par votre dépôt GitHub public. Omettez la ligne pour désactiver la vérification. N’utilisez pas le dépôt standard.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`
