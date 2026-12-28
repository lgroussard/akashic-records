// Balance simulator of « La vente aux enchères ».
//   dotnet run --project src/AkashicRecords.Auction.Sim                      every player and purse (20 000 sales a line)
//   dotnet run --project src/AkashicRecords.Auction.Sim -- fixture <file>    writes the lines AuctionTest.kt replays
using System.Text;
using AkashicRecords.Domain;

if (args is ["fixture", var path])
{
    File.WriteAllText(path, string.Join("\n", Enumerable.Range(0, 60).Select(i => (ulong)(1 + i * 7919L * 104729L)).Select(s => Script(s, AuctionSale.New(s)))
        .Concat(Enumerable.Range(1, 30).Select(i => (ulong)(i * 7907L * 104723L)).Select(s => "special|" + Script(s, AuctionSale.Special(s, Waiting(s)))))) + "\n", new UTF8Encoding(false));
    return;
}

const int Sales = 20000;
Console.WriteLine($"{"player",-10} {"purse",5} | {"won",5} {"S won",6} {"S paid",6} | {"spent",6} {"resale",6} {"worth",6} | {"S pushed",8} | rivals' purses when the S comes");
foreach (var purse in new[] { 150, 300, 500, 900 })
    foreach (var (name, play) in new (string, Action<AuctionSale, int>)[] { ("absent", Absent), ("naïf", Naive), ("patient", Patient), ("pousseur", Pusher), ("malin", Clever) })
    {
        double won = 0, s = 0, paid = 0, spent = 0, resale = 0, worth = 0, left = 0, sPrice = 0;
        for (var i = 0; i < Sales; i++)
        {
            var sale = AuctionSale.New((ulong)(i * 48611L + 5));
            while (!sale.IsOver)
            {
                if (sale.RankIndex(sale.Lot) == 4) left += sale.Purses.Sum();
                sale.Open();
                while (sale.Phase == AuctionSale.Bidding) play(sale, purse - sale.Spent);
                if (sale.RankIndex(sale.Lot) == 4) sPrice += sale.Results[^1].Price;
                sale.GoOn();
            }
            for (var l = 1; l <= AuctionSale.Lots; l++)
            {
                if (!sale.HasWon(l)) continue;
                won++;
                var rank = sale.RankIndex(l);
                resale += AuctionSale.Resale[rank];
                worth += AuctionSale.Worth[rank];
                if (rank == 4) { s++; paid += sale.Results[l - 1].Price; }
            }
            spent += sale.Spent;
        }
        Console.WriteLine($"{name,-10} {purse,5} | {won / Sales,5:0.00} {s / Sales,6:P0} {(s == 0 ? 0 : paid / s),6:0} | {spent / Sales,6:0} {resale / Sales,6:0} {worth / Sales,6:0} | {sPrice / Sales,8:0} | {left / Sales:0}");
    }

static void Absent(AuctionSale sale, int coins) => sale.Leave();

// Pays up to an average picture's worth, whatever the lot.
static void Naive(AuctionSale sale, int coins)
{
    if (sale.NextPrice <= 120 && sale.CanRaise(coins, false)) sale.RaiseBid(coins, false);
    else sale.Leave();
}

// Nothing before the second half, then everything on whatever may be the S.
static void Patient(AuctionSale sale, int coins)
{
    var seen = Enumerable.Range(1, sale.Results.Count).Any(l => sale.RankIndex(l) == 4);
    if (sale.Lot > 3 && !seen && sale.NextPrice <= 330 && sale.CanRaise(coins, false)) sale.RaiseBid(coins, false);
    else sale.Leave();
}

// As the patient one, but in the first half pushes whoever has a weakness for the lot, up to about half their purse.
static void Pusher(AuctionSale sale, int coins)
{
    if (sale.Lot > 3) { Patient(sale, coins); return; }
    var weak = sale.Vexed ? AuctionSale.Colonel : sale.Theme(sale.Lot);
    if (weak < 3 && sale.In[weak] && sale.NextPrice <= sale.Purses[weak] * 65 / 100 && sale.CanRaise(coins, false)) sale.RaiseBid(coins, false);
    else sale.Leave();
}

// Pushes a collector whose weakness is on sale, keeps the coins for the S, reads the miser.
static void Clever(AuctionSale sale, int coins)
{
    var ranks = Enumerable.Range(1, sale.Results.Count).Select(sale.RankIndex).ToList();
    var seen = ranks.Contains(4);
    var last = Enumerable.Range(sale.Lot, AuctionSale.Lots - sale.Lot + 1).Max(sale.RankIndex); // the best rank still to come: the set of ranks is known
    int limit;
    if (!seen && sale.Lot > 3)
    {
        var chance = 1.0 / (7 - sale.Lot);
        var miser = sale.MindOf(AuctionSale.Miser).SaysKeen ? 1.3 : 0.8; // only what the player hears
        limit = (int)(sale.Lot == 6 ? 330 : Math.Min(300, 100 + 200 * chance * miser));
    }
    else limit = seen ? AuctionSale.Worth[last] * 8 / 10 : 60;
    // Pushing: whoever has a weakness for the lot will answer, up to about half a purse.
    var weak = sale.Theme(sale.Lot);
    if (weak < 3 && sale.In[weak] && !seen) limit = Math.Max(limit, sale.Purses[weak] * 65 / 100);
    if (sale.Vexed && sale.In[1] && !seen) limit = Math.Max(limit, sale.Purses[1] * 65 / 100);
    if (sale.NextPrice <= limit && sale.CanRaise(coins, false)) sale.RaiseBid(coins, false);
    else sale.Leave();
}

// What waits for a special sale, told by its seed only: AuctionTest.kt makes the same.
static List<AuctionSale.Find> Waiting(ulong seed) => Enumerable.Range(0, 3 + (int)(seed % 7))
    .Select(i => new AuctionSale.Find("p" + i, "DCBAS"[(i * 3 + (int)(seed % 5)) % 5].ToString(), i % 4 == 3 ? "" : "Nom " + i)).ToList();

// The same scripted sale on both devices: a choice drawn from the move count, everything said and decided written down.
static string Script(ulong seed, AuctionSale sale)
{
    var said = new StringBuilder();
    var coins = 200 + (int)(seed % 700);
    for (var k = 0; !sale.IsOver; k++)
    {
        if (sale.Phase == AuctionSale.Show)
            said.Append(sale.Title(sale.Lot)).Append('/').Append(sale.Rank(sale.Lot)).Append('/').Append(string.Join("/", Enumerable.Range(0, 3).Select(sale.Words))).Append('/');
        if (sale.Phase == AuctionSale.Show) sale.Open();
        else if (sale.Phase == AuctionSale.Sold) sale.GoOn();
        else switch ((k * 7 + sale.Price / 10 + (int)(seed % 5)) % 6)
            {
                case 0 or 1 or 2 when sale.CanRaise(coins - sale.Spent, false): sale.RaiseBid(coins - sale.Spent, false); break;
                case 3 when sale.CanRaise(coins - sale.Spent, true): sale.RaiseBid(coins - sale.Spent, true); break;
                case 4: sale.Wait(); break;
                default: sale.Leave(); break;
            }
        foreach (var h in sale.Happened) said.Append(h.Who).Append(',').Append(h.What).Append(',').Append(h.Price).Append(';');
    }
    return seed + "|" + said + "|" + sale.ToJson();
}
