using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// « La vente aux enchères » (docs/encheres/RULES.md): six veiled lots, one player against three collectors with a purse for
/// the whole sale. This is a game's saved state (LadderGame.State as JSON) and all its rules. Turn by turn, whole numbers
/// only, every chance drawn from the seed: same choices, same sale. Between two choices the player never holds the bid (it is
/// answered at once, or the lot is sold), so what is written is always really spent. Pure; the phone's Auction.kt is the
/// same line for line.
/// </summary>
public sealed class AuctionSale
{
    public const string Kind = "auction";
    public const string Mark = GameState.Start + Kind + "\"";
    public const int Lots = 6, Rivals = 3;
    /// <summary>Who holds the bid or bought a lot: a collector (0..2), the player, or nobody.</summary>
    public const int Baroness = 0, Colonel = 1, Miser = 2, Me = 3, Nobody = -1;
    /// <summary>Show: the lot is on its easel, nothing is bid; Bid: the player's turn; Sold: the hammer fell; Over.</summary>
    public const string Show = "show", Bidding = "bid", Sold = "sold", Over = "over";

    public const int Raise = 1, Jump = 2, Out = 3, Hammer = 4;
    /// <summary>What just happened, for the screens (not saved): someone raised, jumped, gave up, or the hammer fell.</summary>
    public readonly record struct Happening(int Who, int What, int Price);
    public readonly record struct Result(int Buyer, int Price);
    /// <summary>What a collector has in mind for the lot shown: their limit, and whether they talk as if they wanted it.</summary>
    public readonly record struct Mind(int Limit, bool SaysKeen);

    public static readonly int[] StartPurses = { 340, 310, 280 };
    /// <summary>What a picture is worth to the collectors, and what the shop gives the player for one, by rank D to S.</summary>
    public static readonly int[] Worth = { 30, 60, 110, 190, 320 }, Resale = { 10, 25, 50, 90, 160 };

    public ulong Seed { get; private set; }
    public int Twist { get; private set; }
    public int Lot { get; private set; } = 1;
    public string Phase { get; private set; } = Show;
    public int Moves { get; private set; }
    public int[] Purses { get; private set; } = (int[])StartPurses.Clone();
    public int[] Limits { get; private set; } = new int[Rivals];
    public bool[] In { get; private set; } = new bool[Rivals];
    public int Price { get; private set; }
    public int Holder { get; private set; } = Nobody;
    /// <summary>The player took the last lot from under the colonel's nose.</summary>
    public bool Vexed { get; private set; }
    public List<Result> Results { get; } = new();
    public List<Happening> Happened { get; } = new();

    public bool IsOver => Phase == Over;
    public int Spent => Results.Where(r => r.Buyer == Me).Sum(r => r.Price);

    /// <summary>A lot that is one of the player's lost pictures (HomeBase.Missing), and its ImagePath; 0 and "" without one.</summary>
    public int LentLot { get; private set; }
    public string Lent { get; private set; } = "";

    /// <summary>A special sale's lots, in order: pictures of finished conquests that were never won, or lots nobody bought, each
    /// with its rank and its name there. Empty for an ordinary sale. Nothing is made by the AI for such a sale.</summary>
    public readonly record struct Find(string Path, string Rank, string Title);
    public List<Find> Finds { get; } = new();
    public bool IsSpecial => Finds.Count > 0;
    /// <summary>How many lots this sale has.</summary>
    public int Count => IsSpecial ? Finds.Count : Lots;
    public const int MostFinds = 3;
    /// <summary>When this special sale opened (Unix time, seconds; HomeBase.SaleOpens).</summary>
    public long Began { get; private set; }

    /// <summary>A special sale: three lots at most among the pictures waiting, the best one last.</summary>
    public static AuctionSale Special(ulong seed, IReadOnlyList<Find> waiting, long now = 0)
    {
        var sale = new AuctionSale { Seed = seed & 0x1FFFFFFFFFFFFF, Began = now };
        var all = waiting.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        for (var i = 0; i < MostFinds && all.Count > 0; i++)
        {
            var at = sale.Draw(50 + i, all.Count);
            sale.Finds.Add(all[at]);
            all.RemoveAt(at);
        }
        var best = 0;
        for (var i = 1; i < sale.Finds.Count; i++) if (IndexOf(sale.Finds[i].Rank) > IndexOf(sale.Finds[best].Rank)) best = i;
        if (sale.Finds.Count > 0) (sale.Finds[best], sale.Finds[^1]) = (sale.Finds[^1], sale.Finds[best]);
        return sale;
    }

