# Water Quality · Guide illustré

[English](en-us.md) · [繁體中文](zh-tw.md) · [简体中文](zh-cn.md) · [日本語](ja-jp.md) · [한국어](ko-kr.md) · [Русский](ru-ru.md) · [Deutsch](de-de.md) · [Français](fr-fr.md) · [Português](pt-br.md) · [Español](es-es.md)

**[← Water Quality pour World of Warships](../README.fr.md)**　·　⬇ [water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

[Installer et choisir la langue](#install) | [Évaluer ses adversaires dès le début](#teams) | [Paramètres → Général](#settings)
:--- | :--- | :---
[Retrouver une bataille](#history) | [Relire le chat](#chat) | [Lire le tableau](#report)
[Consulter un profil](#stats) | [Retrouver un joueur croisé en bataille](#tracker) | [Partage des données et mises à jour](#data)

> Suivez une bataille depuis la composition des équipes jusqu’au tableau des résultats. Les comptes et les chiffres des captures sont fictifs.

<a name="install"></a>

## 01　Installer et choisir la langue

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. Ce fichier contient déjà .NET. Faites un clic droit et choisissez « Extraire tout ».
2. Décompressez toute l’archive Windows x64 et lancez 水質檢測器.exe. Dans Paramètres → Général, choisissez le dossier contenant WorldOfWarships.exe et vérifiez le serveur.
3. Pour garder l’interface en français et les noms de navires en anglais, choisissez English dans la seconde liste. Avec les noms abrégés, Vittorio Veneto devient V. Veneto. Vérifiez l’aperçu et cliquez sur Enregistrer.

![Installer et choisir la langue](images/fr-fr-settings.png)

<a name="teams"></a>

## 02　Évaluer ses adversaires dès le début

Au chargement de la bataille, ouvrez « Équipes ». Les alliés sont à gauche, les adversaires à droite. Comparez les navires de même type et de même rang. La couleur de la ligne indique le PR global. Vérifiez ensuite l’expérience du joueur sur ce navire. Cliquez sur l’image pour l’agrandir.

![Équipes](images/fr-fr-teams.png)

> Captain_P affiche 59,5 % de victoires au total, contre 52,2 % en 207 batailles à bord du Yamato. Tenez compte du nombre de batailles. Un tiret indique une donnée indisponible.

![Adversaires · Captain_P](images/fr-fr-enemy.png)

### Équipes · Karma

Le chiffre près du pseudo indique le karma, qui reflète les compliments et signalements. Un tiret indique une donnée manquante. Dans l’historique, le karma actuel apparaît en turquoise.

<details>
<summary>Équipes · Karma</summary>

![Équipes · Karma](../gallery/fr-fr-karma.png)

</details>

### Comparer les équipes

Dans Équipes, comparez les statistiques du compte et celles du navire joué. La couleur de chaque ligne correspond au PR global. La barre latérale donne accès à la comparaison par type de navire et au chat.

![Comparer les équipes](../gallery/fr-fr-compare.png)

<a name="settings"></a>

## 03　Paramètres → Général

**Lancer Water Quality avec World of Warships**

Détecte le jeu en arrière-plan après votre connexion à Windows, même lorsque cette fenêtre est fermée.

![Lancer Water Quality avec World of Warships](../gallery/fr-fr-start.png)

**Apparence**　Réglez séparément la taille des noms et des statistiques.

<details>
<summary>Apparence</summary>

![Apparence](../gallery/fr-fr-appearance.png)

</details>

**Arrière-plan**　Choisissez une image et réglez la transparence.

**Mises à jour et aide**　Téléchargez et installez automatiquement les mises à jour

<a name="history"></a>

## 04　Retrouver une bataille

Dans Historique, sélectionnez votre compte et cherchez une date, une carte ou un navire. Dépliez la journée et sélectionnez North. « Afficher sur l’écran principal » ouvre les équipes. « Résultats » affiche le bilan de la bataille. Vous pouvez exporter cette bataille ou la liste filtrée au format CSV.

![Retrouver une bataille](images/fr-fr-history.png)

<details>
<summary>Historique · North</summary>

![Historique · North](../gallery/fr-fr-filter.png)

</details>

<a name="chat"></a>

## 05　Relire le chat

Ouvrez « Chat de bataille » et choisissez le replay. À 00:22, Captain_B écrit à son équipe. À 00:26, Captain_A répond uniquement à sa division. Le temps écoulé part du début du replay. Seuls les messages reçus par le joueur qui a enregistré la partie sont visibles.

![Chat de bataille](images/fr-fr-chat.png)

<a name="report"></a>

## 06　Lire le tableau

À bord du Yamato, Captain_A a infligé 123 456 dégâts, coulé deux navires et abattu quatre avions pour 1 840 points d’EXP de base (BXP). Le PR de 2 090 compare cette bataille aux valeurs de référence du navire. Le MC estime la contribution à partir des résultats disponibles.

![Lire le tableau](images/fr-fr-report.png)

> Un tiret signale une donnée manquante. Un zéro est une valeur connue. Pour revoir la bataille dans le jeu, vérifiez que le fichier .wowsreplay d’origine est disponible et compatible avec votre client.

<details>
<summary>Résultats · Colonnes détaillées</summary>

![Résultats · Colonnes détaillées](../gallery/fr-fr-score.png)

</details>

<a name="stats"></a>

## 07　Consulter un profil

Stats du joueur s’ouvre sur Période récente. Sélectionnez votre compte ou saisissez le pseudo exact du joueur, choisissez son serveur et cliquez sur Rechercher. Vérifiez le pseudo affiché, changez la période ou passez à Statistiques globales.

![Consulter un profil](images/fr-fr-recent.png)

> Ici, le joueur a gagné deux batailles sur trois en sept jours, avec 103 456 dégâts en moyenne. La mention 35/43 indique que le PR prend en compte 35 batailles sur 43. Les profils privés, les relevés manquants et les replays incomplets limitent les calculs.

<a name="tracker"></a>

## 08　Retrouver un joueur croisé en bataille

Joueurs suivis compte les alliés et adversaires une seule fois par bataille, en vous excluant. Choisissez la période, cherchez le pseudo, sélectionnez la ligne et cliquez sur Suivre. Un filtre permet de ne garder que les joueurs étoilés. Ici, Captain_B a été croisé sept fois.

![Retrouver un joueur croisé en bataille](images/fr-fr-tracker.png)

<a name="data"></a>

## 09　Partage des données et mises à jour

Par défaut, le serveur et les identifiants de compte des deux équipes sont transmis pour relever les statistiques publiques chaque jour. Désactivez cette option dans Paramètres → Général si vous préférez les recherches manuelles. Si une bataille manque, effacez les filtres et vérifiez le compte, le dossier du jeu et les replays.

 - Paramètres → Mises à jour et aide → Vérifier les mises à jour
 - Paramètres → Mises à jour et aide → Guide illustré
