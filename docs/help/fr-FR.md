# Prendre en main MirrorPulse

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
