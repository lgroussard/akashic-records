namespace AkashicRecords.Domain;

/// <summary>
/// The house beside the museum, the reserve's size, and the characters who step out of their frames. Nothing here has an end: each
/// step opens the next, dearer one. The phone's HomeBase.kt has the same: change both.
/// </summary>
public sealed partial class HomeBase
{
    public const int LooksNeeded = 3, ThemePrice = 250;

    /// <summary>How someone is in one room: what they say there (D to S), and whether the AI gave it their voice.</summary>
    public sealed class Look
    {
        public int Room { get; init; }
        public string[] Lines { get; set; } = new string[5];
        public bool Voiced { get; set; }
    }

    /// <summary>A character out of their frames: they have a bedroom in the house and walk about the rooms they have a look for.</summary>
    public sealed class Companion
    {
        public string Key { get; init; } = "";
        public string Name { get; init; } = "";
        /// <summary>What the player says of them, for the AI that writes their lines.</summary>
        public string About { get; set; } = "";
        public List<Look> Looks { get; } = new();
    }

    /// <summary>The theme of each room, "" for none.</summary>
    public List<string> Themes { get; } = new();
    /// <summary>The house's level: a bedroom each, more places to buy in the safe, higher walls, three more rooms for the museum.</summary>
    public int House { get; private set; } = 1;
    /// <summary>Places the reserve got the first time it was counted, for what was already there. −1: not counted yet.</summary>
    public int Shelves { get; private set; } = -1;
    public List<Companion> People { get; } = new();

    // ------------------------------------------------------------------ what holds what

    public int RoomsAllowed => 1 + 3 * House;
    public int SafeAllowed => 5 + 3 * House;
    public int WallsAllowed => 3 + 4 * House;
    public int Bedrooms => House;
    /// <summary>The house never goes past the museum: as many levels as it has rooms.</summary>
    public int HousePrice => House < Rooms.Count ? 300 * House * (House + 1) : 0;
    /// <summary>What the reserve holds: more with each room and each enlarging.</summary>
    public int Capacity => 40 + 10 * Rooms.Count + 2 * Levels.Sum() + Math.Max(0, Shelves);

    public bool BuyHouse(int coins)
    {
        if (!Pay(HousePrice, coins)) return false;
        House++;
        return true;
    }

    /// <summary>The pictures waiting in crates, the newest ones when the reserve is full: they can be sold or put in the safe, not shown.</summary>
    public HashSet<string> Crates(IReadOnlyList<CollectedPicture> collection)
    {
        if (Shelves < 0) return new HashSet<string>();
        var placed = Placed();
        return collection.Where(p => !placed.Contains(p.Shot.ImagePath)).OrderBy(p => p.Shot.CreatedAt).ThenBy(p => p.Shot.ImagePath, StringComparer.Ordinal)
            .Skip(Capacity).Select(p => p.Shot.ImagePath).ToHashSet(StringComparer.Ordinal);
    }

    private HashSet<string> Placed()
    {
        var placed = new HashSet<string>(Wall, StringComparer.Ordinal);
        placed.UnionWith(Safe);
        foreach (var room in Rooms) placed.UnionWith(room);
        return placed;
    }

    /// <summary>Hangs the best sets again in every room, the largest first; the hall is left as it is.</summary>
    public bool FillAll(IReadOnlyList<CollectedPicture> collection)
    {
        if (Rooms.Count == 0) return false;
        var crates = Crates(collection);
        foreach (var room in Rooms) room.Clear();
        foreach (var room in Enumerable.Range(1, Rooms.Count).OrderByDescending(r => Levels[r - 1]).ThenBy(r => r)) Hang(room, collection, crates);
        Step++;
        return true;
    }

    // ------------------------------------------------------------------ themes

    /// <summary>What a room's theme costs: the first is free.</summary>
    public int ThemeCost(int room) => Themes[room - 1].Length == 0 ? 0 : ThemePrice;

