package com.akashicrecords.ladder

/** The words of « La vente aux enchères »: the auctioneer's titles, the three collectors and what they say. The desktop's
 *  AuctionTexts.cs is the same ([AuctionTest] compares what the sales say). */
object AuctionTexts {
    val NAMES = listOf("La Baronne de Pincebec", "Le Colonel Tambourin", "Maître Grippesou")
    val TO = listOf("à la Baronne de Pincebec", "au Colonel Tambourin", "à Maître Grippesou")

    /** What everyone says of them (their weaknesses, for the player to use). */
    val RUMOURS = listOf(
        "Craque pour tout ce qui sort d'un château. Dit toujours le contraire de ce qu'elle pense. Si tu montes sur elle, son orgueil la fait monter aussi.",
        "Perd la tête dès qu'un lot sort d'une caserne. N'y connaît rien et veut tout. Souffle-lui un lot : il revient vexé, et cher.",
        "Craque pour ce qui a connu une cuisine. Le meilleur œil de la salle, mais il bluffe. Les grosses enchères lui donnent des sueurs.",
    )

    /** Six titles each: noble (the baroness), military (the colonel), good to eat (the miser), nobody's. */
    val TITLES = listOf(
        "La duchesse attend son thé", "Un blason, deux blasons", "Le carrosse mal garé", "Le bal des gens très bien", "Portrait d'un chandelier de bonne famille", "La comtesse a perdu une boucle d'oreille",
        "La bataille du petit-déjeuner", "Charge de cavalerie, sans les chevaux", "Le canon qui boudait", "Victoire, un mardi", "Le tambour a toujours raison", "Retraite stratégique vers la cuisine",
        "La tarte qui savait tout", "Éloge de la soupe tiède", "Trois poires et un secret", "Le dernier radis", "La brioche au clair de lune", "Festin pour une seule personne",
        "Sans titre, mais avec regrets", "Le brouillard, vu de trop près", "Étude pour une autre étude", "Mardi, vers cinq heures", "Ceci n'est pas fini", "Composition avec un trou",
    )

    /** Where a lot was found, by theme: the sign of the collector who cannot resist it ([TITLES] are only used when the AI's titles are missing). */
    val ORIGINS = listOf("Trouvé dans un château", "Trouvé dans une caserne", "Trouvé dans une cuisine", "Trouvé dans un grenier")

    /** Before the bidding: collector × 2, then + 1 when they talk as if they wanted the lot. */
    val WORDS = listOf(
        listOf("Quelle croûte. Qui oserait accrocher ça ?", "Mon chien peint mieux. Et il est mort.", "Je bâille, donc je suis.", "Même en cadeau, je la refuse."),
        listOf("Oh, charmant. Vraiment. Je suis émue.", "Quelle merveille ! Prenez-la donc, cher ami.", "Mais c'est ravissant, voyons !", "J'en ai une larme. Presque."),
        listOf("Je la veux ! C'est quoi ?", "Magnifique ! Dans quel sens ça se regarde ?", "À l'assaut !", "Ma femme va adorer. Ou me quitter."),
        listOf("Je la veux ! C'est quoi ?", "Magnifique ! Dans quel sens ça se regarde ?", "À l'assaut !", "Ma femme va adorer. Ou me quitter."),
        listOf("Bof. Le cadre vaut plus que le reste.", "Je passe. J'ai une fuite à réparer.", "À ce prix-là, je garde mon calendrier.", "Mouais. Ça prend la poussière."),
        listOf("Tiens, tiens. Intéressant.", "Je dis ça comme ça, mais j'ai apporté mon chéquier.", "Celle-là, je la sens bien.", "Hum. J'ai déjà le clou pour l'accrocher."),
    )
    val VEXED_WORDS = listOf("Vous m'avez volé la dernière. Celle-ci est à MOI.", "Cette fois, c'est la guerre.", "On ne souffle pas un lot au Colonel deux fois !")

