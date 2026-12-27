# Les échecs à otages

A game of « Jeux », beside the 15 floors and La conquête. Real chess (FIDE rules) against the computer; every piece taken
opens a bit of a hidden picture. The engine is written from scratch with textbook techniques (alpha-beta, quiescence,
transposition table, null move): no dependency, nothing taken from another project.

## A series, five levels
- One setup (subject, people, what evolves) = a series: five levels, ranks D, C, B, A, S, one picture each, richer at each rank.
  Any level can be played at any time, as often as wanted. A new series brings five new pictures.
- White in the first game, black in the second, and so on.
- Never locked: chess is free, with an empty collection too, and does not wait for its picture (it shows up when ready, even
  after the win).

## Coins and picture
- A taken piece is worth pawn 1, knight 3, bishop 3, rook 5, queen 9, times the level (1 to 5), kept whatever the end.
- The picture is cut in 7 × 7 tiles: one opens per point of the piece taken (not multiplied), side by side when possible.
- **Checkmate**: the whole picture, won for good, and a bonus of 40, 80, 130, 200 or 300. A level already won still pays.
- **The S picture at every level**: a mate also has 5, 10, 20 or 40 % of chances (levels 1 to 4) to win the series' S picture;
  each miss adds its chance to the next, and so does the wall of the base. Level 5 wins it anyway.
- **Draw** (stalemate, same position three times, 50 moves each without a pawn move or a capture, not enough material): the
  coins of the pieces taken, no bonus, no picture, hostages stay.
- **Giving up** counts as a loss. A loss costs nothing more than the hostages already taken.

## Hostages
- When the computer takes a piece it may take a picture of the collection, of the piece's rank: pawn D, knight or bishop C,
  rook B, queen A (never S). A pawn: one time in four; the others: always. Three at most per game; none of that rank, nothing.
  Never a picture in the base's safe, unless it is trapped.
- Beating the level that holds them, or a stronger one, gives back all its hostages, those of older series too.
- **Ransom**: a hostage comes back at once for 20 (D), 50 (C), 100 (B) or 180 (A) coins, about twice what the shop pays.
- Other games bring some back too: `docs/base/RULES.md`.
- A hostage is only on the state's `gone` list: its row and its file are never touched. It shows as « en otage » in the gallery.

## The trap and the break-in
- A trap is bought in the base for a picture of rank D to A. The computer always takes a trapped picture first when it takes a
  piece of its rank; the picture is then a hostage like the others, the trap is spent and a **door opens**.
- After the game, won or not, the player enters the house: seen from above, 7 × 8 to 9 × 12 squares with the level, turn by turn.
  Inside: the trapped picture and up to two other hostages, the series' pictures not won yet up to one rank above the level, and
  the S one in the vault at the far end.
- The player moves one square (or waits), then the guards do. They are rooks, bishops and knights on fixed rounds and watch as
  they move, two squares far, not through walls. The squares lit are those they will watch next: ending there is being caught.
  The door is always safe.
- Each picture taken wakes one more guard, the vault's two. Leaving by the door keeps everything; **caught, everything is dropped**,
  the hostages stay hostages and the door is shut.
- Every house is checked when made: whichever picture is taken first, there is a way out with it.

## The computer
Same engine, same moves on both devices (work counted in positions, never in time; the draws come from the game's seed).

| Level | Looks ahead | Mistakes |
|---|---|---|
| 1 (D) | 1 half-move | one move in five at random, large error on the others |
| 2 (C) | 2 | medium error |
| 3 (B) | 3 | small error |
| 4 (A) | up to 5, 40 000 positions | none after the opening |
| 5 (S) | as deep as 600 000 positions allow | none after the opening |

It thinks on a background thread; leaving the screen stops it, coming back starts the same search again.

## Saving
`LadderGame.State` = `ChessRun` JSON (`{"kind":"chess"`): the moves of the game under way (replayed when read), the coins of the
finished ones, the levels won, the hostages, the open doors and the break-in (its seed and moves, replayed when read). `step` grows at each change: the further copy of two devices is kept.

Code: `ChessBoard.cs` (rules), `ChessEngine.cs`, `ChessRun.cs` = `Chess*.kt`, compared by `chess-pc.txt` (`ChessTest`; written again
with `ECRIRE_CHESS_PC=1` on the storage smoke test). The break-in: `Heist.cs` = `Heist.kt`, compared by
`heist-pc.txt` (`HeistTest`, written by the same command). Screens: `LadderView.Chess.cs`, `LadderView.Heist.cs`, `HeistView.cs`, `ChessScreen.kt`,
`HeistScreen.kt`. Captures:
`--screenshot Chess <png>` with `CONQUEST_PICTURE` set to any picture.