    /// <summary>Why a room cannot take this theme: "" when it can, else "empty", "taken" (another room has one of its words) or "lived" (someone has a look there).</summary>
    public string ThemeRefusal(int room, string text)
    {
        var theme = MuseumPeople.Theme(text);
        if (theme.Length == 0) return "empty";
        if (People.Any(p => p.Looks.Any(l => l.Room == room))) return "lived";
        return Themes.Where((t, i) => i != room - 1).Any(t => MuseumPeople.Shares(t, theme)) ? "taken" : "";
    }

    public bool SetTheme(int room, string text, int coins)
    {
        if (room < 1 || room > Rooms.Count || ThemeRefusal(room, text).Length > 0) return false;
        var theme = MuseumPeople.Theme(text);
        if (theme == Themes[room - 1] || (ThemeCost(room) is > 0 and var price && !Pay(price, coins))) return false;
        Themes[room - 1] = theme;
        Step++;
        return true;
    }

    /// <summary>The room a title belongs to: the first whose theme shares a word with it, 0 for none.</summary>
    public int RoomOf(string title) => Themes.FindIndex(t => MuseumPeople.Shares(title, t)) + 1;

    /// <summary>The rooms' themes against every title, once: who is shown where, by rank (D to S). A picture belongs to the first room
    /// whose theme shares a word with its title.</summary>
    public Shown ShownIn(IReadOnlyList<Portrait> portraits)
    {
        var themes = Themes.Select(MuseumPeople.Words).ToList();
        var shown = new Shown();
        foreach (var p in portraits.OrderBy(p => p.Picture.Shot.ImagePath, StringComparer.Ordinal))
        {
            var words = MuseumPeople.Words(p.Title);
            var room = themes.FindIndex(t => t.Any(words.Contains)) + 1;
            if (room == 0) continue;
            foreach (var key in p.Who.Keys) shown.Of(key, room)[RankIndex(p.Picture.Rank)].Add(p.Picture);
        }
        return shown;
    }

    /// <summary>Who is shown in which room (<see cref="ShownIn"/>).</summary>
    public sealed class Shown
    {
        private readonly Dictionary<(string, int), List<CollectedPicture>[]> _pictures = new();

        /// <summary>Someone's pictures of a room's theme, by rank.</summary>
        public List<CollectedPicture>[] Of(string key, int room)
        {
            if (!_pictures.TryGetValue((key, room), out var there)) _pictures[(key, room)] = there = Enumerable.Range(0, 5).Select(_ => new List<CollectedPicture>()).ToArray();
            return there;
        }
    }

    // ------------------------------------------------------------------ the characters

    /// <summary>The rooms where a picture of each rank shows them.</summary>
    public List<int> FullRooms(string key, Shown shown) =>
        Enumerable.Range(1, Rooms.Count).Where(r => Themes[r - 1].Length > 0 && shown.Of(key, r).All(l => l.Count > 0)).ToList();

    public int EmbodyPrice => 500 * People.Count * People.Count + 1500 * People.Count + 3000;
    public static int LookPrice(Companion who) => 500 * Math.Max(2, who.Looks.Count - 1);

    private Look NewLook(string key, int room)
    {
        var luck = Seed * 17 + (ulong)room * 7919;
        foreach (var c in key) luck = luck * 31 + c;
        return new Look { Room = room, Lines = MuseumPeople.FirstLines(Themes[room - 1], luck) };
    }

    /// <summary>Someone steps out of their frames: a free bedroom, a picture of each rank in three themed rooms, and a great deal of coins.</summary>
    public bool Embody(string key, string name, string about, Shown shown, int coins)
    {
        if (key.Length == 0 || People.Count >= Bedrooms || People.Any(p => p.Key == key)) return false;
        var rooms = FullRooms(key, shown);
        if (rooms.Count < LooksNeeded || !Pay(EmbodyPrice, coins)) return false;
        var who = new Companion { Key = key, Name = name, About = Cut(about) };
        who.Looks.AddRange(rooms.Take(LooksNeeded).Select(r => NewLook(key, r)));
        People.Add(who);
        Quietly(Embodied, name);
        return true;
    }

