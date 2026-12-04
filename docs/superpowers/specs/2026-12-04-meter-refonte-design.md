# Refonte du meter : version publique et Paramètres « un sujet par onglet »

Date : 04/12/2026. Chantiers 8 et 9 du plan global (`C:\dev\aion2-forge\docs\plan-global.md`).
Arbre de travail : `C:\dev\Aion-wt-hotfix`, à partir de `feat/giant-cubes` (1.1.100, non publiée).

## Intention

Le meter a grandi pour un groupe de 6-7 amis : blagues sur leurs pseudos, thème Pokémon, fanfares, musiques.
Il doit devenir un outil que **n'importe quel joueur** installe et comprend seul.
Stacy : « quelque chose de beaucoup plus user friendly, chaque option a son onglet, plus de détails, moins d'options inutiles, et une explication du meter sur le site ».

Succès = un nouveau joueur ouvre les Paramètres, trouve une option en un coup d'œil (le nom de l'onglet dit où elle est) et comprend ce qu'elle fait sans demander à personne.

## Objectifs

1. **Version publique.** Tout ce qui est propre au groupe disparaît du meter (liste plus bas).
2. **Paramètres réorganisés** dans la fenêtre ACTUELLE (`Client/Ui/SettingsWindow.xaml`, colonne de navigation à gauche déjà présente) : un onglet = un sujet, des onglets courts.
3. **Chaque option** a un titre clair, une phrase d'explication visible sous le titre, et un détail plus long au survol (infobulle).
4. **Moins d'options inutiles** : retirer ou cacher ce qui n'a pas de sens pour un joueur ordinaire.
5. **Couleurs des classes réglables** (demande de Stacy du 04/12 : « tout doit être réglable, y compris les couleurs des classes »).
6. **Page « Le meter » du site** (chantier 9) qui explique le meter et CHAQUE fonction, onglet par onglet, avec les captures de Stacy.

## Non-objectifs

