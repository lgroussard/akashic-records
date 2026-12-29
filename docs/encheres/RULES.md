# La vente aux enchères

A game of « Jeux », beside the 15 floors and « La conquête »: tab « Enchères ». An ordinary ascending auction; the rules,
the collectors, their words and drawings were written for this app, nothing is taken from another project.

## A sale

- **Six lots**, veiled: two pictures of rank D, one C, one B, one A, one S, in an order drawn from the seed. The S is never
  in the first three. The ranks still to be sold are always shown.
- The player knows a **title**, written by the AI after the sentence its picture is made from: about the main subject as it is seen there,
  never the rank (the AI is not told it). Without an answer, or in a sale begun before, a fixed title is used.
- They also know **where the lot was found** (château, caserne, cuisine, grenier): a collector's weakness, or nobody's. Every
  place comes at least once.
- **The rank is told when the hammer falls.** A lot won is unveiled and joins the collection. A lot lost stays under its cloth:
  whoever bought it keeps it, as in a special sale (`AuctionSale.Left`, « Chez les collectionneurs » below). A lot nobody bought, or left
  behind by going home with its picture made, waits for a special sale. This counts for the sales played before the rule too.
- One sale in two, a **lost picture** of the player (stolen from the base or held by the chess, `docs/base/RULES.md`) takes the
  place of the lot of its rank, under the title « Une de tes images perdues ». Bought, it goes back to the collection; it is not
  made by the AI, and lost it can still be found elsewhere.
- The first bid is 10. A raise adds 10 below 100, 20 below 200, 30 above. « Frapper fort » adds three raises at once.
- The player speaks after the collectors: **raise**, **hit hard**, **wait** (a round without them; if nobody raises the lot
  is sold), or **let go** (the collectors settle it). If nobody answers the player's bid, the lot is theirs.
- After any lot: go on, or go home. The pictures won stay.

## The special sales

- A conquest ended without all its pictures leaves those of the boards not won; an ordinary sale, the lots nobody bought. Someone finds them, and sells them: a **special sale**,
  never tied to a conquest just lost.
- **Real hours, that vary.** The first opens as soon as a picture waits; the others 20 to 60 hours after the last one closed. Each stays
  open 6 to 14 hours. The hours are kept in the base's state (`HomeBase.SaleOpens`, `SaleCloses`) and drawn from its seed: same on both
  devices. The tab says when one is open, or when the next one comes. No notification.
  **« Planning »** lists the sales to come, five at most, with the pictures that wait now (`HomeBase.Upcoming`). An hour told does
  not move, whether the sales before it are gone to or missed; new pictures only add sales after them. With no picture left the
  planning is empty, and starts again with the next one found.
- **Three lots at most**, drawn by the seed among all that wait, whatever their ranks; **the best one comes last**. Their title is the
  picture's name in its conquest. The collectors, the purses and the bidding are those of any sale. Nothing is made by the AI.
- A lot bought joins the collection, at its place in its conquest or its sale (« Par partie »).
- **Missed**: the collectors bid without the player (`AuctionSale.Stop`), counted at the next `BaseLedger.Settle`. Going home early
  settles the lots left the same way. A lot nobody bought waits for another special sale.
- **What a collector bought stays with them**, in a special sale or an ordinary one (`AuctionSale.HeldIn`), « Chez les collectionneurs »: rank
  and title, never the picture; the six best of each first. Two ways to get it back:
  - **the ransom**, one and a half times the chess's: 30 (D), 75 (C), 150 (B), 270 (A), 480 (S);
  - **a break-in** (`Raid`, the house and rules of `docs/echecs/RULES.md`): as hard as the best picture there, up to four of them inside;
    30 coins of tools per level, paid at each try. Caught, or out empty-handed: the pictures stay there, and it can be tried again.
- Saved as any sale, with `began`, `finds` (path, rank, title of each lot) and `found` (the paths bought, for the collection:
  `GameState`). A ransom and a break-in are games of their own kind, with their own `found`. An app from before them takes such a
  sale for an ordinary one: both devices are updated together. A special sale does not count as a finished game.
- Known limit: a special sale gone to on two devices before they sync may sell the same picture twice.

## The three collectors

Each has one purse for the whole sale (340, 310, 280), always visible. This is the heart of the game: what they pay for
an ugly picture is missing when the S comes.