    /// <summary>One more room for them to walk in.</summary>
    public bool AddLook(int index, int room, Shown shown, int coins)
    {
        if (index < 0 || index >= People.Count || People[index].Looks.Any(l => l.Room == room) || !FullRooms(People[index].Key, shown).Contains(room)) return false;
        if (!Pay(LookPrice(People[index]), coins)) return false;
        People[index].Looks.Add(NewLook(People[index].Key, room));
        return true;
    }

    /// <summary>The room someone is in: another one, perhaps, after each finished game.</summary>
    public int WhereIs(int index)
    {
        var luck = Seed * 19 + (ulong)Finished * 5003 + (ulong)index * 101;
        var looks = People[index].Looks;
        return looks[(int)(ChessBoard.Mix(ref luck) % (ulong)looks.Count)].Room;
    }

    public List<Companion> In(int room) => People.Where((_, i) => WhereIs(i) == room).ToList();

    /// <summary>Their shape for each rank in a room, drawn again after each finished game among their pictures; null where the last one was sold or stolen.</summary>
    public CollectedPicture?[] Forms(Companion who, int room, Shown shown)
    {
        var luck = Seed * 23 + (ulong)Finished * 6101 + (ulong)room;
        return shown.Of(who.Key, room).Select(l =>
        {
            var draw = ChessBoard.Mix(ref luck);
            return l.Count == 0 ? null : l[(int)(draw % (ulong)l.Count)];
        }).ToArray();
    }

    /// <summary>How many hearts fill a shape: a little more for each rank.</summary>
    public static int Hearts(int rank) => 6 + 2 * rank;

    private static string Cut(string about)
    {
        var one = string.Join(' ', about.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));
        return one.Length > MuseumPeople.AboutLength ? one[..MuseumPeople.AboutLength].TrimEnd() : one;
    }

    private Look? LookIn(int index, int room) => index >= 0 && index < People.Count ? People[index].Looks.FirstOrDefault(l => l.Room == room) : null;

    /// <summary>A line rewritten by the player; false when it is empty or unchanged.</summary>
    public bool SetLine(int index, int room, int rank, string text)
    {
        var line = MuseumPeople.Line(text);
        if (LookIn(index, room) is not { } look || rank is < 0 or > 4 || line.Length == 0 || look.Lines[rank] == line) return false;
        look.Lines[rank] = line;
        Step++;
        return true;
    }

    /// <summary>The AI's lines for a room, once: nothing when they were given meanwhile. A line the player changed is kept (`asked`: the lines sent).</summary>
    public bool Voice(string key, int room, IReadOnlyList<string> asked, IReadOnlyList<string> lines)
    {
        if (LookIn(People.FindIndex(p => p.Key == key), room) is not { Voiced: false } look || lines.Count != 5 || asked.Count != 5) return false;
        for (var i = 0; i < 5; i++) if (look.Lines[i] == asked[i]) look.Lines[i] = lines[i];
        look.Voiced = true;
        Step++;
        return true;
    }

    /// <summary>What the player says of someone; their lines are then written again from the start (the player's own words too).</summary>
    public bool Rewrite(int index, string about)
    {
        if (index < 0 || index >= People.Count) return false;
        var who = People[index];
        who.About = Cut(about);
        foreach (var look in who.Looks)
        {
            look.Lines = NewLook(who.Key, look.Room).Lines;
            look.Voiced = false;
        }
        Step++;
        return true;
    }

    /// <summary>The next look the AI has not given a voice to.</summary>
    public (Companion Who, Look Look)? ToVoice() =>
        People.SelectMany(p => p.Looks.Select(l => ((Companion, Look)?)(p, l))).FirstOrDefault(x => !x!.Value.Item2.Voiced);
}
