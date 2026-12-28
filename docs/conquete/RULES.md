# La conquête

A board game of « Jeux », beside the 15 floors. The principle (cut an area with a line, away from moving enemies) is that of
the arcade game Qix; the code is written from scratch, nothing is taken from another project.

- **Five boards**, ranks D, C, B, A, S. Each hides a picture, richer at each rank. Same setup as the 15 floors (subject, people,
  what evolves, saved games), without allies nor weak points.
- **Drawing**: the player walks freely on what is taken. A step into the hidden part starts a line; back on taken ground, the
  line closes and every hidden part without a blob is won. Never across one's own line; shut in by it, the line is let go.
- **A blob touching the line** costs a life: the line goes, the player is back where it started, everything waits for the next
  move. Three lives a game; one comes back on each new board.
- **75 %** wins the board and its picture. Coins: 1 per % won, 3 per % of the biggest piece, 10 per life left.
- After a win: next board, or stop. Lost or stopped, the pictures and the coins won stay.
- **Pictures not won**: once the game is over they wait, hidden, for a special sale (`docs/encheres/RULES.md`).
- A board won brings back a lost picture of its rank or below (`docs/base/RULES.md`); some pictures on the wall of the base slow
  the blobs.
- **Blobs**: 1, 2, 3, 3, 4 at 9, 10, 11, 13.5, 15 cells a second (the player: 24), on 60 × 60 cells. Tunable in `ConquestBoard.Levels`.
- **Coins** are counted from every game's wins (nothing stored apart), so two devices always agree.
- **Pictures**: the 15 sentences of the usual question are written once; the boards take those of floors 1, 5, 8, 12 and 15. The
  board played, then every other one, are made ahead. Asked from the phone, the PC goes on alone, phone closed or not (`GameSeries`).
- **Saving**: `LadderGame.State` = `ConquestRun` JSON (starts with `{"kind":"conquest"`), so no table changed. A board under way is
  not kept: it starts again with the lives left.

Code: `Conquest.cs` = `Conquest.kt` (compared move for move: `ConquestTest`, `conquete-pc.txt`), `LadderView.Conquest.cs`,
`ConquestScreen.kt`. Captures: `--screenshot Conquest <png>` with `CONQUEST_PICTURE` set to any picture.
