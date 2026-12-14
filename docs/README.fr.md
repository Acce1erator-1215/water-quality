# Water Quality pour World of Warships

[繁體中文](../README.md) · [English](README.en.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · **Français** · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

Comparez les deux équipes, revenez sur une bataille à partir de son replay ou consultez les résultats récents d’un joueur. Aucun autre logiciel d’analyse de replays n’est nécessaire.

⬇　**[Télécharger pour Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[Guide illustré](manual/fr-fr.md)**

![Équipes](manual/images/fr-fr-teams.png)

[Installer et choisir la langue](manual/fr-fr.md#install)　 · 　[Évaluer ses adversaires dès le début](manual/fr-fr.md#teams)　 · 　[Retrouver une bataille](manual/fr-fr.md#history)　 · 　[Lire le tableau](manual/fr-fr.md#report)　 · 　[Consulter un profil](manual/fr-fr.md#stats)

---

## Premiers pas

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> Ce fichier contient déjà .NET. Faites un clic droit et choisissez « Extraire tout ».

1. Extrayez tout le contenu de l’archive, puis lancez `水質檢測器.exe`.
2. Dans **Paramètres → Général**, sélectionnez le dossier contenant `WorldOfWarships.exe`, le serveur et la langue de l’interface. La langue des noms de navires se règle séparément.
3. Dans **Historique**, sélectionnez une bataille pour afficher les deux équipes ou exporter un fichier CSV. Si seule la liste des participants est disponible, la recherche se poursuit en arrière-plan. Sa progression apparaît en bas de la fenêtre et reprend au prochain lancement.

**Karma**　Le chiffre près du pseudo indique le karma, qui reflète les compliments et signalements. Un tiret indique une donnée manquante. Dans l’historique, le karma actuel apparaît en turquoise.

**Paramètres → Général**　Lancer Water Quality avec World of Warships

Détecte le jeu en arrière-plan après votre connexion à Windows, même lorsque cette fenêtre est fermée.

---

## Lire les résultats

Dans **Stats du joueur**, passez de la période récente aux statistiques globales. BXP désigne l’EXP. de base. La mention 35/43 à côté du PR signifie que le calcul porte sur 35 des 43 batailles. Un tiret indique une valeur invérifiable. Une nouvelle recherche affiche les statistiques publiques au moment de la consultation.

## Historique partagé et données locales

L’enregistrement automatique est activé par défaut. Lors d’une mise à niveau depuis la version 2.4.27 ou antérieure, il est réactivé une seule fois, même si vous l’aviez désactivé. Vous pouvez le désactiver dans **Paramètres → Général** et continuer à lancer des recherches manuelles.

Pour relever chaque jour les statistiques publiques via Vortex, le service reçoit uniquement le serveur et l’identifiant de compte de chaque joueur des deux équipes. Aucun nom, camp, identifiant de bataille, message ni replay n’est envoyé. Les données sont conservées environ 31 jours après la dernière consultation ou inscription et supprimées dès que le profil est confirmé privé. La première recherche dépend de l’historique déjà disponible. Le cache, l’historique et les journaux abrégés restent dans les données locales de Windows. Toute base PotatoAlert existante est ouverte en lecture seule.

## Mises à jour

Une vérification a lieu au démarrage puis toutes les heures, avec un seul rappel par version et par session. Si vous activez l’installation automatique dans **Mises à jour et aide**, le décompte de 60 secondes se met en pause quand vous revenez au jeu. Le téléchargement peut reprendre après une interruption. La taille et le SHA-256 sont vérifiés avant installation et redémarrage.

<details>
<summary><strong>Compilation et tests</strong></summary>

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

</details>
