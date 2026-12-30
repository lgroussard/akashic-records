# Jeux — roguelike clicker (draft rules, 2026-12-04)

Replaces the idle Ladder (auto-buy, rounds, Mémoire). Games already played keep their pictures in the base.
All numbers below are starting values, to be tuned with a simulator before the user plays.

## 1. A run

- A run climbs **15 floors** (étages). Each floor = **Salle 1 → Salle 2 → Boss**.
- A room is a wave of 3 enemies, one at a time. The boss is the floor's **stage picture**: the subject at that
  stage, in its own themed setting (the setting grows with the subject, same art style).
- **Death = the run is over.** Nothing is kept: gold, allies, upgrades, skills, passives, Menace all reset.
  Only the pictures reached stay in the base.
- A new run starts from floor 1 with a **new twist** (era, season, material, mood, place, picked at random):
  the 15 stages are written again with it, so every run gets new pictures.
- Win = beat the floor 15 boss. The run is then over too (its 15 pictures stay); start a new one.

## 2. Fights

- Enemies have health and hit you on a timer. You lose when **your life reaches 0** during a room or a boss.
- **Clicking the picture** (enemy or boss) deals click damage.
- **Pink crit zones**: every ~4 s one of the picture's weak points glows pink for ~1.5 s. A click inside = crit
  (×5 to start). Weak points are found by Qwen3-VL (already installed) once the picture is made: 2–4 boxes saved
  with the picture. Optional « Points faibles » field when starting a game (e.g. « les poignées des ustensiles »);
  empty = the model picks what fits. If it finds nothing, zones fall on the middle of the subject.
- **Allies** (the theme's tools) deal damage on their own, all the time.
- Life does not come back between rooms on its own. After a boss: +30 % of max life. Farming heals (§4).

Starting values (f = floor 1..15, M = Menace multiplier, see §4):

| | Health | Hits | Gold |
|---|---|---|---|
| Room enemy | 20 · 1.6^(f−1) · M | 3 · 1.35^(f−1) · M every 2.5 s | 5 · 1.55^(f−1) · G |
| Boss | ×8 an enemy | ×2 an enemy, every 3 s | ×10 an enemy |

Player: 100 life, click 1, crit ×5.

## 3. The four kinds of power

| Kind | Got with | Examples |
|---|---|---|
| **Améliorations** (manual) | Gold, in the shop | Click damage, max life, crit multiplier, crit zones last longer |
| **Alliés** (automatic) | Gold, one unit at a time, **no auto-buy** | The theme's tools; 5 per tier, tier 2 opens at floor 6, tier 3 at floor 11. Cost 15 · 10^i · 1.15^owned, damage 0.5 · 10^i per second per unit |
| **Compétences** (active, cooldown; 4 at most, see §5d) | Boss reward: a new skill while a slot is free, or a level of one you have | Coup puissant (×20 click, 15 s; on a crit the higher of ×20 and the crit counts, they do not stack), Bouclier (blocks the next 3 hits, 25 s), Second souffle (+25 % life, 60 s), Frénésie (allies ×3 for 5 s, 30 s) |
| **Passifs** (this run only) | After each room: pick 1 of 3 | See §5 |

## 4. Farming and Menace

- After beating a floor's boss you may **stay and farm** that floor: its enemies keep coming, your allies (and
  your clicks if you are there) kill them for gold.
- **The farm is safe**: enemies do not hurt you there, present or away. While away, it keeps running (at most
  24 h counted).
- **Farming heals**: each farm kill gives back 3 % of max life. It is the only way to heal besides the boss
  reward and passives/skills.
- **Menace**: each enemy killed on a farm makes every enemy left in the run stronger, boss included:
  M ×1.05 per farm kill (health and hits). Gold per kill only grows G ×1.03. Rooms and bosses do not raise Menace.
- **The sweet spot**: each farm kill brings gold + healing and costs 5 % more enemy strength.
  - At first it pays: you are hurt, so every kill heals, and the gold buys more strength than the kill adds.
  - Then less: once your life is full, the healing is worth nothing; the gold buys less and less (allies cost
    ×1.15 per unit) while Menace keeps compounding.
  - Then it is outright bad: each kill makes the climb harder than it makes you stronger. Allies kill slower and
    slower against stronger enemies, so the farm dries up and Menace stops rising: a long absence ends on a
    plateau that is bad for you, never on a death.
- A **Menace gauge** beside the gold: 🟢 « ça rapporte » → 🟠 « ça ralentit » → 🔴 « tu te fais rattraper »,
  computed from what one more kill brings (healing still missing + the strength its gold buys) against the
  strength it adds to enemies. The simulator tunes the numbers so the 🟢 phase lasts a few minutes on an early
  floor, about as long as it takes to heal from half life.
- Leaving the farm = going on to the next floor's Salle 1.

## 5. Passives (bonus picks)

Each has a tag; 3 of the same tag in a run unlock that tag's combo.

