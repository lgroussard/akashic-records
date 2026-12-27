# La base

The tab « Base » of « Jeux »: where the collection is kept. Pictures on show help in the other games and are what thieves go
for. Written for this app, nothing is taken from another project.

## Three places
- **The wall**, 5 places: each picture on it gives a bonus. **The safe**, 3 places (up to 8: 100, 150, 200, 250, 300 coins):
  nothing in it can be stolen, by the attacks or at chess (except a trapped picture, at chess), nothing in it gives a bonus. **The reserve**: all the rest, no bonus, can be stolen.
- The bonus's kind is drawn from the file's name (fixed for each picture), its size from the rank (D 1, C 2, B 3, A 4, S 6 times):
  S picture's chance at chess +1 %, blobs of La conquête 2 % slower (60 % at most), clicks 4 % harder on the floors, 3 coins per
  finished game. Bonuses add up.

## Every picture
The base replaced the « Galerie » tab. Under the safe:
- **Lost pictures**: a dark tile each, its rank, who has it, the ransom for a hostage.
- **By rank**: the reserve. **By game**: each game or run with all its places, the missing ones dark with why.
- **The old game's** pictures come last: not in the collection, only to look at or to delete.
- A picture opens large (zoom, pan), the others of its row one key or one swipe away, its buttons beside: wall, safe, trap,
  sell, delete. Selling is the shop's sale at the same price (`docs/encheres/RULES.md`): its trap goes with it. Deleting is for good, asked first, refused while the game under way needs it; its trap goes with it.

## Attacks
- Counted in finished games, never in time: one every 3 games, announced one game ahead with its force (30 to 80, growing with
  the attacks seen). None before the base was opened once, nor with fewer than 3 pictures out of the safe.
- **Risk** = force − 10 per wall level (5 levels: 60, 120, 200, 300, 420 coins) − 25 with guards (40 coins, for that attack
  only); never under 5 % nor over 90 %.
- It gets through: one picture is lost, two one time in three, any rank, the wall first seven times in ten.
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
before a first sync are merged into the oldest.

Code: `HomeBase.cs` = `HomeBase.kt` (compared by the last line of `heist-pc.txt`, `HeistTest`), `BaseLedger`, `LadderView.Base.cs`,
`BaseScreen.kt`. Captures: `--screenshot Chess <png>`.
