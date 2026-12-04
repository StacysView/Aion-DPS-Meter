# Refonte publique du meter — Lot 1 (retrait du contenu du groupe) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Retirer du meter tout ce qui est propre au groupe de Stacy (taquineries, sons de moments, musiques, thème Monstres, outils perso), sans casser un seul réglage ni le démarrage.

**Architecture:** Suppression pure, en 5 tâches indépendantes, chacune compilée et validée par l'auto-test. Le seul code ajouté : les dates de saison déplacées dans `ThemeManager`, une fonction `MeterSettings.Parse(string json)` testable, et un auto-test `SelfCheckPublic` qui garantit qu'aucun reste du groupe n'est livré.

**Tech Stack:** C# / .NET 10 WPF, auto-test maison (`"Aion DPS.exe" selftest`, classes `Combat/SelfCheck*.cs`, chaque `Run()` renvoie `bool` et est appelé dans `Combat/SelfCheck.cs`).

**Spec:** `docs/superpowers/specs/2026-12-04-meter-refonte-design.md`

## Global Constraints

- Arbre : `C:\dev\Aion-wt-hotfix`, branche `feat/giant-cubes` (1.1.100 non publiée). Ne rien publier : la publication attend « publie la X.Y.Z » de Stacy.
- Claude ne lance JAMAIS le meter en fenêtre ; seul `selftest` (console) est permis. Stacy relance et teste lui-même.
- Build : `dotnet build Client -c Release -v q 2>&1 | grep -E " Erreur| error"` (rien = OK). Si l'exe est verrouillé (meter ouvert), compiler avec `-p:OutputPath=bin/Dev/`.
- Auto-test : `"Client/bin/Release/net10.0-windows/Aion DPS.exe" selftest 2>&1 | tail -1` doit afficher `ALL CHECKS PASSED` **deux fois d'affilée** (un test aléatoire échoue parfois).
- Les assets sont copiés en `PreserveNewest` : un fichier supprimé RESTE dans `bin/`. Avant l'auto-test d'une tâche qui supprime des assets, supprimer `Client/bin/Release/net10.0-windows/assets` puis recompiler.
- Le mot « Monsters » dans `Aion2PetCatalog`, `Aion2PetZones`, `Aion2EntityDirectory` = monstres du jeu : NE PAS toucher.
- `TeaseBanner` RESTE (rappels de boss de terrain). Le récap des morts (`RunDeathsRecap`, `RunDeathsWindow`) RESTE tel quel.
- Les sons d'arrivée de cube des saisons (`assets/sounds/*/cube_*.wav`) RESTENT ; les alertes de raid gardent leur volume (`MomentSoundVolume`, valeur enregistrée conservée).
- Commits : un par tâche, message en français, terminé par `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. Un utilisateur qui avait le thème **Monsters** enregistré démarre en thème par défaut (`ThemeManager.DefaultTheme`), sans plantage → test dans Task 4.
2. Un fichier de réglages contenant les anciennes clés supprimées (`TeaseLowDps`, `MusicVolume`, `LudraAutoRecord`, `MonstersLook`…) se charge sans erreur et garde les autres valeurs (ex. `MomentSoundVolume: 0.3`) → test dans Task 5.
3. Le thème **Auto** bascule toujours en Halloween du 20/10 au 1/11 après la suppression de `LowDpsTease` → test dans Task 1.
4. Les alertes de raid sonnent encore (volume = `MomentSoundVolume`) une fois `MomentSound` supprimé → test dans Task 3.
5. L'installateur ne livre plus aucun son taquin/MVP ni image Pokémon, mais garde les sons de cube → test d'assets dans Task 2 et Task 4 (`SelfCheckPublic`).

---

### Task 1: Dates de saison dans ThemeManager

**Files:**
- Modify: `Client/Ui/ThemeManager.cs:41-46` (ajouter `IsHalloween`, l'utiliser dans `Effective`)
- Modify: `Client/Ui/MainWindow.xaml.cs`, `Client/Ui/MainWindow.xaml` (commentaire l. 1361), `Client/Combat/SelfCheck.cs` : remplacer `LowDpsTease.IsHalloween` par `ThemeManager.IsHalloween`
- Create: `Client/Combat/SelfCheckPublic.cs` ; Modify: `Client/Combat/SelfCheck.cs` (appel `ok &= SelfCheckPublic.Run();`)

**Interfaces:**
- Produces: `public static bool ThemeManager.IsHalloween(DateTime day)` (mêmes dates qu'aujourd'hui : 20/10 → 1/11) ; `SelfCheckPublic.Run()` que les tâches 2 à 5 complètent.

- [ ] **Step 1: Écrire le test** dans `SelfCheckPublic.Run()` (console `[selftest] Version publique :`) :
  - `ThemeManager.IsHalloween(new DateTime(2026,10,20))` vrai, `(2026,11,1)` vrai, `(2026,10,19)` et `(2026,11,2)` faux ;
  - `ThemeManager.Effective("Auto", new DateTime(2026,10,25)) == "Halloween"` (adapter à la signature réelle d'`Effective`).
- [ ] **Step 2: Compiler** : échec attendu (`IsHalloween` absent de `ThemeManager`).
- [ ] **Step 3: Implémenter** `ThemeManager.IsHalloween` et remplacer TOUS les appels à `LowDpsTease.IsHalloween` (grep à zéro en dehors de `LowDpsTease.cs`).
- [ ] **Step 4: Build + selftest ×2** : `ALL CHECKS PASSED`.
- [ ] **Step 5: Commit** « meter public : dates de saison dans ThemeManager ».

### Task 2: Retrait des taquineries et de leurs sons

**Files:**
- Delete: `Client/Combat/LowDpsTease.cs`, `Client/Ui/TeaseSound.cs`, `Client/assets/tease/` (dont `personal.json`), `Client/assets/sounds/taquin/`, `Client/assets/sounds/mvp/`, `Client/assets/sounds/fanfare.mp3`, et dans `assets/sounds/halloween|winter|christmas` tous les `mvp_*` et `taquin_*` (garder `cube_*`)
- Modify: `Client/Ui/MainWindow.xaml.cs` (`CheckLowDpsTease` ~l. 3352 et ce qui ne sert qu'à lui, `_teaseSound`, `PersonalTeases`), `Client/Ui/MeterSettings.cs` (supprimer `TeaseLowDps`, `TeaseSound`), `Client/Ui/SettingsWindow.xaml(.cs)` (les lignes taquineries de la page `NavBanner` ; la section Cubes de cette page RESTE, elle sera déplacée au lot 2), `Client/assets/sounds/README.md` (retirer les sons supprimés), `Client/assets/i18n/ui_strings.json` (clés `Tease.*` et `Settings.Tease.*` qui ne servent plus — garder `Settings.Tease.Test` tant qu'il sert au bouton du cube)
- Modify tests: `Client/Combat/SelfCheck.cs`, `Client/Combat/SelfCheckChristmas.cs` (supprimer les vérifs des taquineries / sons MVP ; garder celles des sons de cube)
- Keep: `Client/Ui/TeaseBanner.cs` (retirer seulement ce qui ne sert qu'aux taquineries)

**Interfaces:**
- Consumes: `ThemeManager.IsHalloween` (Task 1).

- [ ] **Step 1: Test** dans `SelfCheckPublic` : dossier d'install = `AppContext.BaseDirectory` ; aucun de ces chemins n'existe : `assets/tease`, `assets/sounds/taquin`, `assets/sounds/mvp`, `assets/sounds/fanfare.mp3` ; aucun fichier `mvp_*` ni `taquin_*` sous `assets/sounds` ; au moins un `cube_*.wav` dans `assets/sounds/christmas` et `assets/sounds/halloween`.
- [ ] **Step 2: Supprimer `bin/.../assets`, build, selftest** : échec attendu sur ce test.
- [ ] **Step 3: Supprimer** fichiers et code listés ; `grep -rn "LowDpsTease\|TeaseSound\|PersonalTeases\|TeaseLowDps" Client --include=*.cs --include=*.xaml` = 0 hors `obj/`.
- [ ] **Step 4: Supprimer `bin/.../assets`, build + selftest ×2** : `ALL CHECKS PASSED`.
- [ ] **Step 5: Commit** « meter public : retrait des taquineries et des sons MVP ».

### Task 3: Retrait des sons de moments et des musiques

**Files:**
- Delete: `Client/Ui/MomentSound.cs`, `Client/Ui/BackgroundMusic.cs`, `Client/Ui/BattleMusic.cs`, `Client/assets/sounds/moments/`, `Client/assets/sounds/music/`, `Client/assets/sounds/battle/`
- Modify: `Client/Ui/MainWindow.xaml.cs` (début de boss, thème de Ludra, victoire, ouverture de cube, musique de combat, boutons de musique ~l. 2300-2360, `CheckBattleMusic`, `GiveWay`) ; le champ `_momentVolume` devient `_raidVolume`, toujours lu depuis `settings.MomentSoundVolume` et passé à `RaidAlerts.Fire` ; `MainWindow.xaml` (boutons de musique) ; `MeterSettings.cs` (supprimer `BossStartSound`, `CubeOpenSound`, `LudraThemeSound`, `VictorySound`, `BattleMusicSound`, `MusicVolume`, `MusicPaused` ; GARDER `MomentSoundVolume` avec son commentaire mis à jour « volume des alertes de raid ») ; `SettingsWindow.xaml(.cs)` (lignes correspondantes) ; `ui_strings.json` (clés devenues inutiles)
- Si `MomentSound.IsFieldBoss` sert ailleurs que pour les moments : le déplacer dans `Aion2BossCatalog` (même logique).
- Modify tests: `Client/Combat/SelfCheckSkin.cs` (vérifs musique / moments).
- Ce qui ne sert qu'au thème Monstres dans ces blocs (shiny, `level_up`, `hp_warn`) peut rester jusqu'à la Task 4 si le retirer ici oblige à toucher au Pokémon : alors le laisser compiler en stub, la Task 4 le supprime.

**Interfaces:**
- Produces: `MainWindow._raidVolume` (double), seule source du volume des alertes de raid.

- [ ] **Step 1: Test** dans `SelfCheckPublic` : `new MeterSettings().MomentSoundVolume == 0.6` ; aucun de `assets/sounds/moments`, `music`, `battle` n'existe ; `typeof(MeterSettings).GetProperty("BattleMusicSound") == null` et pareil pour `VictorySound`, `MusicVolume`.
- [ ] **Step 2: Supprimer `bin/.../assets`, build, selftest** : échec attendu.
- [ ] **Step 3: Supprimer** code et fichiers ; grep `MomentSound\.\|BackgroundMusic\|BattleMusic` = 0.
- [ ] **Step 4: Build + selftest ×2.**
- [ ] **Step 5: Commit** « meter public : retrait des sons de moments et des musiques ».

### Task 3b: Alertes de raid au milieu de l'écran → barre d'incantation

**Files:**
- Modify: `Client/Ui/RaidAlerts.cs` (retirer l'affichage `ScreenAnnounce.Show` de `Fire` et le paramètre `screen` ; garder `KeyOf` ; la VOIX est supprimée aussi (décision de Stacy 04/12) : retirer `Play`/`Say`, `SpeechSynthesizer`, et les sons `assets/sounds/raid`), `Client/Ui/MainWindow.xaml.cs` (`_raidAlertsScreen`, `ApplyRaidAlerts`, `OnRaidWindup` : ne plus écouter pour l'écran), `Client/Ui/MeterSettings.cs` (supprimer `RaidAlerts`, `RaidAlertsVoice`, `MomentSoundVolume` ; garder `RaidAlertsNewBoss` seulement s'il sert encore à autre chose, sinon le supprimer aussi), `Client/Ui/SettingsWindow.xaml(.cs)` (case `RaidAlertsBox`), `Client/Ui/BossCastBar.cs` (`MechanicKey` : ajouter les skills du nouveau raid 1803770, 1803820, 1803725, 1803860, 1805730, 1805700, 1803776 avec une clé `Combat.Mechanic.*` chacun), `Client/assets/i18n/ui_strings.json` (un libellé FR/EN lisible par mécanique ; la mécanique `dropnear` reçoit un nom provisoire « Mécanique 1 (à renommer) » tant que Stacy n'en a pas choisi un).

**Interfaces:**
- Produces: `BossCastBar.MechanicKey(int skillId)` renvoie une clé pour chacun des 7 skills du nouveau raid.

- [ ] **Step 1: Test** dans `SelfCheckPublic` : `BossCastBar.MechanicKey(id) is not null` pour chacun des 7 ids ci-dessus ; `typeof(MeterSettings).GetProperty("RaidAlerts") == null`.
- [ ] **Step 2: Build, selftest** : échec attendu.
- [ ] **Step 3: Implémenter** ; grep `_raidAlertsScreen\|RaidAlertsBox` = 0.
- [ ] **Step 4: Build + selftest ×2.**
- [ ] **Step 5: Commit** « meter public : alertes de raid via la barre d'incantation ».

### Task 4: Retrait du thème Monstres

**Files:**
- Delete: `Client/Ui/Themes/Monsters.xaml`, `Client/Combat/PokemonTeam.cs`, `Client/Combat/TrainerXp.cs`, `Client/Ui/MainWindow.Pokemon.cs`, `Client/Ui/PokemonUi.cs`, `Client/assets/pokemon/`, `Client/assets/skins/monstres/`, police pixel si elle ne sert qu'au thème Monstres (vérifier `assets/fonts`)
- Modify: `Client/Ui/ThemeManager.cs:19` (retirer `"Monsters"` de `Themes`), `Client/Ui/Skin/SkinPack.cs:96` (retirer `"Monsters" => "monstres"`), `Client/Ui/MainWindow.xaml(.cs)` (shiny, barre d'XP, `_monstersSkinned`, dex des boss, `hp_warn`, `MonstersLook`/`MonstersFont`), `MeterSettings.cs` (supprimer `MonstersXpBar`, `MonstersLook`, `MonstersFont`, `ShinyLastDay`), `SettingsWindow.xaml(.cs)` (entrée `ThemeMonsters`, réglages Moments.Look / Moments.Font), `ui_strings.json`
- Modify: `MeterSettings.Load` : un `Theme` enregistré à `"Monsters"` devient `ThemeManager.DefaultTheme`
- Modify tests: `Client/Combat/SelfCheckSkin.cs`, `SelfCheckThemes` si concerné

**Interfaces:**
- Produces: `internal static MeterSettings MeterSettings.Parse(string json)` — désérialise et applique les migrations (y compris Monsters → défaut) ; `Load()` l'appelle. Utilisée par la Task 5.

- [ ] **Step 1: Test** dans `SelfCheckPublic` : `!ThemeManager.Themes.Contains("Monsters")` ; `MeterSettings.Parse("{\"Theme\":\"Monsters\",\"ThemeAutoMigrated\":true}").Theme == ThemeManager.DefaultTheme` ; `assets/pokemon` et `assets/skins/monstres` n'existent pas ; `assets/skins/hiver` et `assets/skins/noel` existent.
- [ ] **Step 2: Supprimer `bin/.../assets`, build, selftest** : échec attendu.
- [ ] **Step 3: Implémenter** `Parse` (sans écriture disque : les `Save()` de migration restent dans `Load`), supprimer code et fichiers ; grep `Pokemon\|TrainerXp\|_monstersSkinned\|MonstersLook\|\"Monsters\"` = 0 hors catalogues de familiers.
- [ ] **Step 4: Build + selftest ×2.**
- [ ] **Step 5: Commit** « meter public : retrait du thème Monstres ».

