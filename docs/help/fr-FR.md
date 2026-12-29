# Prendre en main MirrorPulse

Téléchargez le MSI de votre architecture sur [GitHub Releases](https://github.com/mirrorpulse/MirrorPulse/releases). Installation réservée à votre compte. Au premier lancement choisissez un dossier NTFS local vide distinct des sources.

Installez l’édition adaptée à votre PC Windows 11 et ouvrez-la depuis le menu
Démarrer. Consultez les [versions et architectures prises en charge](../windows-support.md).

1. Ouvrez la prise en main rapide et vérifiez où les fichiers apparaîtront dans
   l’Explorateur de fichiers. Si vous ignorez cette étape, vous pourrez la
   reprendre depuis les paramètres.
2. Pour un premier essai hors connexion, choisissez l’adaptateur de dossiers
   locaux. Utilisez un dossier de test situé en dehors du dossier de synchronisation
   de MirrorPulse. Saisissez le nom affiché dans l’Explorateur, vérifiez la
   configuration et enregistrez-la. Pour WebDAV ou SMB, utilisez les paramètres
   du serveur et les identifiants fournis par votre service de stockage.
3. Attendez la fin de la première analyse. Lorsque le bouton d’ouverture dans
   l’Explorateur est disponible, ouvrez la connexion et lisez un fichier de
   test. Enregistrez une petite modification et vérifiez-la à la source. Si
   la connexion demande votre attention, ouvrez sa configuration depuis
   l’accueil ou la page des adaptateurs.

Cliquez sur l’icône de la zone de notification pour rouvrir la fenêtre. La
synchronisation continue après sa fermeture. Pour arrêter cette édition,
choisissez la commande de sortie et d’arrêt de la synchronisation dans les
paramètres. Le démarrage à l’ouverture de session Windows est facultatif.

Consultez les fichiers et les choix proposés dans le centre de conflits.
Comparez les versions locale et distante avant de décider. Avant de déconnecter
un dossier de synchronisation, ouvrez l’aperçu de la suppression des espaces
réservés dans les paramètres. Gardez les modifications non synchronisées
en place et lisez l’aperçu avant de confirmer.

Choisissez la langue d’affichage dans les paramètres, puis rouvrez l’application.
Dans PowerShell, essayez `mp --language fr-FR --help` ou `mp status`. La
[référence de la ligne de commande](../cli.md) décrit la syntaxe et la récupération.

## Installer un adaptateur signé

Dans **Paramètres → Installer un adaptateur**, sélectionnez le paquet. Les paquets non signés sont refusés. Pour un nouvel éditeur, sélectionnez sa clé publique et vérifiez par un canal indépendant l’identifiant, l’éditeur, la fonction de l’adaptateur et l’empreinte de la clé. Son processus peut accéder aux fichiers et au réseau avec votre compte Windows. Après vérification, accordez votre confiance puis confirmez l’installation séparément.

Vous pouvez révoquer cette confiance dans la liste des éditeurs. Les nouveaux démarrages sont bloqués dans cette édition. Désactivez séparément les déploiements en cours. Après une mise à jour, changez la version de chaque déploiement dans **Adaptateurs** quand vous le souhaitez.

## En cas d’échec du démarrage

Gardez l’application installée et laissez les fichiers en place. Si un autre
programme verrouille `config.json`, fermez-le. Vérifiez que l’application peut
lire et modifier son dossier de données. Si le disque est plein, libérez de
l’espace ailleurs. Cliquez sur **Actualiser** dans la même fenêtre. Si le
problème persiste, communiquez uniquement le code d’erreur et la version de
l’application à l’assistance. Gardez vos paramètres et sauvegardes privés.

## Vérifier la synchronisation en lecture seule

Ouvrez l’application puis PowerShell avec le même compte Windows. Remplacez `mp` par l’alias de votre édition personnalisée. Repérez le libellé dans la liste des racines. Chaque déploiement possède un sous-dossier, même s’il est seul. Gardez les résultats confidentiels.

```powershell
mp --json --no-start host status
$LASTEXITCODE
mp --json --no-start root list
$LASTEXITCODE
mp --json --no-start conflict list
$LASTEXITCODE
```

Lisez le code de sortie après chaque commande. 0 indique une requête réussie. Pour 3, vérifiez le démarrage de l’hôte. Pour 5, renouvelez les identifiants dans le formulaire. Pour 6, vérifiez les droits sur la source. Pour 11, consultez l’opération initiale avant de réessayer. Hors connexion, conservez vos modifications et attendez le retour du réseau pour ouvrir les fichiers en ligne.

Comparez le chemin, le déploiement et les versions. `Retry` relance l’opération initiale. `DeleteLocal` garde une copie de récupération sans modifier le serveur. `DeleteRemote` affecte les autres appareils. Si une action manque, lisez le motif et gardez les deux copies. Ne confirmez jamais une autre révision.

## Mise à jour, migration et désinstallation

Créez une sauvegarde séparée puis mettez à jour la même édition sur place. Vérifiez chaque déploiement après un changement de version de l’Adapter. Si la migration échoue, arrêtez et conservez ensemble la base et ses journaux. Protégez les identifiants et diagnostics. Seuls les services configurés reçoivent les fichiers synchronisés. MirrorPulse n’envoie aucune télémétrie.

Reconnectez les sources, terminez les opérations et fermez les éditeurs. Dans les paramètres, choisissez « Déconnecter la racine de synchronisation ». Vérifiez l’ouverture locale des fichiers avant de retirer cette édition dans les paramètres Windows. Pour une déconnexion temporaire, consultez l’aperçu. Libérer les fichiers en ligne vérifiés retire leurs espaces réservés locaux et conserve la version distante. Ne modifiez rien avant le remontage. En cas d’échec, gardez les deux copies et contactez l’assistance.

[CLI](../cli.md) · [MirrorPulse Issues](https://github.com/mirrorpulse/MirrorPulse/issues)

## Mises à jour et confidentialité

Lorsque l’application fonctionne, elle consulte les versions publiques sur GitHub au plus une fois par période de 24 heures, échecs compris. GitHub reçoit votre adresse IP et une requête identifiant le dépôt et l’application. Aucun nom de fichier, identifiant ou contenu synchronisé n’est envoyé. Désactivez cette option dans À propos ou avec `mp update disable`. Lancez `mp update check` pour vérifier manuellement. La préversion accepte les versions stables et les préversions. Le canal stable accepte uniquement les versions stables. Téléchargez le MSI adapté au processeur depuis la page de la version. Gardez les protections Windows actives. Si le fichier est non signé, vérifiez la source et le SHA-256 publié avant de décider de l’exécuter.

## Réparation, récupération et suppression définitive

Quittez et arrêtez la synchronisation. Rouvrez le même MSI avec le même compte et choisissez Réparer ou adaptez le chemin dans `msiexec /fa "C:\Path\MirrorPulse.msi"`. Après un échec, vérifiez `mp --version` et vos fichiers avant de réessayer. Évitez toute rétrogradation du catalogue.

Si Windows affiche deux versions de la même édition après un échec de mise à jour, ne lancez pas l’ancienne. Sauvegardez vos fichiers. Préparez la désinstallation avec la nouvelle version et vérifiez la déconnexion. Supprimez uniquement l’ancienne entrée, puis réparez la nouvelle version avec son MSI. En cas de doute sur les versions ou d’échec de la déconnexion, arrêtez et contactez l’assistance.

Pour migrer un ancien test MSIX, terminez les transferts, sauvegardez tous les fichiers, même ceux en ligne, déconnectez puis vérifiez les copies avant de désinstaller. Avec le MSI, choisissez un dossier vide et renouvelez les autorisations. Ne copiez jamais une base active. La conversion sur place n’est pas automatique.

Si un déploiement retiré laisse un dossier non vide, conservez le dossier et le disque. Reconnectez la source et comparez une sauvegarde distincte. Ne videz pas le dossier et ne forcez pas le retrait de la racine. S’il reste des espaces réservés ou des modifications en attente, gardez l’application et contactez le support.

La désinstallation conserve les paramètres et les identifiants protégés. Pour un nettoyage définitif, après déconnexion vérifiée et désinstallation, sauvegardez les données privées et sélectionnez explicitement le dossier et la clé du registre de cette seule édition. Vérifiez avant de supprimer. Gardez le dossier synchronisé et la source. En cas de doute, conservez les paramètres.

| Édition | Données | Registre |
|---|---|---|
| `standard` | `%LOCALAPPDATA%\MirrorPulse` | `HKCU\Software\MirrorPulse\Editions\standard` |
| `sample-drive` | `%LOCALAPPDATA%\MirrorPulse.sample-drive` | `HKCU\Software\MirrorPulse\Editions\sample-drive` |
