# Roguelike clicker — balance simulation (2026-12-04)

Simulator: `src/AkashicRecords.Rogue.Sim` (not in the .sln). Rules: `src/AkashicRecords.Domain/RogueMath.cs`
(pure, public consts, same style as LadderMath, linked as source into the simulator).

```
dotnet run --project src/AkashicRecords.Rogue.Sim -- 500         every strategy, 500 seeds each (~45 s)
dotnet run --project src/AkashicRecords.Rogue.Sim -- trace gauge1 7   one run, floor by floor (never | full | min5 | gauge1 | night)
```

## Player model

- Fights are played in steps of 0.1 s. Clicks at a fixed rate; a crit zone every 4 s for 1.5 s; each zone is "caught"
  or not at random (active: 50 %); once caught, the clicks after a 0.5 s reaction are crits.
- Buying: greedy, whenever affordable, the purchase with the best gain of ln(damage per second × max life) per gold
  (allies, click, crit, max life). Skills used on cooldown (Second souffle only when 10 % is missing).
- One random passive per room (6 tags; 3 of a tag = combo, counted as 2 extra picks; Rempart combo = survive one lethal
  hit per floor). One random skill (new or level) per boss. Passives and skills are coarse, see RogueMath.
- Farm: enemies of the floor, killed by allies (+ clicks when present, expected value), no damage taken, a purchase
  after each kill when present. Away = allies only, no buying.
- Players: **actif** 4 clicks/s, 50 % of zones; **tranquille** 2 clicks/s, 25 %; **1 clic/s** no zones; **sans clic** 0.

## Tuned constants (guess → new)

| | Draft guess | Tuned |
|---|---|---|
| Life / click / crit | 100 / 1 / ×5 | **1000 / 6 + 15 % of allies' dps per click** / ×5 |
| Gold at run start | 0 | **500** (first tools bought before the first enemy) |
| Enemy health | 20 · 1.6^(f−1) · M | **7700 · 1.66^(f−1) · M** |
| Enemy hit | 3 · 1.35^(f−1) · M every 2.5 s | **2.75 · 1.43^(f−1) · M** every 2.5 s |
| Enemy gold | 5 · 1.55^(f−1) · G | **10** · 1.55^(f−1) · G |
| Boss | health ×8, hit ×2 / 3 s, gold ×10 | health **×4**, hit ×2 / 3 s, gold ×10 |
| Boss heal | 30 % | 30 % |
| Farm heal per kill | 3 % | **10 %** |
| Farm kill gold | = room enemy | **× 0.5** |
| Menace M per farm kill | ×1.05 | **×1.005** |
| Gold G per farm kill | ×1.03 | **×1.002** |
| Ally i cost | 15 · 10^i · 1.15^n | 15 · **2^i** · 1.15^n |
| Ally i damage /s | 0.5 · 10^i | **3 · 2^i** |
| Click upgrade | — | ×1.25 per level, cost 15 · 1.45^L |
| Max life upgrade | — | ×1.2 per level, cost 30 · 1.5^L; **life keeps its share** (50 % stays 50 %) |
| Crit upgrade | — | +1 per level, cost 100 · 2.5^L |
| Second souffle | +25 % / 60 s | **+10 % / 300 s** |
| Skill levels | — | cooldown / (1 + 0.25 · (level − 1)) |
| Vampire | 2 % per crit | **0.02 % per crit click** |
| Épines / Allié / Rempart | 30 % / +25 % / +25 life | 15 % / +20 % / +10 % max life (per pick) |
| Gauge thresholds | — | green ≥ 1, orange ≥ 0.5, red < 0.5 (see below) |

Unchanged: 15 floors, 3 enemies per room, zones every 4 s for 1.5 s, tiers at floors 1/6/11, Coup puissant ×20 / 15 s,
Bouclier 3 hits / 25 s, Frénésie ×3 for 5 s / 30 s.

## Results (500 seeds per line, minutes of active play)

| Player | Strategy | Win | Death floor (median, p10–p90) | Run (median) | Farm kills | Final M |
|---|---|---|---|---|---|---|
| actif | never farm | 15 % | 7 (4–12) | 137 | 0 | 1.00 |
| actif | farm until life full | 63 % | 12 (7–15) | 140 | 26 | 1.14 |
| actif | **farm while green (≥ 1)** | **65 %** | 12 (7–15) | **139** | 26 | 1.14 |
| actif | farm while not red (≥ 0.5) | 53 % | 12 (8–15) | 216 | 143 | 2.17 |
| actif | farm while ≥ 0.25 | 0 % | 13 (9–14) | – | 392 | 16 |
| actif | farm 2 min / floor | 40 % | 9 (6–14) | 148 | 25 | 1.13 |
| actif | farm 5 min / floor | 26 % | 12 (7–15) | 201 | 71 | 1.44 |
| actif | farm 10 min / floor | 8 % | 10 (6–13) | 282 | 118 | 1.84 |
| actif | farm 30 min / floor | 0 % | 6 (4–7) | – | 175 | 2.44 |
| actif | away 8 h on floor 3's farm, then green | 1 % | 6 (5–10) | 209 | 155 | 2.18 |
| tranquille | farm while green | 4 % | 7 (4–12) | 242 | 28 | 1.15 |
| 1 clic/s | farm while green | 1 % | 5 (3–9) | 398 | 22 | 1.12 |
| sans clic | – | 0 % | 2 (2–2) | – | 0 | 1.00 |