    /// <summary>A picture a collector took home from a sale.</summary>
    public readonly record struct HeldPicture(string Path, string Rank, string Title, int Who);

    /// <summary>The pictures of an ordinary sale the player did not get: with the collector who bought each, or with nobody (unsold,
    /// or left behind by going home): those wait for a special sale. Without the lost picture lent to the sale, which can be found
    /// elsewhere. `path` and `written` say a lot's picture ("" without one) and its written title.</summary>
    public List<HeldPicture> Left(Func<int, string> path, Func<int, string> written)
    {
        var left = new List<HeldPicture>();
        if (IsSpecial) return left;
        for (var lot = 1; lot <= (IsOver ? Lots : Results.Count); lot++)
            if (lot != LentLot && !HasWon(lot) && path(lot) is { Length: > 0 } picture)
                left.Add(new HeldPicture(picture, Rank(lot), Title(lot, written(lot)), lot <= Results.Count ? Results[lot - 1].Buyer : Nobody));
        return left;
    }

    /// <summary>What the collectors hold, from every game's state: bought in a special sale or in an ordinary one (`left`, from
    /// <see cref="Left"/>), and not taken back since.</summary>
    public static List<HeldPicture> HeldIn(IReadOnlyCollection<string> states, IEnumerable<HeldPicture>? left = null)
    {
        var back = states.SelectMany(s => GameState.Found(s).Concat(GameState.Gone(s))).ToHashSet(StringComparer.Ordinal);
        var held = new SortedDictionary<string, HeldPicture>(StringComparer.Ordinal);
        foreach (var one in left ?? []) if (one.Who is >= 0 and < Rivals && !back.Contains(one.Path)) held[one.Path] = one;
        foreach (var sale in states.Select(FromJson).OfType<AuctionSale>().Where(s => s.IsSpecial).OrderBy(s => s.Began).ThenBy(s => s.Seed))
            for (var i = 0; i < sale.Results.Count; i++)
                if (sale.Results[i].Buyer is >= 0 and < Rivals && !back.Contains(sale.Finds[i].Path))
                    held[sale.Finds[i].Path] = new HeldPicture(sale.Finds[i].Path, sale.Finds[i].Rank, sale.Title(i + 1), sale.Results[i].Buyer);
        return held.Values.ToList();
    }

    private static int IndexOf(string rank) => Math.Clamp("DCBAS".IndexOf(rank, StringComparison.Ordinal), 0, 4);

    /// <summary>A new sale. One time in two, a lost picture is among the lots, in the place of the one of its rank.</summary>
    public static AuctionSale New(ulong seed, IReadOnlyList<(string Path, string Rank)>? lost = null)
    {
        var sale = new AuctionSale { Seed = seed & 0x1FFFFFFFFFFFFF, Twist = (int)(seed % (ulong)LadderPrompts.Twists.Length) };
        if (lost is not { Count: > 0 } || sale.Draw(40, 2) != 0) return sale;
        var (path, rank) = lost.OrderBy(l => l.Path, StringComparer.Ordinal).ElementAt(sale.Draw(41, lost.Count));
        sale.LentLot = Enumerable.Range(1, Lots).First(l => sale.Rank(l) == rank);
        sale.Lent = path;
        return sale;
    }

    // ------------------------------------------------------------------ what the seed decides

    // A number below n for a place of the sale (SplitMix64's mixing of the seed and the place).
    private int Draw(int place, int n)
    {
        var z = Seed + (ulong)(place + 1) * 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (int)((z >> 11) % (ulong)n);
    }

    /// <summary>The floors (LadderShot.Stage) of the six lots: two D, then one of each rank; the S never in the first half.</summary>
    public int[] Stages()
    {
        if (IsSpecial) return Enumerable.Range(LadderMath.Stages + 1, Count).ToArray(); // places of its own: these pictures are other games'
        var others = new List<int> { 1, 2, 5, 8, 12 };
        for (var i = 4; i > 0; i--)
        {
            var j = Draw(i, i + 1);
            (others[i], others[j]) = (others[j], others[i]);
        }
        others.Insert(3 + Draw(9, 3), 15);
        return others.ToArray();
    }

