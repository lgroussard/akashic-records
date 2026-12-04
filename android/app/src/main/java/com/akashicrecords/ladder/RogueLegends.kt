package com.akashicrecords.ladder

/**
 * Legendary upgrades (as on the PC, RogueLegends.cs, line for line): rare, kept for the rest of the run. After a boss,
 * the third choice of the reward is a legendary the run lacks, one time in three; in [RogueRun.offer] it is
 * [OFFER_BASE] + its id (the skills are 0..3).
 */
object RogueLegends {
    const val COUNT = 8
    const val OFFER_BASE = 100
    const val VISEUR = 0
    const val AUTOMATE = 1
    const val SURCHARGE = 2
    const val PHENIX = 3
    const val ELITE = 4
    const val BOSS_SLAYER = 5
    const val DOUBLE_MAIN = 6
    const val MIDAS = 7

    const val CHANCE = 1.0 / 3
    const val SURCHARGE_LEVELS = 10
    const val SURCHARGE_RATE_MAX = 15.0
    const val PHENIX_LIFE = 0.5
    const val BOSS_TIMES = 2.0
    const val MIDAS_SECONDS = 3.0
    const val MIDAS_TIMES = 2.0
    const val SECOND_WIND_BELOW = 0.6

    val ALL: Array<Pair<String, String>> = arrayOf(
        "Viseur" to "L'auto-clic saute sur le point faible dès qu'il s'allume.",
        "Automate" to "Bouclier, Frénésie et Second souffle se lancent seuls dès qu'ils sont prêts (pas la Frappe puissante).",
        "Surcharge" to "+10 niveaux d'auto-clic, et sa vitesse peut monter jusqu'à 15 clics par seconde.",
        "Phénix" to "Une fois dans la run : à la mort, retour à 50 % de vie.",
        "Armée d'élite" to "Les coups des alliés sont critiques tant qu'un point faible est allumé.",
        "Tueur de boss" to "Dégâts ×2 contre les boss.",
        "Double main" to "Un deuxième auto-clic, à placer où vous voulez.",
        "Midas" to "Un ennemi tué en moins de 3 secondes donne deux fois son or.",
    )

    fun isLegend(offer: Int): Boolean = offer >= OFFER_BASE && offer < OFFER_BASE + COUNT
}