Per floor (actif, farm while green): rooms 2.0–3.6 min each, boss 2.3–3.6 min, farm 0.3–2.3 min, a floor 7–12 min.
Damage taken per floor rises from 28 % of max life (floor 1) to ~60 % (floor 5), ~80 % (floor 9), ~95 % (floor 15):
that is where runs end (deaths are mostly at a boss). Clicks (own click + the allies' share) make ~65–80 % of the
active player's damage; allies are bought from floor 1, tier 2 and 3 as soon as they open.

Away on floor 3's farm (allies only): 21 kills after 1 h (M 1.11), 129 after 8 h (M 1.90), 265 after 24 h (M 3.75);
each kill takes longer (2.7 → 9.7 min), so Menace slows down instead of exploding; no damage is ever taken. A run
coming back after 24 h dies on floor 4.

Targets: run 1.5–2.5 h ✓ (2.3 h); never farming dies mid-run ✓ (median floor 7, but 15 % of lucky runs still win);
sensible farming wins 50–75 % ✓ (63–66 %); 10+ min per floor or a night away loses ✓; green from half life lasts
3–5 min (5 kills) ✓; clicks matter ✓ (1 click/s or none cannot pass the bosses); rooms ≥ 1.5 min: on average yes
(2–3.5 min), but the shortest room of a lucky run is ~1.1 min (two rooms ≥ 2.8 min).

## Menace gauge

Ratio = what one more farm kill brings / what it costs, as relative changes:

- brings: ln(1 + life it heals / life now) + ln(1 + its gold / (gold earned this run + gold of the floors ahead));
- costs: 2 ln(1.005) − ln(1.002) (every enemy left gets ×1.005 health and ×1.005 hit; gold ×1.002).

The gold counts against the whole run's gold because what decides a run is the strength left at the last floors; gold
earned on floor 3 is a rounding error by floor 15, while its Menace stays. (Measured against today's gold instead, the
gauge stayed green for 40+ kills on floor 1 even at full life.)

- **Green ≥ 1, « ça rapporte »**: the kill heals more than it costs. In practice: until life is (almost) full.
- **Orange 0.5–1, « ça ralentit »**: life full, the gold still pays half its cost. Shows on the last floors only
  (on early floors the gauge goes straight from green to red when life fills). Farming in orange: 53 % instead of
  65 %, +77 min. It slows you down without helping.
- **Red < 0.5, « tu te fais rattraper »**: farming on loses (0 %).

## Rule changes recommended

1. **Menace ×1.005 per kill, not ×1.05.** It compounds over the whole run: at ×1.05 even a sensible farmer (25–50
   kills) ends with enemies 3–10× stronger and loses. The sweet spot comes from life: each kill heals 10 %, so the
   gauge is green while you are hurt and turns red when life is full.
2. **Farm heal 10 % per kill** (not 3 %): half life back in 5 kills, 3–5 minutes.
3. **Farm kills give half gold.** Otherwise the gold alone made long farms on the last floors worth it (+40 min of run).
4. **Start with 500 gold**: floor 1 was the hardest floor (no tools yet); now the first tools are bought before the
   first enemy and the difficulty rises smoothly.
5. **Allies ×2 per tool, not ×10**: with ×10 tier 2 (10^5) and tier 3 (10^10) could never be afforded.
6. **A click deals 6 + 15 % of the allies' damage per second.** Without it allies took over and an absent player won
   as well as a present one; with it the active player deals ~3× an idle one, and an idle player cannot beat a boss.
7. **Max life upgrades keep life's share** (not a full heal, not zero): otherwise buying life either heals for free
   or makes the bar drop.
8. **Boss health ×4** (not ×8): a boss ~3 min, a floor ~10 min, the run ~2.3 h.
9. **Life 1000** (hits of 3–200 instead of 0.3–20); heals in rules stay in %.
10. **Second souffle +10 % / 300 s, Vampire 0.02 % per crit click.** At the draft values they healed more than the
    enemies hit, and nobody needed the farm.
11. **Rooms ≥ 1.5 min**: true on average, not always (lucky runs: ~1.1 min). Let the room door wait for the next
    picture like the boss door does, rather than slowing every room down.
12. Hard for a relaxed player: 2 clicks/s with a quarter of the zones wins ~4 %. If that is too harsh, the knob is
    `EnemyHit0`: 2.5 instead of 2.75 gives actif 78 % with the gauge, 27 % never farming, tranquille 11 %.
