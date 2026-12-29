namespace AkashicRecords.Domain;

/// <summary>The words of « La vente aux enchères »: the auctioneer's titles, the three collectors and what they say. The
/// phone's AuctionTexts.kt is the same (AuctionTest compares what the sales say).</summary>
public static class AuctionTexts
{
    public static readonly string[] Names = { "La Baronne de Pincebec", "Le Colonel Tambourin", "Maître Grippesou" };
    public static readonly string[] To = { "à la Baronne de Pincebec", "au Colonel Tambourin", "à Maître Grippesou" };

    /// <summary>What everyone says of them (their weaknesses, for the player to use).</summary>
    public static readonly string[] Rumours =
    {
        "Craque pour tout ce qui sort d'un château. Dit toujours le contraire de ce qu'elle pense. Si tu montes sur elle, son orgueil la fait monter aussi.",
        "Perd la tête dès qu'un lot sort d'une caserne. N'y connaît rien et veut tout. Souffle-lui un lot : il revient vexé, et cher.",
        "Craque pour ce qui a connu une cuisine. Le meilleur œil de la salle, mais il bluffe. Les grosses enchères lui donnent des sueurs.",
    };

    /// <summary>Six titles each: noble (the baroness), military (the colonel), good to eat (the miser), nobody's.</summary>
    public static readonly string[] Titles =
    {
        "La duchesse attend son thé", "Un blason, deux blasons", "Le carrosse mal garé", "Le bal des gens très bien", "Portrait d'un chandelier de bonne famille", "La comtesse a perdu une boucle d'oreille",
        "La bataille du petit-déjeuner", "Charge de cavalerie, sans les chevaux", "Le canon qui boudait", "Victoire, un mardi", "Le tambour a toujours raison", "Retraite stratégique vers la cuisine",
        "La tarte qui savait tout", "Éloge de la soupe tiède", "Trois poires et un secret", "Le dernier radis", "La brioche au clair de lune", "Festin pour une seule personne",
        "Sans titre, mais avec regrets", "Le brouillard, vu de trop près", "Étude pour une autre étude", "Mardi, vers cinq heures", "Ceci n'est pas fini", "Composition avec un trou",
    };

    /// <summary>Where a lot was found, by theme: the sign of the collector who cannot resist it (<see cref="Titles"/> are only
    /// used when the AI's titles are missing).</summary>
    public static readonly string[] Origins = { "Trouvé dans un château", "Trouvé dans une caserne", "Trouvé dans une cuisine", "Trouvé dans un grenier" };

    /// <summary>Before the bidding: collector × 2, then + 1 when they talk as if they wanted the lot.</summary>
    public static readonly string[][] Words =
    {
        new[] { "Quelle croûte. Qui oserait accrocher ça ?", "Mon chien peint mieux. Et il est mort.", "Je bâille, donc je suis.", "Même en cadeau, je la refuse." },
        new[] { "Oh, charmant. Vraiment. Je suis émue.", "Quelle merveille ! Prenez-la donc, cher ami.", "Mais c'est ravissant, voyons !", "J'en ai une larme. Presque." },
        new[] { "Je la veux ! C'est quoi ?", "Magnifique ! Dans quel sens ça se regarde ?", "À l'assaut !", "Ma femme va adorer. Ou me quitter." },
        new[] { "Je la veux ! C'est quoi ?", "Magnifique ! Dans quel sens ça se regarde ?", "À l'assaut !", "Ma femme va adorer. Ou me quitter." },
        new[] { "Bof. Le cadre vaut plus que le reste.", "Je passe. J'ai une fuite à réparer.", "À ce prix-là, je garde mon calendrier.", "Mouais. Ça prend la poussière." },
        new[] { "Tiens, tiens. Intéressant.", "Je dis ça comme ça, mais j'ai apporté mon chéquier.", "Celle-là, je la sens bien.", "Hum. J'ai déjà le clou pour l'accrocher." },
    };

    public static readonly string[] VexedWords = { "Vous m'avez volé la dernière. Celle-ci est à MOI.", "Cette fois, c'est la guerre.", "On ne souffle pas un lot au Colonel deux fois !" };

