# Récap du jour — Vue globale : plan

> Exécution native (Stacy : « vas-y »). Spec : docs/superpowers/specs/2026-12-05-recap-vue-globale-design.md

**But :** un tableau de tous les personnages, trié pour savoir lequel jouer d'abord sans gaspiller l'énergie Od.
**Architecture :** calcul pur dans `Aion2/RecapOverview.cs` (testé par l'auto-test), affichage dans `Ui/RecapWindow.cs` (entrée « Vue globale » + tableau), rendu vérifié par `recap-shot <png> overview`.

## Contraintes
- Mêmes règles de comptage que les cartes (Aion2Tickets.Expected, plafond abonnement, verrou de niveau → null).
- Ne rien publier (commits locaux seulement).

## Tâche 1 : calcul (`Aion2/RecapOverview.cs`, test `Combat/SelfCheckRecapOverview.cs`)
- `public sealed record OverviewRow(string Name, int ClassCode, int Level, int Energy, int EnergyCap, int Charged, int? Shugo, int? Nightmare, int? Invasion, int? Ascension, int? Dungeon, int? MissionsDone, bool Estimated)` avec `int Todo` (somme des restants non null + (5 − MissionsDone ?? 0)) et `double EnergyShare` (Energy / EnergyCap).
- `public enum OverviewSort { Priority, Energy, Todo }`
- `public static OverviewRow For(TicketCharacter c, DateTime now)` ; tickets 1, 4, 8, 80000001, 101 ; missions comme TodayCard (périmé → 0).
- `public static IReadOnlyList<OverviewRow> Sort(IEnumerable<OverviewRow> rows, OverviewSort sort)` — Priority : EnergyShare décroissant puis Todo décroissant puis nom ; Energy : Energy décroissant ; Todo : Todo décroissant (puis nom).
- Test : trois lignes (810/840 todo 9 ; 600/840 todo 12 ; 840/840 todo 0) → Priority = [840, 810, 600] ; Todo = [12, 9, 0] ; Energy = [840, 810, 600] ; un contenu verrouillé donne null et ne compte pas dans Todo.

## Tâche 2 : affichage (`Ui/RecapWindow.cs`, clés ui_strings `Recap.Overview*`)
- Entrée « Vue globale » en tête de la liste ; `_overview` vrai → `RenderOverview()` au lieu de la fiche ; clic sur une ligne → fiche du perso.
- Ligne « ★ À jouer d'abord » = première ligne du tri Priority ; trois boutons de tri ; colonnes du spec.
- `recap-shot <png> overview` pour le rendu. Vérification : image lisible, tri correct.

## Revue
- Personnage sans aucun ticket connu (énergie inconnue) : en bas du tri Priority, « — » partout.
- Un seul personnage : la vue reste utile (ligne du haut + tableau d'une ligne).
- Langue changée fenêtre ouverte : en-têtes relus à chaque rendu.