    public int Stage(int lot) => Stages()[lot - 1];
    public static int RankOfStage(int stage) => LadderPrompts.RankOf(stage);
    public int RankIndex(int lot) => IsSpecial ? IndexOf(Finds[lot - 1].Rank) : RankOfStage(Stage(lot));
    public string Rank(int lot) => LadderPrompts.Ranks[RankIndex(lot)].Letter;

    /// <summary>The auctioneer's titles (theme × 6 + number): a theme for each collector's weakness and one for nobody's; each
    /// theme at least once in a sale. They say nothing of the rank.</summary>
    public int[] Titles()
    {
        var themes = new[] { 0, 1, 2, 3, Draw(20, 4), Draw(21, 4) };
        for (var i = 5; i > 0; i--)
        {
            var j = Draw(22 + i, i + 1);
            (themes[i], themes[j]) = (themes[j], themes[i]);
        }
        var used = new int[4];
        return themes.Select(t => t * 6 + (Draw(30 + t, 6) + used[t]++) % 6).ToArray();
    }

    public int Theme(int lot) => Titles()[lot - 1] / 6;
    /// <summary>The title of a lot: the one written after its picture (LadderPrompts.LotTitle), else the auctioneer's own.</summary>
    public string Title(int lot, string written = "") => written.Length > 0 ? written : IsSpecial && Finds[lot - 1].Title.Length > 0 ? Finds[lot - 1].Title : AuctionTexts.Titles[Titles()[lot - 1]];
    public string Origin(int lot) => AuctionTexts.Origins[Theme(lot)];

    /// <summary>What a collector thinks of the lot shown (before anything is bid).</summary>
    public Mind MindOf(int who)
    {
        var at = 100 * Lot + 20 * who;
        var rank = RankIndex(Lot);
        // The eye: the miser's is good, the baroness's fair, the colonel has none.
        var roll = Draw(at, 100);
        var guess = who == Colonel ? Draw(at + 1, 5) : roll < (who == Miser ? 70 : 45) ? rank : Draw(at + 1, 2) == 0 ? rank - 1 : rank + 1;
        guess = Math.Clamp(guess, 0, 4);
        var limit = Worth[guess] * (85 + Draw(at + 2, 41)) / 100;
        var bluff = guess <= 1 && Draw(at + 3, 100) < (who == Miser ? 45 : 25);
        if (bluff) limit = limit * 2;
        // They keep something for later, until the last lot; but a weakness, or a hurt pride, forgets everything.
        var share = Lot >= Count ? 100 : Lot > Count / 2 ? 75 : 50;
        limit = Math.Min(limit, Purses[who] * share / 100);
        if (Theme(Lot) == who || (who == Colonel && Vexed)) limit = Math.Max(limit, Purses[who] * (55 + Draw(at + 5, 41)) / 100);
        var keen = limit >= 90;
        // The baroness says the contrary, the colonel wants everything, the miser is honest unless he bluffs or hides.
        var says = who == Baroness ? !keen : who == Colonel || bluff || (keen && Draw(at + 4, 100) >= 25);
        return new Mind(limit, says);
    }

    /// <summary>The collector's words about the lot shown.</summary>
    public string Words(int who) => who == Colonel && Vexed
        ? AuctionTexts.VexedWords[Draw(100 * Lot + 17, AuctionTexts.VexedWords.Length)]
        : AuctionTexts.Words[who * 2 + (MindOf(who).SaysKeen ? 1 : 0)][Draw(100 * Lot + 20 * who + 10, 4)];

    // ------------------------------------------------------------------ the bidding

    public static int StepAt(int price) => price < 100 ? 10 : price < 200 ? 20 : 30;
    /// <summary>The price of a plain raise, and of a jump.</summary>
    public int NextPrice => Holder == Nobody ? 10 : Price + StepAt(Price);
    public int JumpPrice => Holder == Nobody ? 40 : Price + 3 * StepAt(Price);

    /// <summary>Whether the player may raise with these coins.</summary>
    public bool CanRaise(int coins, bool jump) => Phase == Bidding && Holder != Me && (jump ? JumpPrice : NextPrice) <= coins;

    /// <summary>Whether waiting makes sense: another collector than the holder is still there.</summary>
    public bool OthersIn => Enumerable.Range(0, Rivals).Any(r => In[r] && r != Holder);

