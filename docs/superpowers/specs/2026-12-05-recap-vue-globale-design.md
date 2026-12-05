# Récap du jour — Vue globale (design court)

## Pourquoi
Demande d'un joueur relayée par Stacy (05/12/2026) : savoir **quel personnage jouer en premier pour ne pas gaspiller l'énergie Od**. Le personnage qui a le plus d'énergie et le moins de choses faites doit apparaître en premier. Pas d'estimation en minutes.

## Ce qui est construit
- Le Récap s'ouvre comme aujourd'hui sur un personnage. En haut de la liste de gauche, une entrée **« Vue globale »** (au-dessus des personnages) ouvre le tableau à droite.
- **Ligne du haut** : « ★ À jouer d'abord : <perso> (énergie X / Y, N choses à faire) ».
- **Tableau**, une ligne par personnage connu :
  icône de classe + nom (couleur de classe) · énergie Od de base (barre + X / plafond, plafond abonnement compris) · énergie rechargée (chiffre) · Shugo · Cauchemar · Invasion · Éveil · Donjon · Tâches (faites / 5) · total « à faire ».
- Les chiffres sont **ceux restants**, calculés comme dans les cartes actuelles (Aion2Tickets.Expected, « ~ » quand c'est estimé, « — » quand le contenu est verrouillé par le niveau ou inconnu).
- **Tri** par 3 boutons : **Priorité** (par défaut : part de l'énergie de base sur son plafond, décroissante ; à égalité, total à faire décroissant), **Énergie** (énergie de base décroissante), **À faire** (total décroissant).
- **Clic sur une ligne** = ouvre la fiche du personnage (vue actuelle).
- Style : celui du Récap 1.1.113 (carte à liseré, couleurs du thème).

## Total « à faire »
Somme des entrées restantes : Shugo + Cauchemar + Invasion + Éveil + Donjon + tâches non faites (5 − faites). Les achats à cocher à la main et le temps d'Abysse n'y entrent pas.

## Approches considérées
- **A. Tableau trié (retenue par Stacy)** : tout visible, tri d'un clic.
- B. Une carte par perso : plus joli, mais on ne voit pas quoi faire sans ouvrir.
- C. Simple classement « à jouer en premier » : trop peu de détail.

## Hors champ
- Durées en minutes. Personnages jamais vus par le meter. Nouvelles lectures réseau (on n'utilise que ce que le Récap lit déjà).

## Laissé au constructeur
Largeurs de colonnes, texte des en-têtes (FR/EN/DE… dans ui_strings.json), rendu vérifié avec `recap-shot` (à étendre pour la vue globale). Pas de publication avant que Stacy le demande.
