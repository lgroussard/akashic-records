# Roguelike clicker — passives, traits, offers (2026-12-04)

Code: `src/AkashicRecords.Domain/RoguePassives.cs` (catalogue, traits, offers, and `RogueCombat`, the fight core that
runs them). Pure, ported line for line to Kotlin. Balance: SIM.md. `dotnet run --project src/AkashicRecords.Rogue.Sim
-- catalogue` prints the table below straight from the code.

Units: « coup » = your click damage at that moment (so effects grow with the run). Life and shields are shares of max
life. Stacks (« cumuls ») last the fight (a room or a boss) unless Rage éternelle.

## How passives fire

- Each passive = **trigger → effect**. « ×N » = every N-th time.
- Triggers: always on, manual hit, crit, pink zone missed, heal, enemy killed, hit taken, shield broken, skill used,
  allies' strike (once a second), fight start, life under 30 % (once a fight), every 5 s, hit blocked (Bouclier skill
  or a shield that soaks a whole hit).
- Effects that cause an event fire that event's passives: a heal fires « heal » passives, a riposte that kills fires
  « kill » passives, a shield breaking fires « shield broken »… So chains happen.
- Loop guard: a chain goes at most **4 levels** deep, and a passive fires **once per chain**. A heal at full life heals
  nothing and fires nothing.
- Caps: shield ≤ 50 % of max life, next-hit bonus ≤ +1000 %, pending crits ≤ 12, armour ≤ 60 %, cooldowns ≥ 40 %.
- Common and rare passives can be taken again (they add up); epic and legendary once per run.

## Catalogue (40)