    /// <summary>The special sale: what opens it, and what becomes of a lot the player did not get.</summary>
    public static string Invite(int waiting) => (Math.Min(waiting, AuctionSale.MostFinds) is var n && n == 1 ? "Quelqu'un a retrouvé une image que tu n'as pas gagnée, et la met en vente."
        : $"Quelqu'un a retrouvé {n} images que tu n'as pas gagnées, et les met en vente. La plus belle passe en dernier.") + " Si tu n'y vas pas, les collectionneurs se les partagent.";
    public const string Plan = "Les horaires ne bougent plus : tu peux venir n'importe quand pendant l'ouverture, et prendre ton temps une fois dans la vente. Les images manquées en conquête et les lots invendus ajouteront des ventes à la suite.";
    public const string NoPlan = "Aucune vente spéciale prévue. Il y en aura une dès qu'une conquête se terminera avec des images non gagnées, ou qu'un lot restera invendu.";
    /// <summary>« De 18 h 40 à 2 h 05 le lendemain ».</summary>
    public static string Slot(int hour, int minute, int toHour, int toMinute, bool nextDay) => $"De {hour} h {minute:00} à {toHour} h {toMinute:00}{(nextDay ? " le lendemain" : "")}";
    /// <summary>What becomes of the lots left behind.</summary>
    public static string Leaving(bool special) => (special ? "Les collectionneurs se partagent les lots qui restent." : "Les lots qui restent passeront dans une vente spéciale, si leur image est déjà prête.") + " Tu gardes les images déjà gagnées.";
    public const string Unsold = "Elle retourne dans les réserves, vexée. Elle passera dans une vente spéciale.";
    public const string Taken = "Pour la récupérer, il faudra payer une rançon ou aller la voler.";
    public const string Dropped = "Les images qu'il te manque ne sont pas perdues : quelqu'un les retrouvera, et elles passeront dans une vente spéciale, aux enchères.";
    public static readonly string[] At = { "chez la Baronne", "chez le Colonel", "chez Grippesou" };

    private static readonly string[] Days = { "dimanche", "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi" };
    /// <summary>« demain à 18 h 40 », or « mardi vers 3 h »: the hour of something less than a week away. `day`: 0 on Sunday.</summary>
    public static string When(int daysAway, int day, int hour, int minute, bool about) =>
        (daysAway <= 0 ? "aujourd'hui" : daysAway == 1 ? "demain" : Days[day]) + (about ? $" vers {hour} h" : $" à {hour} h {minute:00}");

    /// <summary>What a collector says when raising, giving up, and taking a lot.</summary>
    public static readonly string[] Raises = { "Puisqu'il faut tout faire soi-même…", "Présent !", "Bon… un petit effort." };
    public static readonly string[] Jumps = { "Puisqu'il faut tout faire soi-même…", "CHARGEZ !", "Bon… un petit effort." };
    public static readonly string[] Outs = { "Je vous la laisse, elle vous ressemble.", "Repli tactique.", "Trop cher. Tout est trop cher." };
    public static readonly string[] TakesJunk = { "C'est… c'est de l'art brut. Taisez-vous.", "Superbe ! C'est à l'endroit, là ?", "Ne le dites pas à mon banquier." };
    public static readonly string[] TakesGood = { "Évidemment. Le goût, ça ne s'achète pas. Enfin, si.", "Victoire ! Je ne sais pas pourquoi, mais victoire !", "Hé hé. Une affaire." };

    /// <summary>What a collector says of the lot they bought, once its rank is known.</summary>
    public static string Takes(int who, int rank) => (rank <= 1 ? TakesJunk : TakesGood)[who];

    /// <summary>The auctioneer's word on what the player paid.</summary>
    public static string Verdict(int rank, int price) =>
        price * 2 <= AuctionSale.Worth[rank] ? "Une affaire en or. La salle te déteste." :
        price <= AuctionSale.Worth[rank] ? "Bien joué, prix honnête." :
        rank <= 1 ? "Tu viens de payer très cher un très joli clou." : "Un peu cher, mais quelle allure.";
}