    /// <summary>The bidding opens; the collectors speak first.</summary>
    public void Open()
    {
        if (Phase != Show) return;
        Begin();
        for (var r = 0; r < Rivals; r++) { Limits[r] = MindOf(r).Limit; In[r] = true; }
        Price = 0;
        Holder = Nobody;
        Phase = Bidding;
        Round();
    }

    public void RaiseBid(int coins, bool jump)
    {
        if (!CanRaise(coins, jump)) return;
        Begin();
        var price = jump ? JumpPrice : NextPrice;
        // Her pride, his nerves.
        if (Holder == Baroness) Limits[Baroness] = Math.Min(Purses[Baroness], Limits[Baroness] + (jump ? 40 : 15));
        if (jump) Limits[Miser] = Limits[Miser] * 85 / 100;
        Price = price;
        Holder = Me;
        Happened.Add(new Happening(Me, jump ? Jump : Raise, price));
        Round();
        if (Holder == Me) Close();
    }

    /// <summary>A round without the player, who stays; without any raise the lot is sold.</summary>
    public void Wait()
    {
        if (Phase != Bidding) return;
        Begin();
        if (!Round()) Close();
    }

    /// <summary>The player leaves the lot: the collectors settle it.</summary>
    public void Leave()
    {
        if (Phase != Bidding) return;
        Begin();
        while (Round()) { }
        Close();
    }

    private void Begin()
    {
        Moves++;
        Happened.Clear();
    }

    // Each collector once: raise or give up. True when someone raised.
    private bool Round()
    {
        var raised = false;
        var first = (Lot + Price / 10) % Rivals;
        for (var i = 0; i < Rivals; i++)
        {
            var r = (first + i) % Rivals;
            if (!In[r] || Holder == r) continue;
            if (NextPrice > Limits[r])
            {
                In[r] = false;
                Happened.Add(new Happening(r, Out, 0));
                continue;
            }
            var jump = r == Colonel && JumpPrice <= Limits[r]; // he charges
            Price = jump ? JumpPrice : NextPrice;
            Holder = r;
            Happened.Add(new Happening(r, jump ? Jump : Raise, Price));
            raised = true;
        }
        return raised;
    }

    private void Close()
    {
        if (Holder == Nobody) Price = 0;
        if (Holder is >= 0 and < Rivals) Purses[Holder] -= Price;
        Vexed = Holder == Me;
        Results.Add(new Result(Holder, Price));
        Happened.Add(new Happening(Holder, Hammer, Price));
        Phase = Sold;
    }

    public void GoOn()
    {
        if (Phase != Sold) return;
        Begin();
        if (Lot >= Count) { Phase = Over; return; }
        Lot++;
        Price = 0;
        Holder = Nobody;
        Phase = Show;
    }

    /// <summary>The player goes home; never in the middle of a lot. In a special sale the collectors settle what is left between them,
    /// as they do when the player never came.</summary>
    public void Stop()
    {
        if (Phase is not (Show or Sold)) return;
        while (IsSpecial && Phase != Over)
        {
            if (Phase == Show) Open();
            else if (Phase == Bidding) Leave();
            else GoOn();
        }
        if (Phase == Over) return;
        Begin();
        Phase = Over;
    }

    // ------------------------------------------------------------------ pictures, saving

    /// <summary>The lot whose picture is to be made next (the one shown, then every one after it), or 0.</summary>
    public int NextPicture(IReadOnlyCollection<int> stagesMade)
    {
        if (IsOver || IsSpecial) return 0;
        for (var l = Lot; l <= Lots; l++) if (l != LentLot && !stagesMade.Contains(Stage(l))) return l;
        return 0;
    }

    public bool HasWon(int lot) => lot <= Results.Count && Results[lot - 1].Buyer == Me;

    /// <summary>Whether the hammer fell on the lot with this picture.</summary>
    public bool IsPlayed(int stage) => Array.IndexOf(Stages(), stage) < Results.Count;

    /// <summary>The further copy of two devices is the one kept.</summary>
    public static bool IsAhead(AuctionSale a, AuctionSale b) => a.Seed == b.Seed && a.Moves > b.Moves;

