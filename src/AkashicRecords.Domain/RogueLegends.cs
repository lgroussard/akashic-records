namespace AkashicRecords.Domain;

/// <summary>
/// Legendary upgrades: rare, kept for the rest of the run. Any choice (a passive after a room, a skill after a boss) may
/// hold one, Chance per choice, in place of its last card (<see cref="RogueRun.WithLegend"/>); in <see cref="RogueRun.Offer"/>
/// it is OfferBase + its id. Pure; ported line for line to Kotlin (android .../ladder/RogueLegends.kt).
/// </summary>
public static class RogueLegends
{
    public const int Count = 9, OfferBase = 100;
    public const int Viseur = 0, Automate = 1, Surcharge = 2, Phenix = 3, Elite = 4, BossSlayer = 5, DoubleMain = 6, Midas = 7, Chirurgicale = 8;

    /// <summary>Chance that a choice holds a legendary (while the run lacks one): about 45 choices a run, so ~2 a run.</summary>
    public const double Chance = 0.04;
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
        ("Automate", "Tes compétences se lancent seules dès qu'elles sont prêtes (sauf le Coup puissant ; Second souffle sous 60 % de vie)."),
        ("Surcharge", "+10 niveaux d'auto-clic, et sa vitesse peut monter jusqu'à 15 clics par seconde."),
        ("Phénix", "Une fois dans la run : à la mort, retour à 50 % de vie."),
        ("Armée d'élite", "Les coups des alliés sont critiques tant qu'un point faible est allumé."),
        ("Tueur de boss", "Dégâts ×2 contre les boss."),
        ("Double main", "Un deuxième auto-clic, à placer où vous voulez."),
        ("Midas", "Un ennemi tué en moins de 3 secondes donne deux fois son or."),
        ("Frappe chirurgicale", "Le Coup puissant dans une zone rose multiplie le critique : ×20 × le critique, au lieu du plus fort des deux."),
    ];

    public static bool IsLegend(int offer) => offer >= OfferBase && offer < OfferBase + Count;
}
