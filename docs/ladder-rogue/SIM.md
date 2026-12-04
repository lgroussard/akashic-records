# Roguelike clicker — balance simulation (2026-12-04, second pass)

Simulator: `src/AkashicRecords.Rogue.Sim` (not in the .sln). Rules: `src/AkashicRecords.Domain/RogueMath.cs` (numbers)
and `RoguePassives.cs` (passives, traits, offers, and `RogueCombat`, the fight core). Both pure, linked as source.
Passive catalogue and traits: PASSIVES.md.

```
dotnet run --project src/AkashicRecords.Rogue.Sim -- 500             everything, 500 seeds per line (~15 min)
dotnet run --project src/AkashicRecords.Rogue.Sim -- 300 quick       palier targets + builds at palier 0 (~30 s)
dotnet run --project src/AkashicRecords.Rogue.Sim -- 300 <part>      main | palier | builds | floors | gauge | campaign | picks | tune
dotnet run --project src/AkashicRecords.Rogue.Sim -- trace 7 0       one run (seed 7, palier 0), floor by floor
dotnet run --project src/AkashicRecords.Rogue.Sim -- catalogue       the passives as a Markdown table
```

Env `ROGUE_REROLLS=n` forces n rerolls per floor at every palier (experiment knob).

## Player model

- Fights run through `RogueCombat` in 0.1 s steps: clicks at a fixed rate, allies strike once a second, enemy hits on
  their timer, crit zones every 4 s (3.5 s with Double cible) for 1.5 s; each zone is caught or not at random, then
  clicks after a 0.5 s reaction are crits. Every passive and trait is played for real (events, chains).
- Buying: greedy, best gain of ln(dps × max life) per gold. Skills on cooldown (Second souffle when 8 % is missing).
  One random skill (new or level) per boss.
- Farm: kills at the pace the last room showed (clicks, crits, passives), no hits taken, a purchase after each kill.
- Players: **actif** 4 clicks/s, 50 % of zones; **tranquille** 2 clicks/s, 25 %; **1 clic/s** no zones; **sans clic**.
- Pickers (one passive per offer, an offer after each room, see PASSIVES.md):
  - **smart**: tries each choice on practice fights (the floor's next fight and the next floor's room, with the traits
    shown one floor ahead) and keeps the one that costs the least life. So it weighs traits and the build's chains at
    once, like a player who knows the passives. Rerolls when no choice beats taking nothing.
  - **rules of thumb**: scores rarity + feeds/fed-by links with the build + a tag-vs-trait table + defence when hurt.
  - **random**; **always <tag>**: the highest rarity of its tag if offered (rerolls for it), else random.

## Constants (second pass)

| | First pass | Second pass |
|---|---|---|
| Start gold / crit | 500 / ×5 | **800 / ×7** |
| Enemy health | 7700 · 1.66^(f−1) | **30000 · 1.70^(f−1)** |
| Enemy hit | 2.75 · 1.43^(f−1) / 2.5 s | **2.45 · 1.6^(f−1)** / 2.5 s, **+1 % per second** of the fight |
| Boss | health ×4, hit ×2 / 3 s | **health ×3, hit ×1** / 3 s, **+1.5 % per second** (a slow boss fight hurts more) |
| Boss heal | 30 % | **20 %** |
| Menace per farm kill | ×1.005 | **×1.008** |
| Farm kill gold | ½ an enemy | **6 enemies for the first kill of a stay, ×0.9 each next kill** |
| Ally damage | 3 · 2^i | **1.4 · 2^i** /s; click = 6 · 1.25^L + **1.2** × allies' dps |
| Second souffle | +10 % / 300 s | **+8 %** / 300 s |
| Paliers | — | enemy health and hit ×1.04^p × 1.021^(p·(f−1)) (palier 5, floor 15: ×2.3); gold ×1.06^p |

Unchanged: life 1000, farm heal 10 % per kill, gauge green ≥ 1 / orange ≥ 0.5, 15 floors, 3 enemies per room.

