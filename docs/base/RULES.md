# La base

The tab « Base » of « Jeux »: a museum to run with the pictures won. Win pictures, show them, earn, invest, hold off stronger
thieves. Everything moves with finished games, never with time: there is nothing to watch. Written for this app, nothing is taken from another project.

## Places
- **The hall** (the old wall), 5 places: each picture in it gives a bonus. **The rooms**: see below. **The safe**, 3 places (up to 8: 100, 150, 200, 250, 300 coins):
  nothing in it can be stolen, by the attacks or at chess (except a trapped picture, at chess), nothing in it gives a bonus. **The reserve**: all the rest, no bonus, can be stolen.
- The bonus's kind is drawn from the file's name (fixed for each picture), its size from the rank (D 1, C 2, B 3, A 4, S 6 times):
  S picture's chance at chess +1 %, blobs of La conquête 2 % slower (60 % at most), clicks 4 % harder on the floors, 3 coins per
  finished game. Bonuses add up.

## The museum
- **Rooms**: up to 4 (150, 300, 500, 800 coins), 5 places each. Appeal = the values of its pictures (D 1 … S 6), × 1.5 with three
  or more of one game, × 2 with five of one rank, × 2.5 with a whole series D to S of one game. The hall counts simply.
  Enlarging a room (5 times: 400, 1000, 2000, 4000, 8000) gives +20 % of its appeal. « Remplir au mieux » hangs the best set left
  in the reserve.
- **Boredom**: after 5 finished games on show a picture loses 8 % of its value each game, down to 40 %. Off show, it recovers
  two games' worth each game.
- **Visitors**: each finished game brings the appeal, +5 % per star, +30 % with the guide, +20 % with the lantern, plus the hall's
  income bonuses.
- **Costs** each finished game: 10 per room and per enlarging, and the wages. When the coins cannot pay them, the staff leaves;
  a rent that cannot be paid is let go, the purse never goes under zero for it.
- **Staff** (hired for three wages): guard 10 (−15 % risk), guide 12 (+30 % visitors), investigator 8 (one stolen picture found
  every 5 games), forger 15 (one time in two the thieves take a copy of a picture on show).
- **Orders**: one at a time, for 8 finished games: two or three pictures of a rank sold at 2.5 times the shop's price (gone for
  good), three pictures of a rank or better on show (40 to 200), and from one star a room of one rank (200) or a whole series (350).
- **Reputation**: up to 5 a game with the appeal, 10 or 20 an order; a picture stolen costs some. Stars at 20, 60, 120, 200, 300:
  more visitors, whole-room orders, but attacks 3 stronger each.
- **Expeditions**: the 15 floors. Each boss brings 10 + 5 × floor coins (750 for all), each run won to the top one treasure found
  nowhere else, in order: a place in the hall, two in the safe, +20 % visitors, −10 % risk, a star; then 500 coins each.
  Floors beaten before the museum existed are not paid.

A simulated player (90 coins and one or two pictures a game) has four rooms around game 30-45 and still something to buy at game 120:
`MUSEUM_SIM=1` with the storage smoke test prints it.

## Every picture
The base replaced the « Galerie » tab. Under the safe:
- **Lost pictures**: a dark tile each, its rank, who has it, the ransom for a hostage.
- **By rank**: the reserve. **By game**: each game or run with all its places, the missing ones dark with why.
- **The old game's** pictures come last: not in the collection, only to look at or to delete.
- A picture opens large (zoom, pan), the others of its row one key or one swipe away, its buttons beside: hall, rooms, safe, trap,
  sell, delete. Selling is the shop's sale at the same price (`docs/encheres/RULES.md`): its trap goes with it. Deleting is for good, asked first, refused while the game under way needs it; its trap goes with it.

## Attacks
- Counted in finished games, never in time: one every 3 games, announced one game ahead with its force (30 to 115, growing
  with the attacks seen and the stars). None before the base was opened once, nor with fewer than 3 pictures out of the safe.
- **Risk** = force − 10 per wall level (5 levels: 60, 120, 200, 300, 420 coins) − 25 with guards (40 coins, for that attack
  only) − 15 with the guard − 10 with the stone lion; never under 5 % nor over 90 %.
- It gets through: one picture is lost, two one time in three, any rank, what is on show first seven times in ten.
- A finished game: a chess game over, a conquest or a sale over, a run of the floors over.

## Getting a picture back
- A lost picture is one stolen here or held by the chess. Winning a board of La conquête, or a boss of the floors, brings one
  back: the best of that rank or below, stolen ones first.
- One sale in two has a lost picture among its lots (`docs/encheres/RULES.md`). The chess hostages also have a ransom and the
  break-in (`docs/echecs/RULES.md`).
- A stolen picture is only on the state's `gone` list: its row and its file are never touched.

## Traps
D 150, C 250, B 400, A 600 coins, no S (the chess never take one). What they do: `docs/echecs/RULES.md`.

## Saving
`LadderGame.State` = `HomeBase` JSON (`{"kind":"base"`), one for both devices. No game tells the base anything: `BaseLedger.Settle`
counts the stored games again at each change of tab and handles what is new, so nothing is counted twice. Two bases made
before a first sync are merged into the oldest. A base saved before the museum is still read; an app from before the museum would
lose it on saving, so both devices are updated together.

Code: `HomeBase.cs` and `HomeBase.Museum.cs` = `HomeBase.kt` (compared by the last line of `heist-pc.txt`, `HeistTest`), `BaseLedger`, `LadderView.Base.cs`, `LadderView.Museum.cs`,
`BaseScreen.kt`, `MuseumScreen.kt`. Captures: `--screenshot Chess <png>`.