| Tag | Examples | Combo at 3 |
|---|---|---|
| Rythme | Clicks within 0.5 s build +2 % each (up to +60 %) | The build-up no longer drops on a miss |
| Précision | Crit zones +0.5 s; crit ×7 | Two zones at once |
| Vampire | Crits heal 2 % of max life | Overflow healing becomes a shield |
| Épines | 30 % of damage taken is sent back | Sent-back damage can crit |
| Allié | Allies +25 %; each kill makes them +1 % faster for the room | Allies hit crit zones too |
| Rempart | Max life +25; Bouclier blocks one more hit | First lethal hit per floor leaves you at 1 |

## 5b. Legendaries

Any choice (a passive after a room, a skill after a boss), 4 % of the time, holds a **legendary** the run does not have yet in place of its last card (gold
card). It lasts until the run ends (code: `RogueLegends`).

| Legendary | Effect |
|---|---|
| Viseur | The auto-clickers jump onto the lit weak point while it is lit. |
| Automate | Every skill goes off by itself when ready (Second souffle below 60 % life); never Frappe puissante. |
| Surcharge | +10 auto-clicker levels; its speed cap goes from 10 to 15 clicks/s. |
| Phénix | Once per run, a death is undone at 50 % life. |
| Armée d'élite | The allies' strikes are critical while a weak point is lit. |
| Tueur de boss | ×2 damage against bosses. |
| Double main | A second auto-clicker, placed on its own. |
| Midas | An enemy killed within 3 s of appearing gives double gold (not on the farm). |
| Frappe chirurgicale | Coup puissant on a crit multiplies the crit (×20 × crit) instead of taking the higher of the two. |

Auto-clicks never spend Frappe puissante, stored crits or a next-hit bonus: those wait for the player's own click.

## 6. Pictures and the AI work

- Per run, when it starts: the 15 stages (with the twist, each with its setting and 2 enemy names), the first
  tier of allies. Then, ahead of play: floor k's 2 enemy pictures (small, like icons), the stage picture
  (picture k = edit of picture k−1, the setting may change, same style), its weak points.
- **The boss door waits for the picture**: if the stage picture is not made when Salle 2 ends, the door shows
  « Le boss approche… » until it is. Reaching a stage always shows its picture at once.