    public string ToJson()
    {
        static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        static string L(IEnumerable<int> v) => "[" + string.Join(",", v.Select(x => N(x))) + "]";
        static string S(string v) => System.Text.Json.JsonSerializer.Serialize(v);
        IEnumerable<int> Won() => Enumerable.Range(1, Results.Count).Where(HasWon);
        return Mark + ",\"v\":1,\"seed\":" + N((long)Seed) + ",\"twist\":" + N(Twist) + ",\"lot\":" + N(Lot) + ",\"phase\":\"" + Phase + "\",\"moves\":" + N(Moves)
               + ",\"purses\":" + L(Purses) + ",\"limits\":" + L(Limits) + ",\"in\":" + L(In.Select(x => x ? 1 : 0)) + ",\"price\":" + N(Price)
               + ",\"holder\":" + N(Holder) + ",\"vexed\":" + N(Vexed ? 1 : 0) + ",\"results\":[" + string.Join(",", Results.Select(r => L(new[] { r.Buyer, r.Price })))
               + "]" + (LentLot == 0 ? "" : ",\"lentLot\":" + N(LentLot) + ",\"lent\":" + System.Text.Json.JsonSerializer.Serialize(Lent)) + (IsSpecial ? ",\"began\":" + N(Began) + ",\"finds\":[" + string.Join(",", Finds.Select(f => "[" + S(f.Path) + "," + S(f.Rank) + "," + S(f.Title) + "]")) + "],\"found\":[" + string.Join(",", Won().Select(l => S(Finds[l - 1].Path))) + "]" : "")
               + ",\"coins\":" + N(-Spent) + ",\"won\":" + (IsSpecial ? "[]" : L(Won().Select(Stage))) + "}"; // what every game says (GameState)
    }

    public static AuctionSale? FromJson(string? json)
    {
        if (json is null || !json.StartsWith(Mark, StringComparison.Ordinal)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            int[] Three(string name) => Enumerable.Range(0, Rivals).Select(i => r.GetProperty(name)[i].GetInt32()).ToArray();
            var phase = r.GetProperty("phase").GetString();
            var sale = new AuctionSale
            {
                Seed = (ulong)r.GetProperty("seed").GetInt64(), Twist = r.GetProperty("twist").GetInt32(),
                Lot = Math.Clamp(r.GetProperty("lot").GetInt32(), 1, Lots), Phase = phase is Bidding or Sold or Over ? phase : Show,
                Moves = r.GetProperty("moves").GetInt32(), Purses = Three("purses"), Limits = Three("limits"), In = Three("in").Select(x => x != 0).ToArray(),
                Price = r.GetProperty("price").GetInt32(), Holder = Math.Clamp(r.GetProperty("holder").GetInt32(), Nobody, Me), Vexed = r.GetProperty("vexed").GetInt32() != 0,
            };
            if (r.TryGetProperty("lentLot", out var lent)) (sale.LentLot, sale.Lent) = (Math.Clamp(lent.GetInt32(), 0, Lots), r.GetProperty("lent").GetString() ?? "");
            if (r.TryGetProperty("began", out var began)) sale.Began = began.GetInt64();
            if (r.TryGetProperty("finds", out var finds))
                foreach (var f in finds.EnumerateArray()) sale.Finds.Add(new Find(f[0].GetString() ?? "", f[1].GetString() ?? "", f[2].GetString() ?? ""));
            sale.Lot = Math.Min(sale.Lot, sale.Count);
            foreach (var x in r.GetProperty("results").EnumerateArray()) sale.Results.Add(new Result(Math.Clamp(x[0].GetInt32(), Nobody, Me), x[1].GetInt32()));
            return sale;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException) { return null; }
    }
}

/// <summary>A picture of the collection sold to the shop: one game of its own kind for each, never changed afterwards, so two
/// devices selling at the same time lose nothing. The file stays; the picture is out of the collection (« gone »).</summary>
public static class AuctionResale
{
    public const string Kind = "resale";

    public static int Price(string rank) => AuctionSale.Resale[Math.Clamp("DCBAS".IndexOf(rank, StringComparison.Ordinal), 0, 4)];

    public static string ToJson(string imagePath, int coins) =>
        GameState.Start + Kind + "\",\"coins\":" + coins.ToString(CultureInfo.InvariantCulture) + ",\"won\":[],\"gone\":[" + System.Text.Json.JsonSerializer.Serialize(imagePath) + "]}";
}