- Aucun changement du décodage des paquets ni des calculs (dégâts, soins, reçus, contrôle PV).
- Pas de nouvelle fenêtre, pas de recherche dans les réglages, pas de cartes façon « store » (approches écartées).
- Pas de variante « groupe » maintenant (peut-être plus tard, à partir de l'historique git).
- Le **récap des morts** n'est pas corrigé ici (voir « Plus tard »).

## Anti-objectifs (échec même si « ça marche »)

- Un réglage existant qui ne fait plus rien, ou qui perd la valeur que l'utilisateur avait choisie.
- Une option déplacée qu'on ne retrouve plus (chaque option gardée doit avoir UN onglet évident).
- Des textes d'explication longs : une phrase sous le titre, le reste au survol.
- Un reste visible du contenu du groupe (phrase, son, image Pokémon, mention Monstres) dans la version publique.
- Le meter qui ne démarre plus (règle : test avec une VRAIE fenêtre avant chaque publication, les 0.9.13-14 plantaient au démarrage).

## Contraintes

- C#/.NET 10 WPF ; textes dans `Client/assets/i18n/ui_strings.json` (8 langues) via `{local:Loc ...}`.
- Les thèmes passent par `ThemeManager` + `Client/Ui/Themes/*.xaml` (DynamicResource) ; l'aperçu en direct des Paramètres et le bouton Annuler doivent continuer de marcher.
- Auto-test : `"Aion DPS.exe" selftest` doit afficher « ALL CHECKS PASSED » deux fois d'affilée (des tests `SelfCheck*` touchent aujourd'hui au Pokémon / aux skins : à adapter).
- Claude ne lance jamais le meter : Stacy ferme, Claude édite et compile, Stacy relance et teste.
- Fenêtres de test (harnais d'aperçu) toujours sur le 2e écran (left ≥ 2000).
- Publication seulement sur « publie la X.Y.Z » de Stacy, avec une note de version FR (`Client/assets/patch-notes/X.Y.Z.md`).
- Travail en petits lots que Stacy teste lui-même entre deux.

## Approches envisagées

1. **Réorganiser la fenêtre actuelle (CHOISIE par Stacy).** Garder `SettingsWindow` et son code, redécouper la navigation de gauche en onglets courts, réécrire les libellés. Peu risqué, chaque lot se teste vite.
2. Nouvelle fenêtre avec recherche et cartes. Plus moderne, mais réécriture longue, plus de risques de casser un réglage.
3. Garder les onglets actuels et seulement nettoyer. Rapide, mais garde le côté fourre-tout.

## Ce qui disparaît (version publique)

Retiré du code ET des fichiers livrés (reste dans l'historique git pour une variante groupe).

| Retiré | Fichiers concernés (repère) | Réglages supprimés |
|---|---|---|
| Bandeau de fin de boss : taquineries, MVP, phrases Halloween | `Combat/LowDpsTease.cs`, `Ui/TeaseBanner.cs` (voir plus bas), `Ui/TeaseSound.cs`, `assets/tease/` (dont `personal.json`) | `TeaseLowDps`, `TeaseSound` |
| Sons de taquinerie et de MVP | `assets/sounds/taquin`, `mvp`, `fanfare.mp3`, les sons taquin/MVP de `halloween`, `winter`, `christmas` | — |
| Tous les sons de « moments » | `Ui/MomentSound.cs`, `assets/sounds/moments` | `BossStartSound`, `CubeOpenSound`, `LudraThemeSound`, `VictorySound`, `MomentSoundVolume` |
| Musiques (fond et combat) | `Ui/BackgroundMusic.cs`, `Ui/BattleMusic.cs`, `assets/sounds/music`, `battle` | `BattleMusicSound`, `MusicVolume`, `MusicPaused` |
| Thème Monstres (Pokémon) : skin, barre d'XP, shiny, équipe, police pixel | `Ui/Themes/Monsters.xaml`, `Combat/PokemonTeam.cs`, `Combat/TrainerXp.cs`, `Ui/MainWindow.Pokemon.cs`, `Ui/PokemonUi.cs`, `assets/pokemon`, la partie Monstres de `Ui/Skin/*` et `assets/skins` | `MonstersXpBar`, `MonstersLook`, `MonstersFont`, `ShinyLastDay` |
| Enregistrement auto à Ludra (outil de Stacy) | recherche `LudraAutoRecord` | `LudraAutoRecord` |

Attention : le mot « Monsters » apparaît aussi dans le catalogue des familiers et des zones (`Aion2PetCatalog`, `Aion2PetZones`, `Aion2EntityDirectory`) au sens « monstres du jeu ». Ceux-là RESTENT.

`TeaseBanner` sert aussi aux messages du milieu d'écran (rappel Shugo, boss de terrain, alertes de raid ?) : si c'est le cas, garder la fenêtre (la renommer en bannière d'annonce si utile) et ne retirer que les taquineries.

Les anciens réglages supprimés restent simplement ignorés à la lecture du fichier de réglages (pas d'erreur au démarrage). Un utilisateur qui avait le thème « Monsters » repasse au thème par défaut.

Restent : thèmes Auto, Sombre, Minuit, Élyséen, Asmodien, Halloween, Hiver, Noël ; sons utiles (cube caché, voix et alertes de raid, rappel Shugo s'il a un son) ; récap des morts.

## Les onglets (colonne de gauche)

Ordre et contenu. Chaque option : titre, phrase visible, détail au survol. Les textes définitifs sont rédigés en FR par Claude puis relus par Stacy.

| Onglet | Options (réglage actuel) |
|---|---|
| **Apparence** | Thème (`Theme`, Auto + 7 thèmes) ; Taille du texte (`FontSize`) ; Langue (`Language`) ; Taille de l'overlay (`OverlayScale`) ; Transparence (`OverlayOpacity`) ; **Couleurs des classes** (nouveau, voir plus bas) |
| **Affichage** | Toujours au premier plan au démarrage (`AlwaysOnTopOnStartup`) ; Masquer quand le jeu n'est pas lancé (`HideWithoutGame`) ; Masquer quand le jeu n'est pas devant (`HideWhenGameNotInFront`) ; Masquer pendant les menus du jeu (`HideDuringMenus`) ; Barres de part du total (`ShowShareBars`) ; Barre de raccourcis (`ShortcutBar`) ; Vue par défaut Tous / Groupe / Raid (`ViewScope`) |
| **Combats** | Remise à zéro auto + délai (`AutoReset`, `AutoResetSeconds`) ; Vie du boss (`ShowBossHp`) ; Dégâts reçus (`ShowDamageTaken`) ; Fenêtres séparées soins / reçus (`HealWindow`, `TakenWindow`) ; Historique des combats + durée de conservation (`RecordFightHistory`, `HistoryRetentionDays`) ; Fenêtre de test sur mannequin (`DummyTestOverlay`) ; Récap des morts (`RunDeathsRecap`) |
| **Minuteurs** | Faille (`ShowRiftTimer`) ; Festival Shugo + rappel (`ShowShugoTimer`, `ShugoReminder`) ; Boss de terrain + rappel (`ShowFieldBossTimer`, `FieldBossReminder`) |
| **Raids** | Alertes de raid (`RaidAlerts`) ; Alertes du nouveau boss (`RaidAlertsNewBoss`) ; Voix des alertes (`RaidAlertsVoice`) ; Marqueurs vocaux (`VoiceMarkers`) ; Barre d'incantation du boss + verrou + transparence (`BossCastBar`, `BossCastBarLocked`, `BossCastBarOpacity`) |
| **PvP** | Mode PvP automatique (`PvpAuto`) ; Alerte ennemi proche (`PvpAlertNear`) ; Alerte « me cible » (`PvpAlertTargeted`) ; Panneau puissance de la cible + verrou (`TargetPower`, `TargetPowerLocked`) |
| **Familiers** | Éclair à chaque âme (`PetFlash`) ; Panneaux par-dessus le jeu (`PetPanels`, `MapPanel`, `MapPetDots`, `PetListPanel`) ; Verrouiller + transparence (`PetPanelsLocked`, `PetPanelsOpacity`) ; tailles (`PetListScale`, `PetMapSize`, `PetMapZoom`) |
| **Cubes** | Son du cube caché + type + volume (`CubeSound`, `CubeSoundKind`, `CubeSoundVolume`) ; Toujours actif (`CubeAlwaysOn`) ; Distance (`CubeDistance`) ; Carte à l'apparition d'un cube (`ShowMapOnCube`) |
| **Sons** | Volume général (`MasterVolume`) + bouton Tester (volumes par sorte dans leurs onglets, voir plus bas) |
| **Forge** | Envoyer mes stats à la Forge (`ForgeUpload`) ; lien vers le site |
| **Raccourcis** | Les 6 raccourcis actuels (`Hotkeys`) |
| **Mises à jour** | Vérifier les mises à jour (`CheckForUpdates`) ; notes de version |
| **Avancé** | Carte réseau (`CaptureAdapterId`) ; Nom du perso (`Aion2CharacterName`) ; Capture de diagnostic ; Npcap |

Réglages internes jamais montrés (positions, tailles de fenêtre, migrations, clés) : inchangés.

**Décisions de Stacy après relecture (04/12/2026) :**
- **Harmonie des tailles** : le traqueur de familiers (grande carte, zones, recherche, épinglés) RESTE dans l'onglet Familiers, et la fenêtre des Paramètres prend la même taille pour TOUS les onglets (taille fixée par la page Familiers), pour un ensemble homogène.
- **Bouton « trois barres » de l'overlay** (menu de raccourcis) : gardé tel quel ; son contenu sera décidé plus tard.
- **Envoi à la Forge** : reste **automatique, activé par défaut** pour tout le monde (les gens ont toutes les données utiles). Côté site : UN seul code, deux déploiements (site public + site du groupe = le même avec deux onglets de groupe en plus). Le meter envoie au site public ; le chantier « deux sites » est côté Forge, hors de cette refonte.
- **Cubes** : les réglages des cubes sont aujourd'hui INTROUVABLES (ils sont sur la page « Fin de boss & sons », dont le bouton de navigation est masqué). L'onglet **Cubes** les rend de nouveau visibles : c'est une correction, à livrer dès le lot 2.
- **Panneaux par-dessus le jeu verrouillés par défaut**, et ils n'apparaissent que quand ils servent (comportement déjà présent, à revoir et vérifier) : la carte seulement quand on farme des familiers ou qu'un cube est proche ; la liste « Boutique de familiers » seulement quand la boutique du jeu est ouverte, et elle se ferme dès qu'on la quitte.

**Volumes (choix de Claude, Stacy n'a pas objecté) :** un volume général (onglet Sons) qui s'applique à TOUS les sons, alertes de raid comprises ; plus un volume par sorte dans son onglet : Raids (`MomentSoundVolume` renommé à l'affichage, garde sa valeur), PvP (aujourd'hui lié à `CubeSoundVolume` : nouveau réglage, initialisé à la valeur du cube), Cubes (`CubeSoundVolume`), Minuteurs / Shugo (`SoundVolume`, garde sa valeur). `MasterVolume` = le volume général. Aucune valeur enregistrée n'est perdue.

**Alertes de raid (décision de Stacy, 04/12/2026, avant le lot 1) :** les textes d'alerte AU MILIEU DE L'ÉCRAN (`RaidAlerts` écran, `RaidAlertsBox`) disparaissent. On garde UNIQUEMENT la barre d'incantation du boss, qui nomme les sorts ; elle doit dire la même chose mais « en plus parlant » : les mécaniques du nouveau raid (bomb roll, no look, chaînes, bombe, flaque, grab…) y reçoivent un nom lisible, comme celles de Ketu (`BossCastBar.MechanicKey`). Le nom « Draupnir » donné à la mécanique `dropnear` (skill 1803770) prête à confusion : à renommer (nom à décider avec Stacy). La VOIX des alertes : en attente de décision de Stacy.

**Corrections après relecture du code (choix de Claude) :**
- `OverlayScale`, `PetListScale`, `PetMapZoom`, `ViewScope`, `DummyTestOverlay` se règlent AILLEURS (poignée d'angle, molette, overlay, fenêtre du mannequin) : ils ne deviennent PAS des contrôles des Paramètres. On les retire du tableau ; l'onglet concerné dit en une phrase où les régler.
- Le verrou et la transparence des panneaux par-dessus le jeu restent UN SEUL réglage commun (familiers, barre d'incantation, puissance de la cible) : il va dans **Affichage** (« Panneaux par-dessus le jeu »), les onglets Raids / PvP / Familiers y renvoient.
- `HistoryRetentionDays` et `HistoryMaxFights` ne font rien (l'historique garde 100 combats en dur) : pas d'option affichée.
- `VoiceMarkers` (mots dits à voix haute → repères dans une capture de diagnostic) : **Avancé**, à côté de la capture de diagnostic.
- **Lancer avec Windows** (`StartWithWindowsBox`, registre) : **Affichage**.
- Npcap dans Avancé = un court texte + lien de téléchargement (nouveau).
- Couleurs : **9 classes** (les 8 + Brawler #9AA8BC) ; le gris des classes inconnues n'est pas réglable.
- `TeaseBanner` RESTE (il sert aux rappels de boss de terrain) ; seules les taquineries partent.
- `ThemeManager.Effective` utilise `LowDpsTease.IsHalloween` : déplacer ce test des dates de saison AVANT de supprimer `LowDpsTease.cs`.
- `AutoUploadProfile` (faux par défaut, sans interface) : retiré avec `ScheduleOwnProfileUpload`. `CompactOverlay` : retiré (jamais lu).
- Le bouton « Tester » du volume joue aujourd'hui le son de fin de boss (supprimé) : il jouera le son du cube.

Si un onglet n'a qu'une option (Sons, Forge), le garder quand même : le nom de l'onglet aide à trouver.

## Couleurs des classes (nouveau)

Dans Apparence : une ligne par classe (8 classes), pastille de couleur cliquable, et un bouton « Couleurs d'origine ». Elles s'appliquent partout où `ClassColors` sert (overlay, détail des sorts, historique). Valeurs d'origine = celles de `Ui/ClassColors.cs` (Gladiateur #46B7E1, Templier #0171E8, Assassin #E05A5A, Rôdeur #49DD32, Sorcier #8C8CF2, Spiritualiste #903DAD, Clerc #F4D03F, Aède #F08CC4). Nouveau réglage : un dictionnaire classe → couleur, vide = couleurs d'origine. L'aperçu en direct et Annuler s'appliquent.

## Options à trancher pendant le lot « inventaire »

À montrer à Stacy, une ligne chacune, avant de les retirer :
- `CompactOverlay` (toujours vrai depuis 0.9.39) et `AutoUploadProfile` (remplacé par `ForgeUpload` ?) : sans doute morts, à retirer s'ils ne servent plus.
- `HistoryMaxFights` : laisser caché.

## Textes

FR et EN écrits pour chaque titre, phrase et infobulle ; les 6 autres langues reprennent l'anglais tant qu'elles ne sont pas traduites (choix de Claude : 8 langues traduites à la main tripleraient le travail, et le public visé est FR/EN). Ton : simple, tutoiement comme le reste du meter en FR, aucune blague du groupe.

## Page « Le meter » du site (chantier 9)

Dans la Forge (`src/routes/meter.tsx`, aujourd'hui 63 lignes surtout sur l'envoi à la Forge) :
1. **C'est quoi le meter** : ce qu'il lit (les paquets du jeu, rien n'est envoyé au jeu), ce qu'il ne fait pas, installation (Npcap, plein écran fenêtré).
2. **L'overlay** : Dégâts / Soins / Reçus, Tous / Groupe / Raid, clic sur un joueur, historique.
3. **Une section par onglet des Paramètres**, mêmes noms et même ordre que dans le meter, avec une capture par onglet (fournies par Stacy).
4. **Questions fréquentes** (noms « Player # », chiffres différents du jeu, etc.).
Ce lot vient APRÈS la refonte du meter, pour que les captures soient les bonnes.

## Découpage en lots (chacun testé par Stacy)

1. **Retrait du contenu du groupe** (tableau plus haut) + auto-tests adaptés.
2. **Nouvelle navigation** : les 13 onglets, options déplacées sans changer les textes.
3. **Textes** : titres, phrases, infobulles FR/EN ; trancher les options douteuses.
4. **Couleurs des classes.**
5. **Page du site.**
Publication : à la fin, sur « publie la X.Y.Z ».

## Plus tard (hors refonte)

- **Récap des morts** : aujourd'hui lié à Ludra (s'ouvre à la chute de Ludra éternel) et ne compte que les morts du boss. Stacy veut TOUTES les morts du donjon, du début à la fin. Lot à part.

## Laissé au builder

- Le style exact des infobulles et de la phrase sous le titre (dans le look actuel des Paramètres).
- Le sélecteur de couleur (contrôle WPF simple ou palette).
- Les icônes des nouveaux onglets (reprendre les icônes existantes quand ça colle).
- La façon d'ignorer proprement les anciens réglages au chargement.