### Task 5: Outils perso et réglages morts

**Files:**
- Modify: `MeterSettings.cs` (supprimer `LudraAutoRecord`, `AutoUploadProfile`, `CompactOverlay`), `MainWindow.xaml.cs` (`_ludraAutoRecord` et l'enregistrement auto à Ludra ; `ScheduleOwnProfileUpload` ~l. 4881 et ce qui ne sert qu'à lui), `SettingsWindow.xaml(.cs)` (case LudraAutoRecord, case `CompactOverlay` masquée), tests `SelfCheckLudraRecording` (garder ce qui teste `VoiceMarkers` / la capture de diagnostic, retirer l'enregistrement auto)
- Ne PAS toucher à `VoiceMarkers` (déplacé dans Avancé au lot 2).

- [ ] **Step 1: Test** dans `SelfCheckPublic` : `MeterSettings.Parse` d'un JSON contenant `TeaseLowDps`, `TeaseSound`, `MusicVolume`, `BattleMusicSound`, `LudraAutoRecord`, `MonstersLook`, `AutoUploadProfile`, `CompactOverlay` et `"MomentSoundVolume":0.3, "CubeSoundVolume":0.4, "Theme":"Elyos"` ne lève rien et rend `MomentSoundVolume == 0.3`, `CubeSoundVolume == 0.4`, `Theme == "Elyos"`.
- [ ] **Step 2: Build, selftest** : le test passe peut-être déjà (System.Text.Json ignore les clés inconnues) ; le garder comme garde-fou, et vérifier que `typeof(MeterSettings).GetProperty("LudraAutoRecord") == null` échoue avant la suppression.
- [ ] **Step 3: Supprimer** ; grep `LudraAutoRecord\|AutoUploadProfile\|CompactOverlay` = 0.
- [ ] **Step 4: Supprimer `bin/.../assets`, build + selftest ×2.**
- [ ] **Step 5: Commit** « meter public : retrait des outils perso et réglages morts ».
- [ ] **Step 6: Remise à Stacy** : version de test (sans publier), liste de ce qui a disparu, et ce qu'il doit vérifier en relançant le meter : démarrage, thème, alertes de raid, son du cube, minuteurs.

---

## Lots suivants (esquisse, plan détaillé écrit au début de chaque lot)

- **Lot 2 — Navigation en 13 onglets** : redécouper les pages de `SettingsWindow.xaml` selon le tableau de la spec (Cubes de nouveau visibles, Forge, Avancé avec `VoiceMarkers` et capture de diagnostic, Affichage avec le verrou/transparence commun et « Lancer avec Windows ») ; fenêtre de même taille pour tous les onglets (celle de la page Familiers) ; aucun texte changé.
- **Lot 3 — Textes et volumes** : titre + phrase + infobulle FR/EN pour chaque option (les 6 autres langues reprennent l'anglais) ; volume général appliqué à tous les sons, alertes de raid comprises ; volume par sorte (Raids = `MomentSoundVolume`, PvP = nouveau réglage initialisé à `CubeSoundVolume`, Cubes, Minuteurs = `SoundVolume`) ; « Tester » joue le son du cube ; panneaux verrouillés par défaut, carte et liste « Boutique de familiers » visibles seulement quand utiles (vérifier le comportement existant).
- **Lot 4 — Couleurs des classes** : 9 classes (avec Brawler #9AA8BC), dictionnaire classe → couleur dans `MeterSettings`, « Couleurs d'origine », aperçu en direct + Annuler.
- **Lot 5 — Page « Le meter » du site** (dépôt `C:\dev\aion2-forge`, `src/routes/meter.tsx`), après les captures de Stacy.