- A new game starts once floor 1 is ready (stages, allies, the floor's enemy pictures, picture 1, weak points),
  as today.
- Styles (LoRAs) named in the subject go with every picture, as today.

- **Ranks** (2026-12-26): the pictures get richer by themselves, three floors a rank: D (almost bare), C (a simple place),
  B (a mood, one strong light), A (a full scene), S (a grand spectacle). `LadderPrompts.Ranks`, used both when the
  stages are written and when a picture is made; ranks A and S always see wide.
- **« Ce qui évolue »** (2026-12-26): up to 4 criteria « de A à B » (« pas de sourire → souriante »), at A on floor 1 and at
  B on floor 15, slowly in between. Kept as lines of the Subject (`LadderCriteria`), so no column of their own.
  The AI writes the 6 states of each criterion once, apart from the floors (`evolution`); the code picks the floor's one
  (`CriteriaState`) and adds it to the picture's sentence: left to the AI, the end came too early, then was forgotten.
- **Places**: the AI first lists 15 different places, one per floor, so they do not repeat (not in a story run).

- **Look** (2026-12-30): an everyday phone photo by default (real light, off-centre, a little grain, real skin and wear). The AI still answers
  « realistic photograph… » (`LadderPrompts.PlainLook`); the code says the phone photo instead when a picture is made (`RunPicturePrompt`), with plainer
  words for each rank (`SnapshotWords`), so games already written get it too. A style the player names, or one of their own styles, keeps `Ranks`' words.
- **Cameras and postures** (2026-12-30): the camera is said first in the prompt (at the end it was forgotten) and never comes twice in a run: `Framings`
  for D to B, `WideFramings` for A and S; faces stay visible for someone described and for several people. When the sentences are written,
  the code gives each floor its own posture (`Postures`, another order for each twist), since the AI alone made people stand on most floors.
  Only when someone is described, named or in the sentence (`HasSomeone`, from the answer to `SomeoneQuestion`); for a thing, the AI is told that nobody
  is in the pictures: given the plan for a tree, it put a person beside it.
- **« Ce qui ne change pas »** (2026-12-30, optional): what looks the same in every picture while the rest evolves (the trunk of a tree that grows
  leafier). One more line of the Subject (`LadderCriteria.FixedOf`). The AI words its colour, shape and material once, in a small question of its
  own (`FixedQuestion`: told of it, the AI that writes the floors drew a trunk without its tree), and the code adds
  them to every picture; the player's own words when the AI forgot. It never says anything about what evolves, and never goes into a title.

- **« Le lieu »** (2026-12-29, optional): a place or a kind of place where every picture happens, for all four games. Without it the AI is
  asked for 15 different places and a twist (desert, under the sea…), so a place only written in the sentence was soon left. With it
  (`LadderCriteria.PlaceOf`, one more line of the Subject): the AI words the place once, gives each floor its own spot and its own moment, and the
  code adds the place to every picture. The twist is not told to the AI (« winter » froze a beach): the code adds only its light
  (`LadderPrompts.Moods`). PC and phone ask the same: `ladder/lieu-pc.txt` and lines J to O of `rogue-pc.txt`, written by the smoke test with `ECRIRE_LIEU_PC=1`.
  Known limit: with a subject that is a thing (a sandcastle), the AI may put a person in the pictures and forget the thing.
- **« La personne »** (2026-12-26, optional): what the subject looks like at every floor: ready-made traits, each off at first
  (`LadderCriteria.PersonKinds`), and free words. Kept in the Subject; put by the code first in every picture, in the player's
  words. The AI that writes the floors never sees it: it gave one person's clothes to the other. People are added one by one, up to
  three (no field before that): each keeps their side of the picture so their looks do not mix, and no framing hides one.
  Everyone is an adult in every picture: the code says it first, and drops an age under 18. Left empty, nothing is said about a face or a body: a style may decide alone.

- **Coins**: each boss beaten brings 10 + 5 × floor coins, each run won to the top a treasure for the museum (`docs/base/RULES.md`).

## 7. The pictures (in the base, `docs/base/RULES.md`)

- A picture not reached yet stays locked (dark tile, no peeking).
- Pictures can be deleted (one, or a whole run), with a confirmation.

## 8. Devices

- PC and phone both play it (same rules, ported line for line). A run lives in the game's state: saved after each
  enemy, so the other device carries on from the last kill. The farm's time away is counted as today (AsOf).

## 5c. Balancing from play stats (2026-12-04)

From the first exported run (died on floor 15, palier 0): crits were 92–99 % of all damage, and ~20 manual clicks a
floor dealt 75–90 % of it, because an armed Coup puissant (×20) on a crit also took the crit multiplier (×200+ hits).
The auto-clicker on an Épineux enemy (12 clicks/s with Double main) killed the player in 5 s. Changes:

- **Coup puissant** no longer stacks with a crit: on a crit, the higher of ×20 and the crit multiplier counts.
- **Épineux** hurts only on the player's own clicks (as its text always said), never the auto-clicker's.
- **Farm loot** shrinks ×0.95 per kill of a stay (was ×0.9): a stay pays for longer.
- **Stats**: damage taken from clicks (Épineux) is counted in `taken`.
- **Story pacing**: a story's steps follow ((floor-1)/14)^1.6 (LadderPrompts.StoryCurve): slow first, fast at the end, the last step on floor 15 only, so the ending no longer fills half the run. Every floor must look different from the one before (pose, angle or distance, spot in the place) and get its own name.

## 5d. Builds: rarer legendaries, 4 skills, traits that bite (2026-12-04)

From the second export (run won; the auto-clicker did 97 % of the damage from floor 8, 6 legendaries) and the user's
review: legendaries are what makes a broken build, so they must be rare; skills must commit the run to a build; the
enemy traits were barely felt except Fuyant and Nuée.

- **Legendaries**: no longer a boss reward. Every choice (the 2 passive picks and the boss reward of each floor, about
  45 a run; a reroll is a new choice) has a 4 % chance to show one in place of its last card: about 2 a run, some runs
  none. New one: **Frappe chirurgicale** (see §5b).
- **Skills**: a run holds **4 at most** (Coup puissant, given at the start, is one). While a slot is free a boss offers
  any of the 9; once full, only levels of the 4 held. New skills:

| Skill | Effect | Cooldown | Build |
|---|---|---|---|
| Emballement | Auto-clickers ×2 speed for 8 s | 30 s | auto-clicker |
| Point faible | A weak point lights at once and stays lit at least 4 s | 20 s | crits |
| Contre-coup | No button: every 3 enemy hits (blocked ones too), the player's next own click ×3 (+1 per level) | — | tank / Rempart, Épines |
| Butin | The next kill gives ×3 gold | 20 s | gold, Midas |
| Ordre d'attaque | For 10 s, every click (own or auto) also makes the allies strike 10 % of their damage per second | 30 s | allies + auto-clicker (with Emballement and Frénésie) |

- **Traits**: Blindé non-crit clicks −90 %; Régénérant 3 %/s, stopped only by the player's crits; Épineux hurts on the
  player's own clicks outside a pink zone (10 % of a hit); Enragé +4 %/s; Bouclier is a 30 % shield back every 6 s;
  Vampirique heals 8 % per hit landed. Fuyant and Nuée unchanged.
- **Floor names**: the AI is told a name says what the picture shows, never where the floor sits in the plan (no
  "first", "halfway", "almost"… in names) nor its number: "Troisième étage : la taverne" is read as "La taverne", old rows included (StageName). A title says the role or trade of the one it shows, guessed from what they do, AND the room ("La cuisinière dans l'arrière-cuisine"), never an object alone ("Une cuillère près de la fenêtre") nor a mood ("Concentration"). One that names no place (SaysPlace, NeedsTitle) or is only a number gets another written from its picture's sentence (TitlesQuestion: role, place, then the title) by the PC, last of its work; a new game's titles are always asked that way, right after its sentences (the names given with them are poor); the phone receives it by the sync. When the way of asking changes (TitleRule), the titles of older games are written again, once each (table LadderTitled, on the PC only; three tries at most).
