package com.akashicrecords.ladder

/**
 * Legendary upgrades (as on the PC, RogueLegends.cs, line for line): rare, kept for the rest of the run. Any choice (a
 * passive after a room, a skill after a boss) may hold one, [CHANCE] per choice, in place of its last card
 * ([RogueRun.withLegend]); in [RogueRun.offer] it is [OFFER_BASE] + its id.
 */
object RogueLegends {
    const val COUNT = 9
    const val OFFER_BASE = 100
    const val VISEUR = 0
    const val AUTOMATE = 1
    const val SURCHARGE = 2
    const val PHENIX = 3
    const val ELITE = 4
    const val BOSS_SLAYER = 5
    const val DOUBLE_MAIN = 6
    const val MIDAS = 7
    const val CHIRURGICALE = 8

    /** Chance that a choice holds a legendary (while the run lacks one): about 45 choices a run, so ~2 a run. */
    const val CHANCE = 0.04
    const val SURCHARGE_LEVELS = 10
    const val SURCHARGE_RATE_MAX = 15.0
    const val PHENIX_LIFE = 0.5
    const val BOSS_TIMES = 2.0
    const val MIDAS_SECONDS = 3.0
    const val MIDAS_TIMES = 2.0
    const val SECOND_WIND_BELOW = 0.6

    val ALL: Array<Pair<String, String>> = arrayOf(
        "Viseur" to "L'auto-clic saute sur le point faible dès qu'il s'allume.",
        "Automate" to "Tes compétences se lancent seules dès qu'elles sont prêtes (sauf le Coup puissant ; Second souffle sous 60 % de vie).",
        "Surcharge" to "+10 niveaux d'auto-clic, et sa vitesse peut monter jusqu'à 15 clics par seconde.",
        "Phénix" to "Une fois dans la run : à la mort, retour à 50 % de vie.",
        "Armée d'élite" to "Les coups des alliés sont critiques tant qu'un point faible est allumé.",
        "Tueur de boss" to "Dégâts ×2 contre les boss.",
        "Double main" to "Un deuxième auto-clic, à placer où vous voulez.",
        "Midas" to "Un ennemi tué en moins de 3 secondes donne deux fois son or.",
        "Frappe chirurgicale" to "Le Coup puissant dans une zone rose multiplie le critique : ×20 × le critique, au lieu du plus fort des deux.",
    )

    fun isLegend(offer: Int): Boolean = offer >= OFFER_BASE && offer < OFFER_BASE + COUNT
}