Hits are softer: a room enemy's hit is 0.1 % of max life on floor 1, 0.5 % on floor 5, 2.3 % on floor 10, 9 % on
floor 15 (palier 0); damage taken per floor went from 28 % → 95 % (first pass) to **19 % → 71 %**.

## Farm and the Menace gauge

The farm's gold now counts: the first kill of a stay brings 6 enemies' gold, then ×0.9 per kill (the loot dries up).
So with life full, a kill still pays half its Menace for a while: **orange** shows on every floor.

Minutes of farming (actif, palier 0), from the life the run has after the boss / from half life:

| Floor | Life in | Green | Orange | From 50 %: green | orange |
|---|---|---|---|---|---|
| 1 | 99 % | 1.2 | 3.4 | 2.9 | 1.7 |
| 2–5 | 98–99 % | 0.7–0.9 | 3.3–4.2 | 3.0–3.7 | 1.0–1.3 |
| 6–10 | 98–100 % | 0.7–0.9 | 3.1–3.8 | 2.9–3.3 | 0.9–1.2 |
| 11–14 | 94–96 % | 0.8–0.9 | 2.8–3.2 | 2.8–3.2 | 0.9–1.0 |

Green → orange → red on every floor; orange lasts ~3–4 min when you arrive near full life, ~1 min after healing from
half life (the loot has dried up by then).

| actif, palier 0 | Win | Death floor (median, p10–p90) | Run (min) | Farm kills | Final M |
|---|---|---|---|---|---|
| never farm | 68 % | 10 (4–14) | 113 | 0 | 1.00 |
| farm until life full | 81 % | 12 (5–14) | 112 | 5 | 1.04 |
| **farm while green** | **85 %** | 13 (6–15) | 116 | 17 | 1.14 |
| farm while not red (orange too) | 82 % | 14 (12–15) | 144 | 86 | 1.99 |
| farm 5 min / floor | 64 % | 13 (11–15) | 167 | 117 | 2.60 |
| farm 10 min / floor | 24 % | 12 (8–14) | 236 | 185 | 4.58 |
| farm 30 min / floor | 0 % | 5 (4–8) | – | 194 | 5.31 |
| away 8 h on floor 3, then green | 72 % | 13 (8–15) | 114 | 47 | 1.46 |

Away on floor 3 (allies only): 25 kills in 8 h (M 1.25), 67 in 24 h (M 1.75), gold earned flattens at ~1500 (the
loot decay). That run still won: a night away now costs ~13 points of win rate, no longer the run.

## The curve

Per floor (actif, palier 0, farm while green): rooms 2.0–3.8 min on floors 1–6, then 1.6–3.0 min (allies grow faster
than enemies late); a floor 7–11 min; reach floor 6: 99 %. Deaths are mostly on floors 10–15.

| Palier | actif win | reach f6 | death floor | run (min) | tranquille win |
|---|---|---|---|---|---|
| 0 | **85 %** | 99 % | 13 (6–15) | 116 | **37 %** |
| 1 | 75 % | 98 % | 12 (6–15) | 113 | 18 % |
| 2 | 63 % | 96 % | 11 (5–15) | 108 | 15 % |
| 3 | 58 % | 97 % | 12 (6–15) | 106 | 20 % |
| 4 | 47 % | 96 % | 11 (6–15) | 119 | 6 % |
| 5 | **27 %** | 90 % | 11 (5–15) | 128 | 3 % |

(tranquille is not monotone at palier 3: the 4th choice of an offer arrives there.) Campaign of 40 runs from palier 0:
actif reaches palier 8 (median), tranquille palier 5.

## Builds (actif, farm while green)

