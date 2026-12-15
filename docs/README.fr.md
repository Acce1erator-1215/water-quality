# Water Quality pour World of Warships

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · **Français** · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

Comparez les deux équipes, revenez sur une bataille à partir de son replay ou consultez les résultats récents d’un joueur. Aucun autre logiciel d’analyse de replays n’est nécessaire.

⬇　**[Télécharger pour Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## De la composition des équipes au replay

**Prise en main** | **Batailles et replays** | **Statistiques**
:--- | :--- | :---
[Installer et choisir la langue](#install) | [Équipes](#teams) | [Karma](#karma) · [★ Batailles de clans](#clan-battles)
[Paramètres → Général](#settings) | [Comparer les équipes](#compare) | [Stats du joueur](#stats)
[Apparence](#appearance) | [Historique](#history) | [Statistiques globales](#overall)
[Masquer la barre latérale](#wide) | [Chat de bataille](#chat) | [Joueurs suivis](#tracker)
[Mises à jour](#updates) | [Rapport de bataille](#report) | [Historique partagé et données locales](#data)

> Suivez une bataille depuis la composition des équipes jusqu’au tableau des résultats. Les comptes et les chiffres des captures sont fictifs.

<a name="teams"></a>

## 01　Évaluer ses adversaires dès le début

Au chargement de la bataille, ouvrez « Équipes ». Les alliés sont à gauche, les adversaires à droite. Comparez les navires de même type et de même rang. La couleur de la ligne indique le PR global. Vérifiez ensuite l’expérience du joueur sur ce navire. Cliquez sur l’image pour l’agrandir.

[![Équipes](screenshots/fr-fr/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/teams.png)

> Captain_P affiche 59,5 % de victoires au total, contre 52,2 % en 207 batailles à bord du Yamato. Tenez compte du nombre de batailles. Un tiret indique une donnée indisponible.

<a name="karma"></a>

### Équipes · Karma

Le chiffre près du pseudo indique le karma, qui reflète les compliments et signalements. Un tiret indique une donnée manquante. Dans l’historique, le karma actuel apparaît en turquoise.

<a name="clan-battles"></a>

### ★ Batailles de clans

Une étoile dorée ★ à côté du pseudo indique au moins une bataille de clans lors de la dernière saison indiquée par le serveur ou de la précédente. Les statistiques privées ou indisponibles peuvent aussi expliquer l’absence d’étoile.

Cette option est activée par défaut. Pour masquer les étoiles et arrêter les requêtes, désactivez cette option.

**Paramètres → Apparence → Tableau d'équipe → Afficher ★ pour les participants aux batailles de clans**

La taille de l’étoile dorée suit celle du pseudo. Comparez les deux vues de la même équipe en regardant à gauche de NorthBay, en tête de la liste des alliés.

**Étoiles affichées**

[![Étoiles affichées](screenshots/fr-fr/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/clan-stars-on.png)

**Étoiles masquées**

[![Étoiles masquées](screenshots/fr-fr/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/clan-stars-off.png)

[↑ Sommaire](#guide)

<a name="wide"></a>

### Masquer la barre latérale

Masquez la barre latérale pour élargir les deux tableaux. Cliquez sur ☰ en haut à gauche pour la réafficher.

[![Masquer la barre latérale](screenshots/fr-fr/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/wide.png)

<a name="compare"></a>

### Comparer les équipes

Ouvrez **Comparer les équipes**. Le graphique du haut classe les joueurs par taux de victoire, celui du bas en montre la répartition. À droite, vérifiez combien de profils sont publics avant de comparer les moyennes, les médianes et les types de navires.

[![Comparer les équipes](screenshots/fr-fr/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/compare.png)

[↑ Sommaire](#guide)

<a name="install"></a>

## 02　Installer et choisir la langue

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. Ce fichier contient déjà .NET. Faites un clic droit et choisissez « Extraire tout ».
2. Lancez `水質檢測器.exe`. Dans Paramètres → Général, choisissez le dossier contenant `WorldOfWarships.exe` et vérifiez le serveur.
3. Pour garder l’interface en français et les noms de navires en anglais, choisissez English dans la seconde liste. Avec les noms abrégés, Vittorio Veneto devient V. Veneto. Vérifiez l’aperçu et cliquez sur Enregistrer.

[![Installer et choisir la langue](screenshots/fr-fr/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/settings.png)

[↑ Sommaire](#guide)

<a name="settings"></a>

## 03　Paramètres → Général

**Lancer Water Quality avec World of Warships**

Détecte le jeu en arrière-plan après votre connexion à Windows, même lorsque cette fenêtre est fermée.

[![Lancer Water Quality avec World of Warships](screenshots/fr-fr/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/start.png)

<a name="appearance"></a>

**Apparence**　Réglez séparément la taille des noms et des statistiques.

[![Apparence](screenshots/fr-fr/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/appearance.png)

**Arrière-plan**　Choisissez une image et réglez la transparence.

**Mises à jour et aide**　Téléchargez et installez automatiquement les mises à jour

[↑ Sommaire](#guide)

<a name="history"></a>

## 04　Retrouver une bataille

Dans Historique, sélectionnez votre compte et cherchez une date, une carte ou un navire. Dépliez la journée et sélectionnez North. « Afficher sur l’écran principal » ouvre les équipes. « Résultats » affiche le bilan de la bataille. Vous pouvez exporter cette bataille ou la liste filtrée au format CSV.

[![Retrouver une bataille](screenshots/fr-fr/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/history.png)

Saisissez `North` pour afficher les deux batailles sur cette carte parmi les 12 enregistrées. Cliquez sur × pour effacer le filtre.

[![Historique · North](screenshots/fr-fr/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/filter.png)

Si seule la liste des participants est disponible, la recherche se poursuit en arrière-plan. Sa progression apparaît en bas de la fenêtre et reprend au prochain lancement.

> Si une bataille manque, effacez les filtres et vérifiez le compte, le dossier du jeu et les replays.

[↑ Sommaire](#guide)

<a name="chat"></a>

## 05　Relire le chat

Ouvrez « Chat de bataille » et choisissez le replay. À 00:22, Captain_B écrit à son équipe. À 00:26, Captain_A répond uniquement à sa division. Le temps écoulé part du début du replay. Seuls les messages reçus par le joueur qui a enregistré la partie sont visibles.

[![Chat de bataille](screenshots/fr-fr/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/chat.png)

[↑ Sommaire](#guide)

<a name="report"></a>

## 06　Lire le tableau

À bord du Yamato, Captain_A a infligé 123 456 dégâts, coulé deux navires et abattu quatre avions pour 1 840 points d’EXP de base (BXP). Le PR de 2 090 compare cette bataille aux valeurs de référence du navire. Le MC estime la contribution à partir des résultats disponibles.

[![Résultats · Colonnes détaillées](screenshots/fr-fr/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/score.png)

> Un tiret signale une donnée manquante. Un zéro est une valeur connue. Pour revoir la bataille dans le jeu, vérifiez que le fichier .wowsreplay d’origine est disponible et compatible avec votre client.

[↑ Sommaire](#guide)

<a name="stats"></a>

## 07　Consulter un profil

Stats du joueur s’ouvre sur Période récente. Sélectionnez votre compte ou saisissez le pseudo exact du joueur, choisissez son serveur et cliquez sur Rechercher. Vérifiez le pseudo affiché, changez la période ou passez à Statistiques globales.

[![Consulter un profil](screenshots/fr-fr/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/recent.png)

> Ici, le joueur a gagné deux batailles sur trois en sept jours, avec 103 456 dégâts en moyenne. La mention 35/43 indique que le PR prend en compte 35 batailles sur 43. Les profils privés, les relevés manquants et les replays incomplets limitent les calculs.

### Lire les résultats

BXP désigne l’expérience de base. Un tiret indique une valeur invérifiable. Une nouvelle recherche affiche les statistiques publiques au moment de la consultation.

<a name="overall"></a>

### Statistiques globales

Comparez le nombre de batailles et le taux de victoire en solo et en division. L’anneau indique la répartition par type de navire et les barres, le nombre de batailles par rang.

[![Statistiques globales](screenshots/fr-fr/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/overall.png)

[↑ Sommaire](#guide)

<a name="tracker"></a>

## 08　Retrouver un joueur croisé en bataille

Joueurs suivis compte les alliés et adversaires une seule fois par bataille, en vous excluant. Choisissez la période, cherchez le pseudo, sélectionnez la ligne et cliquez sur Suivre. Un filtre permet de ne garder que les joueurs étoilés. Ici, Captain_B a été croisé sept fois.

[![Retrouver un joueur croisé en bataille](screenshots/fr-fr/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/tracker.png)

[↑ Sommaire](#guide)

<a name="data"></a>

## 09　Historique partagé et données locales

L’enregistrement automatique est activé par défaut. Lors d’une mise à niveau depuis la version 2.4.27 ou antérieure, il est réactivé une seule fois, même si vous l’aviez désactivé. Vous pouvez le désactiver dans **Paramètres → Général** et continuer à lancer des recherches manuelles.

Pour relever chaque jour les statistiques publiques via Vortex, le service reçoit uniquement le serveur et l’identifiant de compte de chaque joueur des deux équipes. Aucun nom, camp, identifiant de bataille, message ni replay n’est envoyé. Les données sont conservées environ 31 jours après la dernière consultation ou inscription et supprimées dès que le profil est confirmé privé. La première recherche dépend de l’historique déjà disponible. Le cache, l’historique et les journaux abrégés restent dans les données locales de Windows. Toute base PotatoAlert existante est ouverte en lecture seule.

[↑ Sommaire](#guide)

<a name="updates"></a>

## Mises à jour

**Paramètres → Mises à jour et aide → Vérifier les mises à jour**

[![Mises à jour](screenshots/fr-fr/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/fr-fr/updates.png)

Une vérification a lieu au démarrage puis toutes les heures, avec un seul rappel par version et par session. Si vous activez l’installation automatique dans **Mises à jour et aide**, le décompte de 60 secondes se met en pause quand vous revenez au jeu. Le téléchargement peut reprendre après une interruption. La taille et le SHA-256 sont vérifiés avant installation et redémarrage.

[↑ Sommaire](#guide) · [Compilation et tests](#build)

<a name="build"></a>

## Compilation et tests

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust décode les replays à la volée. C# prend en charge les scores, l’historique, l’interface et le décodage de secours. La bibliothèque native est fournie. Pour activer WG Public API, définissez `WATER_QUALITY_WG_APP_ID`. Sinon, l’application utilise Vortex.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Adaptez le chemin du jeu et le nombre de rapports attendus (649 ici). Ces commandes mesurent les performances après préchauffage, comparent C# et Rust sans cache, puis vérifient les rapports enregistrés en lecture seule.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

[↑ Sommaire](#guide)