    /** The special sale: what opens it, and what becomes of a lot the player did not get. */
    fun invite(waiting: Int) = minOf(waiting, AuctionSale.MOST_FINDS).let { n ->
        if (n == 1) "Quelqu'un a retrouvé une image que tu n'as pas gagnée, et la met en vente."
        else "Quelqu'un a retrouvé $n images que tu n'as pas gagnées, et les met en vente. La plus belle passe en dernier."
    } + " Si tu n'y vas pas, les collectionneurs se les partagent."
    const val PLAN = "Les horaires ne bougent plus : tu peux venir n'importe quand pendant l'ouverture, et prendre ton temps une fois dans la vente. Les images manquées en conquête et les lots invendus ajouteront des ventes à la suite."
    const val NO_PLAN = "Aucune vente spéciale prévue. Il y en aura une dès qu'une conquête se terminera avec des images non gagnées, ou qu'un lot restera invendu."

    /** « De 18 h 40 à 2 h 05 le lendemain ». */
    fun slot(hour: Int, minute: Int, toHour: Int, toMinute: Int, nextDay: Boolean) =
        "De $hour h ${minute.toString().padStart(2, '0')} à $toHour h ${toMinute.toString().padStart(2, '0')}" + if (nextDay) " le lendemain" else ""
    /** What becomes of the lots left behind. */
    fun leaving(special: Boolean) = (if (special) "Les collectionneurs se partagent les lots qui restent." else "Les lots qui restent passeront dans une vente spéciale, si leur image est déjà prête.") + " Tu gardes les images déjà gagnées."
    const val UNSOLD = "Elle retourne dans les réserves, vexée. Elle passera dans une vente spéciale."
    const val TAKEN = "Pour la récupérer, il faudra payer une rançon ou aller la voler."
    const val DROPPED = "Les images qu'il te manque ne sont pas perdues : quelqu'un les retrouvera, et elles passeront dans une vente spéciale, aux enchères."
    val AT = listOf("chez la Baronne", "chez le Colonel", "chez Grippesou")

    private val DAYS = listOf("dimanche", "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi")

    /** « demain à 18 h 40 », or « mardi vers 3 h »: the hour of something less than a week away. [day]: 0 on Sunday. */
    fun at(daysAway: Int, day: Int, hour: Int, minute: Int, about: Boolean) =
        (if (daysAway <= 0) "aujourd'hui" else if (daysAway == 1) "demain" else DAYS[day]) + if (about) " vers $hour h" else " à $hour h ${minute.toString().padStart(2, '0')}"

    /** What a collector says when raising, giving up, and taking a lot. */
    val RAISES = listOf("Puisqu'il faut tout faire soi-même…", "Présent !", "Bon… un petit effort.")
    val JUMPS = listOf("Puisqu'il faut tout faire soi-même…", "CHARGEZ !", "Bon… un petit effort.")
    val OUTS = listOf("Je vous la laisse, elle vous ressemble.", "Repli tactique.", "Trop cher. Tout est trop cher.")
    val TAKES_JUNK = listOf("C'est… c'est de l'art brut. Taisez-vous.", "Superbe ! C'est à l'endroit, là ?", "Ne le dites pas à mon banquier.")
    val TAKES_GOOD = listOf("Évidemment. Le goût, ça ne s'achète pas. Enfin, si.", "Victoire ! Je ne sais pas pourquoi, mais victoire !", "Hé hé. Une affaire.")

    /** What a collector says of the lot they bought, once its rank is known. */
    fun takes(who: Int, rank: Int): String = (if (rank <= 1) TAKES_JUNK else TAKES_GOOD)[who]

    /** The auctioneer's word on what the player paid. */
    fun verdict(rank: Int, price: Int): String = when {
        price * 2 <= AuctionSale.WORTH[rank] -> "Une affaire en or. La salle te déteste."
        price <= AuctionSale.WORTH[rank] -> "Bien joué, prix honnête."
        rank <= 1 -> "Tu viens de payer très cher un très joli clou."
        else -> "Un peu cher, mais quelle allure."
    }
}

