namespace AkashicRecords.Domain;

/// <summary>
/// Legendary upgrades: rare, kept for the rest of the run. After a boss, the third choice of the reward is a legendary
/// the run does not have yet, one time in three (<see cref="RogueRun.FightWon"/>); in <see cref="RogueRun.Offer"/> it
/// is OfferBase + its id (the skills are 0..3). Pure; ported line for line to Kotlin (android .../ladder/RogueLegends.kt).
/// </summary>
public static class RogueLegends
{
    public const int Count = 8, OfferBase = 100;
    public const int Viseur = 0, Automate = 1, Surcharge = 2, Phenix = 3, Elite = 4, BossSlayer = 5, DoubleMain = 6, Midas = 7;

    /// <summary>Chance that a boss's reward holds a legendary (while the run lacks one).</summary>
    public const double Chance = 1.0 / 3;
    /// <summary>Surcharge: auto-clicker levels given, and the higher speed cap (clicks a second).</summary>
    public const int SurchargeLevels = 10;
    public const double SurchargeRateMax = 15.0;
    /// <summary>Phénix: the life given back (share of max life), once per run.</summary>
    public const double PhenixLife = 0.5;
    /// <summary>Tueur de boss: every damage to a boss is multiplied by this.</summary>
    public const double BossTimes = 2.0;
    /// <summary>Midas: an enemy killed within these seconds gives its gold this many times.</summary>
    public const double MidasSeconds = 3.0, MidasTimes = 2.0;
    /// <summary>Automate: Second souffle is launched only below this share of max life.</summary>
    public const double SecondWindBelow = 0.6;

    public static readonly (string Name, string Text)[] All =
    [
        ("Viseur", "L'auto-clic saute sur le point faible dès qu'il s'allume."),
        ("Automate", "Bouclier, Frénésie et Second souffle se lancent seuls dès qu'ils sont prêts (pas la Frappe puissante)."),
        ("Surcharge", "+10 niveaux d'auto-clic, et sa vitesse peut monter jusqu'à 15 clics par seconde."),
        ("Phénix", "Une fois dans la run : à la mort, retour à 50 % de vie."),
        ("Armée d'élite", "Les coups des alliés sont critiques tant qu'un point faible est allumé."),
        ("Tueur de boss", "Dégâts ×2 contre les boss."),
        ("Double main", "Un deuxième auto-clic, à placer où vous voulez."),
        ("Midas", "Un ennemi tué en moins de 3 secondes donne deux fois son or."),
    ];

    public static bool IsLegend(int offer) => offer >= OfferBase && offer < OfferBase + Count;
}