| Picker | Win p0 | Win p3 | Traits that end its runs most (lift) |
|---|---|---|---|
| **smart** | **85 %** | **58 %** | Fuyant ×2.1, Blindé ×1.8, Régénérant ×1.5 |
| rules of thumb | 37 % | 16 % | Fuyant, Blindé, Régénérant |
| random | 41 % | 5 % | Fuyant, Épineux, Blindé / at p3 Régénérant, Vampirique |
| always Rythme | 35 % | 1 % | Épineux ×1.9, Blindé, Fuyant |
| always Précision | 41 % | 14 % | Épineux ×1.7, Fuyant ×1.7 |
| always Vampire | 37 % | 1 % | Fuyant ×2.0, Blindé |
| always Rempart | 35 % | 2 % | Fuyant ×1.9, Régénérant ×1.7 (×2.0 at p3) |
| always Épines | 36 % | 1 % | Régénérant ×1.9, Blindé ×1.8 |
| always Allié | 39 % | 1 % | Épineux ×1.8, Blindé ×1.8 |
| always Rage | 32 % | 1 % | Blindé, Fuyant, Bouclier |
| always Arcane | 44 % | 3 % | Épineux, Fuyant, Régénérant |

Targets: smart clearly beats random (+44 points) ✓; every fixed build is far below smart ✓; best fixed (Arcane 44 %)
within 12 points of the worst (Rage 32 %) ✓. Lift = how much likelier a floor with that trait ends the run than an
average floor.

What the smart picker takes (taken / offered, palier 0): Œil du cyclone 83 %, Morsure 67 %, Écho 63 %, Garde parfaite
60 %, Souffle du geste 57 %, Festin 56 %, Peau dure 51 %… down to Sang inversé 14 %, Contre 15 %, Étincelle 16 %,
Pillage 16 %. Small steady sustain beats big flashy effects.

## Offers and rerolls

3 choices after each room (4 from palier 3); rarity weights 60/28/10/2 at palier 0 moving to 30/38/20/12 at palier 5.
**Reroll: none at paliers 0–1, one per floor from palier 2.** Measured (smart, 300 seeds): one reroll per floor at
every palier gives palier 0 88 % (vs 84 % without), palier 1 73–75 % (vs 67 %), palier 2–5 +1–6 points. So a reroll
is worth a few points, not a game changer: at palier 0 it would push the win rate over the 85 % target, and it makes
a good palier reward (« you earned more control »), together with the 4th choice at palier 3 and the better rarities.

## Second-pass changes in the passives

- Texts now match the numbers (several were off: Festin 3 %, Écorce 8 %, Bouclier 20 hits, Fuyant −20 %…).
- Buffed the passives the smart picker never took: Sang inversé 4 → 8 coups per 1 % healed, Miroir ×2 → ×3 (always
  crit), Frappe conjointe also gives allies +50 %, Rage éternelle also doubles stack caps, Meute +100 → +200 %.
- Pillage: +25 % gold per kill. At +100 % (every kill's gold doubled) random jumped from 41 % to 55 % and « always
  Allié » to 76 %: gold compounds through the whole run, so gold passives must stay small.

## Not met / to watch

1. **The palier targets rely on the smart picker.** A player picking at random or by rarity-and-tags wins 37–41 % at
   palier 0 and 5–16 % at palier 3, against 85 % / 58 % for smart. Passives decide more than paliers do. Good for
   « forced to adapt », but a new player will feel paliers 3+ as a wall until they learn which passives work. Knobs if
   it is too steep: shrink `PalierRamp` (1.021) or show « recommended » on offers using the same practice test.
2. **Fixed builds collapse at palier 3** (1–14 %): one tag can't answer two traits per floor. Intended, but harsh.
3. **The smart picker can't see gold** (its practice fights only count life), so it undervalues Pillage. Fine now that
   Pillage is small.
4. **tranquille** at palier 0: 37 % ✓, but drops to 3–20 % from palier 1; a relaxed player will plateau around palier
   3–5.
5. **Rooms 2.5–4 min on floors 1–5**: 2.0–3.6 min (floor 1–2 rooms ~2.0–2.6). Close; the room door can wait for the
   next picture as before.
6. Later floors are faster than early ones (rooms 1.6–2.5 min on floors 11–15) because allies' tiers outgrow the
   enemies; harder by damage, not by length.
7. A long absence no longer kills a run (24 h away on floor 3 still won once; 8 h away: 72 % vs 85 %). RULES §4 said a
   long absence should end on a bad plateau; it now ends on a mild one.
8. Never farming still wins 68 %: the farm adds ~17 points, it is no longer mandatory.