/// <summary>The three collectors drawn with plain shapes on a 100 × 100 square, in this order: an ellipse (centre and radii)
/// or, when Box, a rectangle (corner and size). The same table on the phone.</summary>
public static class AuctionFaces
{
    public readonly record struct Shape(bool Box, int X, int Y, int W, int H, uint Rgb);

    private static Shape O(int x, int y, int rx, int ry, uint rgb) => new(false, x, y, rx, ry, rgb);
    private static Shape R(int x, int y, int w, int h, uint rgb) => new(true, x, y, w, h, rgb);

    public static readonly Shape[][] All =
    {
        // The baroness: a tower of white hair, pearls, a beauty spot, eyes half closed.
        new[]
        {
            O(50, 100, 34, 20, 0x7A3DB0), O(50, 24, 24, 22, 0xBDB0D0), O(30, 44, 11, 15, 0xBDB0D0), O(70, 44, 11, 15, 0xBDB0D0), O(50, 54, 21, 25, 0xF3CDB4),
            O(42, 51, 5, 4, 0xFFFFFF), O(58, 51, 5, 4, 0xFFFFFF), O(42, 52, 2, 2, 0x2B2118), O(58, 52, 2, 2, 0x2B2118), R(37, 46, 10, 4, 0xB57FC9), R(53, 46, 10, 4, 0xB57FC9),
            O(50, 60, 2, 4, 0xDFA98B), O(50, 69, 5, 2, 0xB3263A), O(62, 64, 1, 1, 0x2B2118), O(36, 83, 3, 3, 0xFFFFFF), O(43, 86, 3, 3, 0xFFFFFF), O(50, 87, 3, 3, 0xFFFFFF), O(57, 86, 3, 3, 0xFFFFFF), O(64, 83, 3, 3, 0xFFFFFF), O(60, 14, 5, 5, 0xD99A2B),
        },
        // The colonel: a kepi, a red face, a moustache wider than his ideas.
        new[]
        {
            O(50, 100, 36, 20, 0x2D4A7A), R(24, 80, 12, 5, 0xD99A2B), R(64, 80, 12, 5, 0xD99A2B), O(50, 54, 23, 25, 0xE39A80), R(28, 18, 44, 20, 0x2D4A7A), R(28, 33, 44, 5, 0xD99A2B), O(50, 40, 27, 4, 0x1E1A17),
            O(41, 50, 5, 5, 0xFFFFFF), O(59, 50, 5, 5, 0xFFFFFF), O(42, 50, 2, 2, 0x2B2118), O(58, 50, 2, 2, 0x2B2118), O(50, 58, 5, 5, 0xCF6B57),
            O(37, 66, 14, 5, 0x5E5145), O(63, 66, 14, 5, 0x5E5145), O(23, 62, 4, 4, 0x5E5145), O(77, 62, 4, 4, 0x5E5145), O(50, 75, 4, 2, 0x8E2F3A),
        },
        // The miser: a worn top hat, small glasses, a long nose.
        new[]
        {
            O(50, 100, 30, 20, 0x3E5A44), R(34, 2, 32, 28, 0x3A332E), R(34, 23, 32, 5, 0x8D4B0F), R(24, 29, 52, 5, 0x3A332E), O(50, 56, 18, 27, 0xEBD3B0),
            O(41, 48, 8, 8, 0x3A332E), O(59, 48, 8, 8, 0x3A332E), O(41, 48, 6, 6, 0xF7F3EA), O(59, 48, 6, 6, 0xF7F3EA), R(48, 47, 4, 2, 0x3A332E), O(43, 49, 2, 2, 0x2B2118), O(57, 49, 2, 2, 0x2B2118),
            O(50, 61, 4, 9, 0xD3AE84), R(43, 74, 14, 2, 0x8E5A4A), O(31, 60, 3, 6, 0xEBD3B0), O(69, 60, 3, 6, 0xEBD3B0),
        },
    };
}
