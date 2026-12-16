# OOTRemakeTrainer

Trainer externe pour **The Legend of Zelda: Ocarina of Time (remake Switch 2)** joué sur PC avec la recompilation native
**[Longshot](https://longshotrecomp.com/)**. Aucun Cheat Engine, aucun mod Longshot, aucun fichier Atmosphère : le trainer lit
et écrit la mémoire du jeu en cours, sans jamais modifier les exécutables de Longshot ni les sauvegardes sur le disque.

## Fonctionnement

- Détection automatique du processus `longshot-game.exe`, de la version de Longshot (`longshot_version.txt`, `longshot_build.json`)
  et du jeu (identifiant de titre et version lus dans le nom du fichier `.nup`).
- Localisation de l'espace mémoire de la Switch émulée et des modules du jeu à partir de leurs en-têtes `MOD0`.
- Les valeurs du jeu sont lues dans le gestionnaire **GameData** du jeu, en résolvant chaque entrée par le
  **hash MurmurHash3 de son nom**, comme le fait le jeu lui-même. Une mise à jour de Longshot ou du jeu qui déplace les données
  ne casse donc pas le trainer. Le pointeur du gestionnaire est validé structurellement, recherché automatiquement s'il a
  bougé, et mis en cache par version.
- Les vrais cœurs de Link sont retrouvés en mémoire par les hash des noms `PlayerStatus.Life` et `PlayerStatus.MaxLife`.
- **Vie illimitée bloque les dégâts à la source** : le trainer repère seul (point d'arrêt matériel de moins d'une seconde,
  résultat mis en cache par version de Longshot) l'instruction du code recompilé qui écrit les cœurs, et la redirige
  **en mémoire uniquement** vers une petite routine qui refuse toute baisse des cœurs de Link. Ennemis, soins et autres
  valeurs ne sont pas touchés ; le code d'origine est rétabli à la désactivation ou à la fermeture du trainer.
  Si l'instruction n'est pas reconnue sur une future version, le trainer repasse à une correction en quelques millisecondes.
- Toute valeur est validée avant écriture. Un cheat dont les données ne se résolvent pas est affiché « incompatible » et n'écrit rien.
- Reconnexion automatique, pause pendant les chargements, préférences et raccourcis sauvegardés, journal de diagnostic,
  mises à jour automatiques signées (ECDSA P-256 + SHA-256, retour arrière automatique en cas d'échec).

## Cheats

| Cheat | État | Preuve |
|---|---|---|
| Vie illimitée | ✅ vérifié en jeu | Rocher de la Forêt Kokiri : 10 coups annulés à la source, vie restée à 12 sans la moindre variation, HUD toujours plein |
| Rubis illimités | ✅ vérifié en jeu | Rubis maintenus à la capacité de la bourse (200), affichés dans le menu |
| Munitions illimitées | ✅ vérifié en jeu | Noix 20, bâtons 10, graines 30, flèches 30, bombes et missiles teigneux 50 après usage |
| Magie illimitée | ✅ vérifié en jeu | Feux de Din à la suite : la jauge reste pleine (vraie jauge dans l'objet du joueur) |
| 100 Skulltulas d'or | ✅ vérifié en jeu | Compteur à 100, affiché dans Collection, récompenses obtenues à la Maison des Skulltulas |
| Temps illimité | ✅ vérifié en jeu | Mini-jeu des cocottes et plongée du Domaine Zora : chrono figé, sans mod Longshot |
| Carottes d'Épona illimitées | ✅ vérifié en jeu | Plaine d'Hyrule : sept accélérations d'affilée, les six carottes restent affichées (compteur du composant « cheval », retrouvé automatiquement) |
| Invisibilité | ✅ vérifié en jeu | Plaine d'Hyrule, Link adulte : les monstres ignorent Link, Navi le suit, murets et âmes de Poe fonctionnent ; les squelettes retournent vite sous terre ; boss, Poes et Nabooru non concernés ; Link enfant : les gardes du château ne le voient plus ; les Gerudos de la forteresse non plus, gardes ou non ; soldats et Gerudos répondent normalement |
| Petites clés illimitées | ✅ vérifié en jeu | Temple de la Forêt : deux portes verrouillées ouvertes, 9 clés maintenues et affichées, vrai compteur rendu à la désactivation et en sortant ; Temple du Feu : 9 clés maintenues, 8 vraies clés comptées et rendues à la sortie ; autres donjons : même résultat ; clé du boss non donnée |
| Carte et boussole des donjons | ✅ vérifié en jeu | Temple du Feu et Temple de l'Eau : carte et boussole obtenues ; elles restent acquises après la désactivation ; autres donjons : même résultat |

Aucun cheat ne débloque d'objet, de réceptacle ou de capacité que Link ne possède pas.
Longshot n'a pas de mode multijoueur : le trainer est exclusivement solo.

## Raccourcis par défaut

`Ctrl+F1` vie · `Ctrl+F2` magie · `Ctrl+F3` rubis · `Ctrl+F4` munitions · `Ctrl+F5` Skulltulas · `Ctrl+F6` chronos · `Ctrl+F7` Épona · `Ctrl+F8` invisibilité · `Ctrl+F9` petites clés · `Ctrl+F10` carte et boussole · `Ctrl+F12` tout désactiver.
Ils sont modifiables dans l'interface.

## Compilation

.NET 10 SDK : `dotnet publish src/OOTRemakeTrainer -c Release` (exécutable unique, autonome, win-x64).

## Mods Longshot et conflits

- Au démarrage, le trainer lit (sans jamais les modifier) les mods Longshot chargés avec le jeu et signale, sur chaque cheat,
  un mod qui agit sur le même effet (vie, magie, rubis, munitions, Skulltulas, chronos, Epona, invisibilité, petites clés, carte et boussole). Utilisez l'un ou l'autre.
- Si une autre modification réécrit en boucle une valeur tenue par le trainer (par exemple un cheat mémoire « Rubis
  illimités » réglé sur 1000 pendant que le trainer maintient 200), le trainer **cède** en moins d'un quart de seconde :
  il n'écrit plus cette valeur, l'indique dans l'interface et le journal, et reprend seul dès que l'autre écriture cesse
  (désactiver puis réactiver le cheat force aussi la reprise).