| | Eye | Weakness | Talk | Reaction |
|---|---|---|---|---|
| La Baronne de Pincebec | right 45 %, else one rank off | found in a château | always the contrary of what she thinks | outbid while she leads, her limit grows by 15 (40 when hit hard) |
| Le Colonel Tambourin | none | found in a caserne | wants everything | raises by three steps when he can; loses his head for the lot after one the player took |
| Maître Grippesou | right 70 % | found in a cuisine | honest, but hides one good lot in four | hit hard, his limit falls by 15 % |

- **Limit** for a lot: what the guessed rank is worth (30, 60, 110, 190, 320), more or less 15 to 25 %, at most half the
  purse in the first half, three quarters in lots 4 and 5, everything for the last.
- **Bluff**: on a D or a C, 25 % of the time (Grippesou 45 %) the limit doubles.
- **Weakness** (or the vexed colonel): the limit is at least 55 to 95 % of the purse, whatever the rank.

## Coins

- They come from the other games and from the shop; no daily gift, no real money. A bid never exceeds the purse.
- Every choice is saved before it is shown. Between two choices the player never holds the bid: `coins` is exactly minus
  what was paid. The seed decides every chance, so leaving and coming back changes nothing.
- **The shop** buys any picture of the common collection: 10, 25, 50, 90, 160 from D to S, after a confirmation; the base sells the same way. Each sale is
  a small game of kind `resale` (`coins`, `gone`), never changed afterwards. The picture and its file are deleted for good
  (2026-12-29; those sold before keep their file, their place dark). Refused while the run under way needs the picture, as deleting.
- Known limit: the same picture sold on two devices before they sync is paid twice.

## Balance

`dotnet run --project src/AkashicRecords.Auction.Sim -c Release`, 20 000 sales a line (2026-12-26):

```
player     purse |   won  S won S paid |  spent resale  worth | S pushed | rivals' purses when the S comes
absent       150 |  0.00    0 %      0 |      0      0      0 |      130 | 505
naïf         150 |  0.94    8 %    113 |     90     34     76 |      133 | 463
patient      150 |  0.44   12 %    127 |     51     27     57 |      152 | 502
pousseur     150 |  0.59   16 %    120 |     66     36     77 |      139 | 443
malin        150 |  0.77   15 %    121 |     81     43     92 |      138 | 444
absent       300 |  0.00    0 %      0 |      0      0      0 |      130 | 505
naïf         300 |  1.27    9 %    113 |    125     44    100 |      139 | 459
patient      300 |  1.08   37 %    206 |    200     85    177 |      188 | 556
pousseur     300 |  1.30   35 %    163 |    202     87    183 |      155 | 458
malin        300 |  1.43   32 %    129 |    181     89    190 |      147 | 438
absent       500 |  0.00    0 %      0 |      0      0      0 |      130 | 505
naïf         500 |  1.28    9 %    113 |    126     45    101 |      139 | 459
patient      500 |  1.62   66 %    219 |    323    141    291 |      216 | 594
pousseur     500 |  1.87   61 %    197 |    334    142    296 |      191 | 492
malin        500 |  1.80   51 %    149 |    244    127    267 |      167 | 442
absent       900 |  0.00    0 %      0 |      0      0      0 |      130 | 505
naïf         900 |  1.28    9 %    113 |    126     45    101 |      139 | 459
patient      900 |  1.93   96 %    233 |    406    189    387 |      236 | 598
pousseur     900 |  2.30   92 %    221 |    445    196    406 |      225 | 510
malin        900 |  1.95   64 %    171 |    281    148    310 |      178 | 444
```

- *naïf* pays up to 120 for anything; *patient* keeps everything for the S; *pousseur* does too, but first pushes whoever has
  a weakness for the lot; *malin* pushes, and stops at a fair price.
- Pushing the collectors early makes the S clearly cheaper, and a rich player does not win everything for nothing.
- Reselling all one wins gives back about half of what was paid: the shop is no money machine. A good sale costs about one game of
  « La conquête ».

## Code

- Rules: `Auction.cs` = `Auction.kt`, words and faces: `AuctionTexts.cs` = `AuctionTexts.kt`. After a change:
  `dotnet run --project src/AkashicRecords.Auction.Sim -- fixture android/app/src/test/resources/ladder/encheres-pc.txt`,
  then `AuctionTest` replays those 60 sales, and 30 special ones, on the phone's engine.
- Screens: `LadderView.Auction.cs`, `AuctionScreen.kt`. Pictures: `LadderWorker.Auction.cs`, `LadderJobs.kt` (every lot, in
  the order of the sale). A lot opens only when its picture is ready.
- `LadderGame.State` = `AuctionSale` JSON (starts with `{"kind":"auction"`): no table changed.
- Captures: `--screenshot Auction <png>` with `CONQUEST_PICTURE` set to any picture.