| Nom | Rareté | Tag | Déclencheur → effet | Texte |
|---|---|---|---|---|
| Cadence | Commun | Rythme | toujours → coups +40 % | Coups manuels +40 %. |
| Échauffement | Commun | Rythme | coup manuel ×6 → cumul coups +3 % (max +60 %) | Tous les 6 coups : coups +3 % (jusqu'à +60 %, le temps du combat). |
| Souffle du geste | Rare | Rythme | coup manuel ×15 → soin 0,2 % | Tous les 15 coups : rend 0,2 % de vie. |
| Élan | Épique | Rythme | ennemi vaincu → 6 coups critiques | Chaque ennemi vaincu : tes 6 coups suivants sont critiques. |
| Transe | Légendaire | Rythme | coup manuel ×30 → 4 coups critiques | Tous les 30 coups : les 4 coups suivants sont critiques. |
| Œil vif | Commun | Précision | toujours → zones +0,2 s | Les zones roses durent 0,2 s de plus. |
| Coup précis | Commun | Précision | toujours → critique +1 | Critiques ×1 de plus (×7 devient ×8). |
| Exécution | Rare | Précision | critique ×5 → recharges −1 s | Tous les 5 critiques : compétences −1 s. |
| Double cible | Épique | Précision | toujours → une zone toutes les 3,5 s | Une zone rose toutes les 3,5 s au lieu de 4. |
| Œil du cyclone | Légendaire | Précision | règle : zones ×2 de durée, +25 % de chances de les toucher | Les zones roses durent deux fois plus et se touchent plus facilement. |
| Morsure | Commun | Vampire | critique ×2 → soin 0,3 % | Tous les 2 critiques : rend 0,3 % de vie. |
| Festin | Commun | Vampire | ennemi vaincu → soin 3 % | Chaque ennemi vaincu : rend 3 % de vie. |
| Sang chaud | Rare | Vampire | soin → prochain coup +200 % | Chaque soin : ton prochain coup +200 %. |
| Soif | Épique | Vampire | soin ×2 → cumul coups +5 % (max +60 %) | Tous les 2 soins : coups +5 % (jusqu'à +60 %, le temps du combat). |
| Sang inversé | Légendaire | Vampire | règle : 1 % de vie soignée = 8 coups à l'ennemi | Tes soins blessent aussi l'ennemi : 1 % de vie rendu = 8 coups. |
| Écorce | Commun | Rempart | début de combat → bouclier 8 % | Début de combat : bouclier de 8 % de vie. |
| Garde parfaite | Commun | Rempart | critique ×4 → bouclier 2 % | Tous les 4 critiques : bouclier +2 % de vie. |
| Contre | Rare | Rempart | coup bloqué → riposte 4 coups | Chaque coup bloqué : riposte de 4 coups. |
| Muraille | Épique | Rempart | bouclier cédé → soin 3 % | Quand ton bouclier cède : rend 3 % de vie. |
| Forteresse | Légendaire | Rempart | règle : soin au-delà du max → bouclier | Les soins au-delà du maximum deviennent bouclier. |
| Ronces | Commun | Épines | coup reçu → riposte 1 coup | Chaque coup reçu : riposte d'un coup. |
| Peau dure | Commun | Épines | toujours → dégâts reçus −15 % | Dégâts reçus −15 %. |
| Rancœur | Rare | Épines | coup reçu ×3 → prochain coup +200 % | Tous les 3 coups reçus : ton prochain coup +200 %. |
| Écho | Épique | Épines | coup reçu ×3 → bouclier 4 % | Tous les 3 coups reçus : bouclier +4 % de vie. |
| Miroir | Légendaire | Épines | règle : ripostes (Épines, Contre) ×3 et critiques | Tes ripostes triplent et sont critiques. |
| Renforts | Commun | Allié | toujours → alliés +40 % | Alliés +40 %. |
| Pillage | Commun | Allié | ennemi vaincu → +25 % de son or | Chaque ennemi vaincu : +25 % d'or. |
| Relais | Rare | Allié | frappe d'alliés ×2 → prochain coup +200 % | Toutes les 2 frappes d'alliés : ton prochain coup +200 %. |
| Meute | Épique | Allié | critique → alliés +200 % pendant 5 s | Chaque critique : alliés +200 % pendant 5 s. |
| Frappe conjointe | Légendaire | Allié | règle : alliés +50 %, critiques pendant une zone touchée | Alliés +50 %, et ils frappent aussi les zones roses que tu touches (critiques). |
| Colère | Commun | Rage | zone ratée → cumul coups +10 % (max +60 %) | Chaque zone ratée : coups +10 % (jusqu'à +60 %, le temps du combat). |
| Dos au mur | Commun | Rage | toujours → coups +100 % sous 50 % de vie | Sous 50 % de vie : coups +100 %. |
| Furie | Rare | Rage | vie < 30 % → 12 coups critiques | Sous 30 % de vie (une fois par combat) : 12 coups critiques. |
| Vengeance | Épique | Rage | coup reçu ×2 → cumul coups +5 % (max +60 %) | Tous les 2 coups reçus : coups +5 % (jusqu'à +60 %, le temps du combat). |
| Rage éternelle | Légendaire | Rage | règle : plafonds des cumuls ×2, cumuls gardés d'un combat à l'autre de l'étage | Tes cumuls montent deux fois plus haut et ne retombent plus entre les combats d'un étage. |
| Concentration | Commun | Arcane | toujours → recharges −15 % | Compétences −15 % de recharge. |
| Étincelle | Commun | Arcane | compétence → 5 coups de dégâts | Chaque compétence lancée : 5 coups de dégâts. |
| Flux | Rare | Arcane | ennemi vaincu → recharges −1 s | Chaque ennemi vaincu : compétences −1 s. |
| Résonance | Épique | Arcane | compétence → soin 0,2 % | Chaque compétence lancée : rend 0,2 % de vie. |
| Tempête | Légendaire | Arcane | toutes les 5 s → recharges −1 s | Toutes les 5 s : compétences −1 s. |

Passive cooldown cuts never hurry Second souffle (the healing skill), so no build heals for free.

## Enemy traits

Shown **one floor ahead** (the player sees floor f+1's traits while on floor f). Room enemies: 1 trait from floor 4
(floor 3 from palier 2), 2 traits from floor max(6, 11 − palier) (floor 11 at palier 0, floor 6 at palier 5). A boss
adds its own signature trait (not one of its floor's) from floor 3 (from floor 1 at palier 3+).

| Trait | Effect | Hurts | Helps against it |
|---|---|---|---|
| Blindé | Non-crit clicks −90 % (2026-12-04): only crits really hurt it | click builds without crits (Rythme, Rage) | Précision, Allié (allies are not reduced), Arcane ripostes |
| Régénérant | Heals 3 % of a room enemy's health per second; only one of the player's crits stops it for 3 s (2026-12-04) | slow, steady damage (Épines, Allié alone) | crits, Élan, Power strike, Sang chaud bursts |
| Fuyant | Pink zones last 20 % less | Précision, Vampire (Morsure), Meute | Rage (Colère feeds on missed zones), Allié, Rempart |
| Épineux | Each of the player's own clicks outside a pink zone sends back 10 % of one of its hits (2026-12-04) | fast clickers with little defence | Rempart, Épines (hits taken feed them), Vampire |
| Enragé | Its hits +4 % per second against it (2026-12-04) | slow fights | burst builds, Rempart shields |
| Nuée | 3× the enemies, each 3× weaker; allies +50 % | — (an easy floor for Allié; « kill » passives fire 3× more) | Allié, Festin, Élan, Flux |
| Bouclier | A shield of 30 % of its health, taken before its health, full again every 6 s (2026-12-04) | many small hits (Ronces, Étincelle) | big single hits, Power strike after the 20 |
| Vampirique | Each hit that reaches you heals it 8 % of a room enemy's health (2026-12-04) | builds that take hits (Épines, Rage) | shields (Rempart), armour (Peau dure) |

## Offers

- After each room: **3 choices** (4 from palier 3), drawn by rarity weight, then evenly within the rarity. An epic or
  legendary you own is never offered again.
- Rarity weights (Commun / Rare / Épique / Légendaire): palier 0 = 60 / 28 / 10 / 2, each palier −6 / +2 / +2 / +2,
  up to palier 5 = 30 / 38 / 20 / 12.
- **Reroll**: none at paliers 0–1, **1 per floor from palier 2** (redraws the whole offer). See SIM.md for why.

## Example combos (and what counters them)

1. **Sang qui frappe** (Vampire): Morsure + Festin + Sang chaud + Soif (+ Sang inversé). Crits and kills heal → each
   heal arms a +200 % hit and stacks Soif → Sang inversé turns the heals into damage. Countered by **Fuyant** (fewer
   crits, fewer heals) and by being unhurt (a heal at full life fires nothing; Forteresse fixes that partly).
2. **Hérisson** (Épines + Rempart): Ronces + Écho + Muraille + Contre + Miroir. Each hit taken ripostes and builds a
   shield; the shield breaking heals; blocked hits riposte 4 coups, tripled and critical with Miroir. Loves Enragé and
   Épineux. Countered by **Régénérant** (ripostes are small hits that never stop the healing) and **Bouclier** (eats
   the first 20 ripostes).
3. **Horloge** (Arcane + Précision): Concentration + Flux + Tempête + Exécution + Étincelle + Résonance. Skills come
   back every few seconds: Power strike ×20 again and again, Étincelle 5 coups per skill, Résonance heals → feeds
   Sang chaud. Countered by **Bouclier** (each skill hit spends a block) and **Blindé** (a non-crit Power strike −60 %).
4. **Meute** (Allié + Précision): Renforts + Meute + Relais + Frappe conjointe + Œil vif. Each crit triples the allies
   for 5 s, allies' strikes arm +200 % clicks, allies crit in caught zones. Ignores Blindé, shines on Nuée. Countered
   by **Fuyant** (shorter zones: fewer crits, fewer Meute and Frappe conjointe) and **Bouclier** (allies' strikes are
   spent on blocks).
5. **Dos au mur** (Rage): Colère + Vengeance + Dos au mur + Furie + Rage éternelle. Missed zones and hits taken stack
   damage, low life doubles it, stacks carry across the floor. Turns Fuyant into a bonus. Countered by **Vampirique**
   and **Épineux** (living low costs too much) and **Blindé** (its stacks are on non-crit clicks).
