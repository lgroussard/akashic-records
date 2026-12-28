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
- **The rank is told when the hammer falls.** A lot won is unveiled and joins the collection. A lot lost stays under its cloth.
- One sale in two, a **lost picture** of the player (stolen from the base or held by the chess, `docs/base/RULES.md`) takes the
  place of the lot of its rank, under the title « Une de tes images perdues ». Bought, it goes back to the collection; it is not
  made by the AI, and lost it can still be found elsewhere.
- The first bid is 10. A raise adds 10 below 100, 20 below 200, 30 above. « Frapper fort » adds three raises at once.
- The player speaks after the collectors: **raise**, **hit hard**, **wait** (a round without them; if nobody raises the lot
  is sold), or **let go** (the collectors settle it). If nobody answers the player's bid, the lot is theirs.
- After any lot: go on, or go home. The pictures won stay.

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
  a small game of kind `resale` (`coins`, `gone`), never changed afterwards. The file is not deleted; the picture leaves the
  collection and its place in the base (« Par partie ») stays dark.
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
  then `AuctionTest` replays those 60 sales on the phone's engine.
- Screens: `LadderView.Auction.cs`, `AuctionScreen.kt`. Pictures: `LadderWorker.Auction.cs`, `LadderJobs.kt` (every lot, in
  the order of the sale). A lot opens only when its picture is ready.
- `LadderGame.State` = `AuctionSale` JSON (starts with `{"kind":"auction"`): no table changed.
- Captures: `--screenshot Auction <png>` with `CONQUEST_PICTURE` set to any picture.