/** The three collectors drawn with plain shapes on a 100 × 100 square: an ellipse (centre and radii) or, when [box], a
 *  rectangle (corner and size). The desktop's AuctionFaces. */
object AuctionFaces {
    class Shape(val box: Boolean, val x: Int, val y: Int, val w: Int, val h: Int, val rgb: Long)

    private fun o(x: Int, y: Int, rx: Int, ry: Int, rgb: Long) = Shape(false, x, y, rx, ry, rgb)
    private fun r(x: Int, y: Int, w: Int, h: Int, rgb: Long) = Shape(true, x, y, w, h, rgb)

    val ALL = listOf(
        // The baroness: a tower of white hair, pearls, a beauty spot, eyes half closed.
        listOf(
            o(50, 100, 34, 20, 0x7A3DB0), o(50, 24, 24, 22, 0xBDB0D0), o(30, 44, 11, 15, 0xBDB0D0), o(70, 44, 11, 15, 0xBDB0D0), o(50, 54, 21, 25, 0xF3CDB4),
            o(42, 51, 5, 4, 0xFFFFFF), o(58, 51, 5, 4, 0xFFFFFF), o(42, 52, 2, 2, 0x2B2118), o(58, 52, 2, 2, 0x2B2118), r(37, 46, 10, 4, 0xB57FC9), r(53, 46, 10, 4, 0xB57FC9),
            o(50, 60, 2, 4, 0xDFA98B), o(50, 69, 5, 2, 0xB3263A), o(62, 64, 1, 1, 0x2B2118), o(36, 83, 3, 3, 0xFFFFFF), o(43, 86, 3, 3, 0xFFFFFF), o(50, 87, 3, 3, 0xFFFFFF), o(57, 86, 3, 3, 0xFFFFFF), o(64, 83, 3, 3, 0xFFFFFF), o(60, 14, 5, 5, 0xD99A2B),
        ),
        // The colonel: a kepi, a red face, a moustache wider than his ideas.
        listOf(
            o(50, 100, 36, 20, 0x2D4A7A), r(24, 80, 12, 5, 0xD99A2B), r(64, 80, 12, 5, 0xD99A2B), o(50, 54, 23, 25, 0xE39A80), r(28, 18, 44, 20, 0x2D4A7A), r(28, 33, 44, 5, 0xD99A2B), o(50, 40, 27, 4, 0x1E1A17),
            o(41, 50, 5, 5, 0xFFFFFF), o(59, 50, 5, 5, 0xFFFFFF), o(42, 50, 2, 2, 0x2B2118), o(58, 50, 2, 2, 0x2B2118), o(50, 58, 5, 5, 0xCF6B57),
            o(37, 66, 14, 5, 0x5E5145), o(63, 66, 14, 5, 0x5E5145), o(23, 62, 4, 4, 0x5E5145), o(77, 62, 4, 4, 0x5E5145), o(50, 75, 4, 2, 0x8E2F3A),
        ),
        // The miser: a worn top hat, small glasses, a long nose.
        listOf(
            o(50, 100, 30, 20, 0x3E5A44), r(34, 2, 32, 28, 0x3A332E), r(34, 23, 32, 5, 0x8D4B0F), r(24, 29, 52, 5, 0x3A332E), o(50, 56, 18, 27, 0xEBD3B0),
            o(41, 48, 8, 8, 0x3A332E), o(59, 48, 8, 8, 0x3A332E), o(41, 48, 6, 6, 0xF7F3EA), o(59, 48, 6, 6, 0xF7F3EA), r(48, 47, 4, 2, 0x3A332E), o(43, 49, 2, 2, 0x2B2118), o(57, 49, 2, 2, 0x2B2118),
            o(50, 61, 4, 9, 0xD3AE84), r(43, 74, 14, 2, 0x8E5A4A), o(31, 60, 3, 6, 0xEBD3B0), o(69, 60, 3, 6, 0xEBD3B0),
        ),
    )
}
