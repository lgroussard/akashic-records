package com.akashicrecords.ladder

import kotlin.math.max
import kotlin.math.min

/** One passive (« bonus ») of the catalogue: when [trigger] happens (every [every]-th time), [effect] with [value]
 *  (and [cap] for stacks). Trigger Static = always on. The PC's PassiveDef. */
class PassiveDef(
    val id: Int, val name: String, val rarity: Int, val tag: Int, val trigger: Int, val every: Int,
    val effect: Int, val value: Double, val cap: Double, val text: String,
)

/**
 * Passives, enemy traits and offers (docs/ladder-rogue/PASSIVES.md): the desktop's RoguePassives.cs line for line.
 * Units: « coups » = the player's click damage at that moment; life and shields are shares of max life.
 */
object RoguePassives {
    // ---- rarities
    const val COMMON = 0
    const val RARE = 1
    const val EPIC = 2
    const val LEGENDARY = 3
    val RARITY_NAMES = arrayOf("Commun", "Rare", "Épique", "Légendaire")

    // ---- tags
    const val TAGS = 8
    const val RYTHME = 0
    const val PRECISION = 1
    const val VAMPIRE = 2
    const val REMPART = 3
    const val EPINES = 4
    const val ALLIE = 5
    const val RAGE = 6
    const val ARCANE = 7
    val TAG_NAMES = arrayOf("Rythme", "Précision", "Vampire", "Rempart", "Épines", "Allié", "Rage", "Arcane")

    // ---- triggers (events of RogueCombat)
    const val T_STATIC = 0
    const val T_MANUAL_HIT = 1
    const val T_CRIT = 2
    const val T_ZONE_MISSED = 3
    const val T_HEAL = 4
    const val T_KILL = 5
    const val T_DAMAGE_TAKEN = 6
    const val T_SHIELD_BROKEN = 7
    const val T_SKILL_USED = 8
    const val T_ALLY_HIT = 9
    const val T_FIGHT_START = 10
    const val T_LOW_LIFE = 11
    const val T_TICK = 12
    const val T_BLOCK = 13
    const val TRIGGERS = 14
    /** Seconds between two Tick events. */
    const val TICK_EVERY = 5.0
    /** LowLife fires once per fight when life drops under this share. */
    const val LOW_LIFE_SHARE = 0.30

    // ---- effects
    const val E_HEAL = 0
    const val E_SHIELD = 1
    const val E_NEXT_HIT = 2
    const val E_CLICK_STACK = 3
    const val E_ALLY_STACK = 4
    const val E_ALLY_BUFF = 5
    const val E_COOLDOWN = 6
    const val E_CRITS = 7
    const val E_DAMAGE = 8
    const val E_GOLD = 9
    // static effects (trigger Static)
    const val S_CLICK = 20
    const val S_ALLY = 21
    const val S_CRIT = 22
    const val S_ZONE_LONGER = 23
    const val S_LIFE = 24
    const val S_ARMOR = 25
    const val S_COOLDOWN = 26
    const val S_LOW_LIFE_CLICK = 27
    const val S_ZONE_SOONER = 28
    const val S_FLAG = 29

    const val SHIELD_CAP = 0.5
    const val NEXT_HIT_CAP = 10.0
    const val PENDING_CRIT_CAP = 12
    const val ALLY_BUFF_LASTS = 5.0
    const val MAX_CHAIN_DEPTH = 4

    // ---- legendaries that change a mechanic (Effect = SFlag)
    const val L_CYCLONE = 9
    const val L_SANG_INVERSE = 14
    const val L_FORTERESSE = 19
    const val L_MIROIR = 24
    const val L_FRAPPE_CONJOINTE = 29
    const val L_RAGE_ETERNELLE = 34
    const val CYCLONE_CATCH = 0.25
    const val CYCLONE_LENGTH = 2.0
    const val SANG_INVERSE_CLICKS = 8.0
    const val MIROIR_TIMES = 3.0
    const val FRAPPE_CONJOINTE_ALLIES = 1.5
    const val RAGE_ETERNELLE_CAP = 2.0

    val ALL: Array<PassiveDef> = arrayOf(
        // Rythme: manual hits
        PassiveDef(0, "Cadence", COMMON, RYTHME, T_STATIC, 1, S_CLICK, 0.40, 0.0, "Coups manuels +40 %."),
        PassiveDef(1, "Échauffement", COMMON, RYTHME, T_MANUAL_HIT, 6, E_CLICK_STACK, 0.03, 20.0, "Tous les 6 coups : coups +3 % (jusqu'à +60 %, le temps du combat)."),
        PassiveDef(2, "Souffle du geste", RARE, RYTHME, T_MANUAL_HIT, 15, E_HEAL, 0.002, 0.0, "Tous les 15 coups : rend 0,2 % de vie."),
        PassiveDef(3, "Élan", EPIC, RYTHME, T_KILL, 1, E_CRITS, 6.0, 0.0, "Chaque ennemi vaincu : tes 6 coups suivants sont critiques."),
        PassiveDef(4, "Transe", LEGENDARY, RYTHME, T_MANUAL_HIT, 30, E_CRITS, 4.0, 0.0, "Tous les 30 coups : les 4 coups suivants sont critiques."),
        // Précision: crits and zones
        PassiveDef(5, "Œil vif", COMMON, PRECISION, T_STATIC, 1, S_ZONE_LONGER, 0.2, 0.0, "Les zones roses durent 0,2 s de plus."),
        PassiveDef(6, "Coup précis", COMMON, PRECISION, T_STATIC, 1, S_CRIT, 1.0, 0.0, "Critiques ×1 de plus (×7 devient ×8)."),
        PassiveDef(7, "Exécution", RARE, PRECISION, T_CRIT, 5, E_COOLDOWN, 1.0, 0.0, "Tous les 5 critiques : compétences −1 s."),
        PassiveDef(8, "Double cible", EPIC, PRECISION, T_STATIC, 1, S_ZONE_SOONER, 0.5, 0.0, "Une zone rose toutes les 3,5 s au lieu de 4."),
        PassiveDef(9, "Œil du cyclone", LEGENDARY, PRECISION, T_STATIC, 1, S_FLAG, 0.0, 0.0, "Les zones roses durent deux fois plus et se touchent plus facilement."),
        // Vampire: heals
        PassiveDef(10, "Morsure", COMMON, VAMPIRE, T_CRIT, 2, E_HEAL, 0.003, 0.0, "Tous les 2 critiques : rend 0,3 % de vie."),
        PassiveDef(11, "Festin", COMMON, VAMPIRE, T_KILL, 1, E_HEAL, 0.03, 0.0, "Chaque ennemi vaincu : rend 3 % de vie."),
        PassiveDef(12, "Sang chaud", RARE, VAMPIRE, T_HEAL, 1, E_NEXT_HIT, 2.0, 0.0, "Chaque soin : ton prochain coup +200 %."),
        PassiveDef(13, "Soif", EPIC, VAMPIRE, T_HEAL, 2, E_CLICK_STACK, 0.05, 12.0, "Tous les 2 soins : coups +5 % (jusqu'à +60 %, le temps du combat)."),
        PassiveDef(14, "Sang inversé", LEGENDARY, VAMPIRE, T_STATIC, 1, S_FLAG, 0.0, 0.0, "Tes soins blessent aussi l'ennemi : 1 % de vie rendu = 8 coups."),
        // Rempart: shields and blocks
        PassiveDef(15, "Écorce", COMMON, REMPART, T_FIGHT_START, 1, E_SHIELD, 0.08, 0.0, "Début de combat : bouclier de 8 % de vie."),
        PassiveDef(16, "Garde parfaite", COMMON, REMPART, T_CRIT, 4, E_SHIELD, 0.02, 0.0, "Tous les 4 critiques : bouclier +2 % de vie."),
        PassiveDef(17, "Contre", RARE, REMPART, T_BLOCK, 1, E_DAMAGE, 4.0, 0.0, "Chaque coup bloqué : riposte de 4 coups."),
        PassiveDef(18, "Muraille", EPIC, REMPART, T_SHIELD_BROKEN, 1, E_HEAL, 0.03, 0.0, "Quand ton bouclier cède : rend 3 % de vie."),
        PassiveDef(19, "Forteresse", LEGENDARY, REMPART, T_STATIC, 1, S_FLAG, 0.0, 0.0, "Les soins au-delà du maximum deviennent bouclier."),
        // Épines: damage taken
        PassiveDef(20, "Ronces", COMMON, EPINES, T_DAMAGE_TAKEN, 1, E_DAMAGE, 1.0, 0.0, "Chaque coup reçu : riposte d'un coup."),
        PassiveDef(21, "Peau dure", COMMON, EPINES, T_STATIC, 1, S_ARMOR, 0.15, 0.0, "Dégâts reçus −15 %."),
        PassiveDef(22, "Rancœur", RARE, EPINES, T_DAMAGE_TAKEN, 3, E_NEXT_HIT, 2.0, 0.0, "Tous les 3 coups reçus : ton prochain coup +200 %."),
        PassiveDef(23, "Écho", EPIC, EPINES, T_DAMAGE_TAKEN, 3, E_SHIELD, 0.04, 0.0, "Tous les 3 coups reçus : bouclier +4 % de vie."),
        PassiveDef(24, "Miroir", LEGENDARY, EPINES, T_STATIC, 1, S_FLAG, 0.0, 0.0, "Tes ripostes triplent et sont critiques."),
        // Allié: allies
        PassiveDef(25, "Renforts", COMMON, ALLIE, T_STATIC, 1, S_ALLY, 0.40, 0.0, "Alliés +40 %."),
        PassiveDef(26, "Pillage", COMMON, ALLIE, T_KILL, 1, E_GOLD, 0.25, 0.0, "Chaque ennemi vaincu : +25 % d'or."),
        PassiveDef(27, "Relais", RARE, ALLIE, T_ALLY_HIT, 2, E_NEXT_HIT, 2.0, 0.0, "Toutes les 2 frappes d'alliés : ton prochain coup +200 %."),
        PassiveDef(28, "Meute", EPIC, ALLIE, T_CRIT, 1, E_ALLY_BUFF, 2.0, 0.0, "Chaque critique : alliés +200 % pendant 5 s."),
        PassiveDef(29, "Frappe conjointe", LEGENDARY, ALLIE, T_STATIC, 1, S_FLAG, 0.0, 0.0, "Alliés +50 %, et ils frappent aussi les zones roses que tu touches (critiques)."),
        // Rage: missed zones, low life, damage taken
        PassiveDef(30, "Colère", COMMON, RAGE, T_ZONE_MISSED, 1, E_CLICK_STACK, 0.10, 6.0, "Chaque zone ratée : coups +10 % (jusqu'à +60 %, le temps du combat)."),
        PassiveDef(31, "Dos au mur", COMMON, RAGE, T_STATIC, 1, S_LOW_LIFE_CLICK, 1.0, 0.0, "Sous 50 % de vie : coups +100 %."),
        PassiveDef(32, "Furie", RARE, RAGE, T_LOW_LIFE, 1, E_CRITS, 12.0, 0.0, "Sous 30 % de vie (une fois par combat) : 12 coups critiques."),
        PassiveDef(33, "Vengeance", EPIC, RAGE, T_DAMAGE_TAKEN, 2, E_CLICK_STACK, 0.05, 12.0, "Tous les 2 coups reçus : coups +5 % (jusqu'à +60 %, le temps du combat)."),
        PassiveDef(34, "Rage éternelle", LEGENDARY, RAGE, T_STATIC, 1, S_FLAG, 0.0, 0.0, "Tes cumuls montent deux fois plus haut et ne retombent plus entre les combats d'un étage."),
        // Arcane: skills
        PassiveDef(35, "Concentration", COMMON, ARCANE, T_STATIC, 1, S_COOLDOWN, 0.15, 0.0, "Compétences −15 % de recharge."),
        PassiveDef(36, "Étincelle", COMMON, ARCANE, T_SKILL_USED, 1, E_DAMAGE, 5.0, 0.0, "Chaque compétence lancée : 5 coups de dégâts."),
        PassiveDef(37, "Flux", RARE, ARCANE, T_KILL, 1, E_COOLDOWN, 1.0, 0.0, "Chaque ennemi vaincu : compétences −1 s."),
        PassiveDef(38, "Résonance", EPIC, ARCANE, T_SKILL_USED, 1, E_HEAL, 0.002, 0.0, "Chaque compétence lancée : rend 0,2 % de vie."),
        PassiveDef(39, "Tempête", LEGENDARY, ARCANE, T_TICK, 1, E_COOLDOWN, 1.0, 0.0, "Toutes les 5 s : compétences −1 s."),
    )

    /** Common and rare passives can be taken again (they add up); epic and legendary ones once per run. */
    fun repeatable(p: PassiveDef): Boolean = p.rarity <= RARE

    // ---------------------------------------------------------------- offers

    /** Weight of a rarity in offers at [palier]: rarer passives get likelier with the palier. */
    fun rarityWeight(rarity: Int, palier: Int): Double {
        val p = min(palier, 5)
        return when (rarity) {
            COMMON -> (60 - 6 * p).toDouble()
            RARE -> (28 + 2 * p).toDouble()
            EPIC -> (10 + 2 * p).toDouble()
            else -> (2 + 2 * p).toDouble()
        }
    }

    /** Choices offered after each room: 3, 4 from palier 3. */
    fun offerCount(palier: Int): Int = if (palier >= 3) 4 else 3

    /** Rerolls of an offer per floor: none at palier 0-1, 1 from palier 2. */
    fun rerollsPerFloor(palier: Int): Int = if (palier >= 2) 1 else 0

    /** An offer: OfferCount(palier) different passives, drawn by rarity weight (then evenly within the rarity), never
     *  an epic or legendary already owned. [next01] gives uniform numbers in [0, 1). */
    fun offer(palier: Int, owned: List<Int>, next01: () -> Double): IntArray {
        val n = offerCount(palier)
        val result = ArrayList<Int>()
        var guard = 0
        while (result.size < n && guard < 1000) {
            var total = 0.0
            for (r in COMMON..LEGENDARY) total += rarityWeight(r, palier)
            var x = next01() * total
            var rarity = COMMON
            for (r in COMMON..LEGENDARY) { x -= rarityWeight(r, palier); if (x < 0) { rarity = r; break } }
            val pool = ArrayList<Int>()
            for (p in ALL)
                if (p.rarity == rarity && !result.contains(p.id) && (repeatable(p) || !owned.contains(p.id))) pool.add(p.id)
            if (pool.size > 0) result.add(pool[min(pool.size - 1, (next01() * pool.size).toInt())])
            guard++
        }
        return result.toIntArray()
    }

    // ---------------------------------------------------------------- enemy traits

    const val TRAITS = 8
    const val BLINDE = 0
    const val REGENERANT = 1
    const val FUYANT = 2
    const val EPINEUX = 3
    const val ENRAGE = 4
    const val NUEE = 5
    const val BOUCLIER = 6
    const val VAMPIRIQUE = 7
    val TRAIT_NAMES = arrayOf("Blindé", "Régénérant", "Fuyant", "Épineux", "Enragé", "Nuée", "Bouclier", "Vampirique")
    val TRAIT_TEXTS = arrayOf(
        "Tes clics non critiques −90 % : seuls les critiques le blessent vraiment.",
        "Regagne 3 % de sa vie par seconde ; seul un de tes critiques l'arrête, 3 s. Un boss regagne autant qu'un ennemi de salle.",
        "Les zones roses durent 20 % de moins.",
        "Chaque clic de ta part hors d'une zone rose te renvoie 10 % d'un de ses coups.",
        "Ses coups +4 % par seconde passée contre lui : ne traîne pas.",
        "Trois fois plus d'ennemis, trois fois moins solides ; tes alliés frappent la nuée (+50 %).",
        "Un bouclier de 30 % de sa vie, qui revient toutes les 6 s : frappe fort pour le percer.",
        "Chaque coup qui te touche lui rend 8 % de sa vie (un boss : autant qu'un ennemi de salle).",
    )
    const val BLINDE_NON_CRIT = 0.1
    const val REGEN_PER_SECOND = 0.03
    const val REGEN_PAUSE = 3.0
    const val FUYANT_ZONE = 0.8
    const val EPINEUX_SHARE = 0.10
    const val ENRAGE_PER_SECOND = 0.04
    const val NUEE_TIMES = 3
    const val NUEE_ALLIES = 1.5
    const val BOUCLIER_SHARE = 0.3
    const val BOUCLIER_EVERY = 6.0
    const val VAMPIRIQUE_HEAL = 0.08

    /** Traits of a floor's room enemies: one from floor 4 (from floor 3 at palier 2+), two from floor max(6, 11 - palier). */
    fun traitCount(floor: Int, palier: Int): Int =
        (if (floor >= (if (palier >= 2) 3 else 4)) 1 else 0) + (if (floor >= max(6, 11 - palier)) 1 else 0)

    /** A boss has its own signature trait (on top of its floor's) from floor 3, from floor 1 at palier 3+. */
    fun bossHasSignature(floor: Int, palier: Int): Boolean = floor >= (if (palier >= 3) 1 else 3)

    /** A floor's traits as a bit mask (bit t = trait t), [count] different ones. */
    fun rollTraits(count: Int, next01: () -> Double, exclude: Int = 0): Int {
        var mask = 0
        var guard = 0
        while (bits(mask) < count && guard < 100) {
            val t = min(TRAITS - 1, (next01() * TRAITS).toInt())
            if ((exclude and (1 shl t)) == 0) mask = mask or (1 shl t)
            guard++
        }
        return mask
    }

    fun has(mask: Int, trait: Int): Boolean = (mask and (1 shl trait)) != 0

    fun bits(mask: Int): Int { var n = 0; var m = mask; while (m != 0) { m = m and (m - 1); n++ }; return n }

    /** Sum of a static effect over owned passives (e.g. SClick: +0.4 = +40 %). */
    fun staticSum(owned: List<Int>, effect: Int): Double {
        var sum = 0.0
        for (id in owned) { val p = ALL[id]; if (p.trigger == T_STATIC && p.effect == effect) sum += p.value }
        return sum
    }

    fun staticSum(owned: IntArray, effect: Int): Double = staticSum(owned.asList(), effect)
}

/**
 * The fight core: one fight (a room's enemies or a boss), driven through events: begin, startEnemy, click, allyTick,
 * enemyHit, zoneEnd, useSkill, advance. The desktop's RogueCombat line for line (see RoguePassives.cs for the rules of
 * chains: MaxChainDepth levels deep at most, one passive once per chain).
 */
class RogueCombat {
    // ---- set by begin
    var passives: IntArray = IntArray(0)
    var maxLife = 0.0
    var life = 0.0
    var baseClick = 0.0
    var critMult = 0.0
    var allyDps = 0.0
    var skillLevel: IntArray = IntArray(RogueMath.SKILLS)
    var traitMask = 0
    // static modifiers from passives
    var clickMult = 1.0
    var allyMult = 1.0
    var critBonus = 0.0
    var zoneBonus = 0.0
    var zoneSooner = 0.0
    var armor = 0.0
    var cooldownMult = 1.0
    var lowLifeClick = 0.0
    var cyclone = false
    var sangInverse = false
    var forteresse = false
    var miroir = false
    var frappeConjointe = false
    var rageEternelle = false

    // ---- changes during the fight
    var time = 0.0
    var shield = 0.0
    var nextHitBonus = 0.0
    var allyBuffUntil = 0.0
    var allyBuffAmount = 0.0
    var frenzyUntil = 0.0
    var tickTimer = 0.0
    var pendingCrits = 0
    var blockCharges = 0
    var powerArmed = false
    var lowLifeFired = false
    /** Set by the fight from the run's legendaries (as on the PC): every damage to the enemy × [damageTimes] (Tueur de
     *  boss); the allies' strikes critical while [allyCrit] (Armée d'élite, a weak point lit). */
    var damageTimes = 1.0
    var allyCrit = false
    var skillReady = DoubleArray(RogueMath.SKILLS)
    var stacks = DoubleArray(0)
    var counters = IntArray(0)
    var enemyHp = 0.0
    var enemyMax = 0.0
    var enemyHitBase = 0.0
    var enemyTime = 0.0
    var hitRamp = 0.0
    /** A room enemy's health on this floor: Régénérant and Vampirique heal in shares of it. */
    var enemyRef = 0.0
    var regenPausedUntil = 0.0
    /** Bouclier (trait): the enemy's shield, taken before its health, back to full every BOUCLIER_EVERY s. */
    var enemyShield = 0.0
    var enemyShieldTimer = 0.0
    /** Skills of the moment (as on the PC): Emballement and Ordre d'attaque until a time, Butin armed, Point faible
     *  asked, Contre-coup's hits counted and its armed click. */
    var overdriveUntil = 0.0
    var commandUntil = 0.0
    var lootArmed = false
    var exposeAsked = false
    var counterArmed = false
    var counterCount = 0
    /** Frappe chirurgicale (set by the fight): Coup puissant on a crit multiplies the crit. */
    var powerTimesCrit = false
    /** The allies' damage dealt on Ordre d'attaque's clicks (the driver counts it as the allies'). */
    var orderDealt = 0.0
    var enemyDown = false
    // results the driver reads
    var kills = 0
    var goldBonus = 0.0
    var dealt = 0.0
    var taken = 0.0
    var healed = 0.0

    private var depth = 0
    private var chain = 0
    private var firedInChain = IntArray(0)

    /** Starts a fight: passives owned, life, the player's numbers, the fight's traits. */
    fun begin(
        passives: IntArray, life: Double, maxLife: Double, baseClick: Double, critMult: Double, allyDps: Double,
        skillLevel: IntArray, traitMask: Int, keepStacks: Boolean,
    ) {
        val oldStacks = stacks
        this.passives = passives; this.life = life; this.maxLife = maxLife; this.baseClick = baseClick; this.critMult = critMult; this.allyDps = allyDps
        this.skillLevel = skillLevel; this.traitMask = traitMask
        clickMult = 1 + RoguePassives.staticSum(passives, RoguePassives.S_CLICK)
        allyMult = 1 + RoguePassives.staticSum(passives, RoguePassives.S_ALLY)
        critBonus = RoguePassives.staticSum(passives, RoguePassives.S_CRIT)
        zoneBonus = RoguePassives.staticSum(passives, RoguePassives.S_ZONE_LONGER)
        zoneSooner = RoguePassives.staticSum(passives, RoguePassives.S_ZONE_SOONER)
        armor = min(0.6, RoguePassives.staticSum(passives, RoguePassives.S_ARMOR))
        cooldownMult = max(0.4, 1 - RoguePassives.staticSum(passives, RoguePassives.S_COOLDOWN))
        lowLifeClick = RoguePassives.staticSum(passives, RoguePassives.S_LOW_LIFE_CLICK)
        cyclone = owns(RoguePassives.L_CYCLONE); sangInverse = owns(RoguePassives.L_SANG_INVERSE)
        forteresse = owns(RoguePassives.L_FORTERESSE); miroir = owns(RoguePassives.L_MIROIR)
        frappeConjointe = owns(RoguePassives.L_FRAPPE_CONJOINTE); rageEternelle = owns(RoguePassives.L_RAGE_ETERNELLE)
        // passives are only ever added at the end, so stack i still belongs to passive i after a pick
        stacks = DoubleArray(passives.size)
        if (keepStacks && rageEternelle)
            for (i in 0 until min(oldStacks.size, stacks.size)) stacks[i] = oldStacks[i]
        counters = IntArray(passives.size)
        firedInChain = IntArray(passives.size)
        shield = 0.0; nextHitBonus = 0.0; pendingCrits = 0; blockCharges = 0; lowLifeFired = false; powerArmed = false
        allyBuffUntil = 0.0; frenzyUntil = 0.0; overdriveUntil = 0.0; commandUntil = 0.0; exposeAsked = false; tickTimer = 0.0; kills = 0; goldBonus = 0.0; dealt = 0.0; taken = 0.0; healed = 0.0
        fire(RoguePassives.T_FIGHT_START, 0.0)
    }

    fun owns(id: Int): Boolean { for (p in passives) if (p == id) return true; return false }

    /** A new enemy: its health, its hit, a room enemy's health on this floor and how much its hits grow per second. */
    fun startEnemy(health: Double, hit: Double, roomEnemyHealth: Double, hitRamp: Double = 0.0) {
        enemyRef = roomEnemyHealth; this.hitRamp = hitRamp
        enemyMax = health; enemyHp = health; enemyHitBase = hit; enemyTime = 0.0; enemyDown = false; regenPausedUntil = 0.0
        enemyShield = if (RoguePassives.has(traitMask, RoguePassives.BOUCLIER)) RoguePassives.BOUCLIER_SHARE * health else 0.0
        enemyShieldTimer = 0.0
    }

    // ---- numbers of the moment

    private fun stackSum(effect: Int): Double {
        var s = 0.0
        for (i in passives.indices) if (RoguePassives.ALL[passives[i]].effect == effect) s += stacks[i]
        return s
    }

    /** One click's damage right now, before crit and next-hit bonus. */
    fun clickValue(): Double =
        (baseClick + RogueMath.CLICK_SHARE * allyDps * allyMult) * (clickMult + stackSum(RoguePassives.E_CLICK_STACK) + (if (life < 0.5 * maxLife) lowLifeClick else 0.0))

    fun crit(): Double = critMult + critBonus

    fun zoneLength(baseLength: Double): Double =
        (baseLength + zoneBonus) * (if (cyclone) RoguePassives.CYCLONE_LENGTH else 1.0) *
            (if (RoguePassives.has(traitMask, RoguePassives.FUYANT)) RoguePassives.FUYANT_ZONE else 1.0)

    fun zoneInterval(baseEvery: Double): Double = max(1.5, baseEvery - zoneSooner)

    fun zoneCatchBonus(): Double = if (cyclone) RoguePassives.CYCLONE_CATCH else 0.0

    fun allyDamagePerSecond(zoneCaughtNow: Boolean): Double =
        allyDps * (allyMult + stackSum(RoguePassives.E_ALLY_STACK)) * (if (time < allyBuffUntil) 1 + allyBuffAmount else 1.0) *
            (if (time < frenzyUntil) RogueMath.FRENZY_TIMES else 1.0) *
            (if (RoguePassives.has(traitMask, RoguePassives.NUEE)) RoguePassives.NUEE_ALLIES else 1.0) *
            (if (frappeConjointe) RoguePassives.FRAPPE_CONJOINTE_ALLIES * (if (zoneCaughtNow) crit() else 1.0) else 1.0) *
            (if (allyCrit) crit() else 1.0)

    // ---- events from the driver

    /** A manual click on the enemy; [inCaughtZone] = inside a pink zone. Returns the damage dealt. An auto-clicker click
     *  ([auto]) leaves the stored one-shot bonuses (Frappe puissante, stored crits, next-hit bonus) to the player's own next click. */
    fun click(inCaughtZone: Boolean, auto: Boolean = false): Double {
        if (enemyDown) return 0.0
        var isCrit = inCaughtZone
        if (!auto && pendingCrits > 0) { isCrit = true; pendingCrits-- }
        var d = clickValue()
        // Frappe puissante does not stack with a crit: the higher of the two counts (Frappe chirurgicale: both).
        val power = !auto && powerArmed
        if (isCrit) d *= if (power) (if (powerTimesCrit) crit() * RogueMath.POWER_STRIKE_TIMES else max(crit(), RogueMath.POWER_STRIKE_TIMES)) else crit()
        else {
            if (RoguePassives.has(traitMask, RoguePassives.BLINDE)) d *= RoguePassives.BLINDE_NON_CRIT
            if (power) d *= RogueMath.POWER_STRIKE_TIMES
        }
        if (!auto) {
            d *= 1 + nextHitBonus
            nextHitBonus = 0.0
            powerArmed = false
            // Contre-coup: charged by the enemy's hits, spent on the player's own click.
            if (counterArmed) { d *= RogueMath.counterAt(skillLevel[RogueMath.SKILL_COUNTER]); counterArmed = false }
        }
        // Régénérant: only a crit stops it.
        if (isCrit) regenPausedUntil = time + RoguePassives.REGEN_PAUSE
        val dealt = hitEnemy(d)
        // Ordre d'attaque: every click also makes the allies strike.
        if (time < commandUntil && allyDps > 0) orderDealt += hitEnemy(RogueMath.COMMAND_SHARE * allyDamagePerSecond(false))
        // Épineux: only the player's own clicks outside a zone hurt (never the auto-clicker's).
        if (!auto && !isCrit && RoguePassives.has(traitMask, RoguePassives.EPINEUX)) { newChain(); takeDamage(RoguePassives.EPINEUX_SHARE * enemyHitBase, false) }
        newChain()
        fire(RoguePassives.T_MANUAL_HIT, dealt)
        if (isCrit) { newChain(); fire(RoguePassives.T_CRIT, dealt) }
        checkKill()
        return dealt
    }

    /** The allies' strike, once per second. */
    fun allyTick(zoneCaughtNow: Boolean) {
        if (enemyDown || allyDps <= 0) return
        val dealt = hitEnemy(allyDamagePerSecond(zoneCaughtNow))
        newChain()
        fire(RoguePassives.T_ALLY_HIT, dealt)
        checkKill()
    }

    /** The enemy hits. */
    fun enemyHit(hitIn: Double) {
        if (enemyDown) return
        var hit = hitIn
        hit *= 1 + (hitRamp + (if (RoguePassives.has(traitMask, RoguePassives.ENRAGE)) RoguePassives.ENRAGE_PER_SECOND else 0.0)) * enemyTime
        // Contre-coup: every enemy hit (blocked or not) charges it.
        if (skillLevel[RogueMath.SKILL_COUNTER] > 0 && !counterArmed && ++counterCount >= RogueMath.COUNTER_HITS) { counterArmed = true; counterCount = 0 }
        newChain()
        if (blockCharges > 0) { blockCharges--; fire(RoguePassives.T_BLOCK, hit); return }
        takeDamage(hit, true)
        checkKill()
    }

    /** A pink zone ended; [caught] = the player clicked it. */
    fun zoneEnd(caught: Boolean) {
        if (caught) return
        newChain()
        fire(RoguePassives.T_ZONE_MISSED, 0.0)
    }

    fun skillReadyNow(s: Int): Boolean = s != RogueMath.SKILL_COUNTER && skillLevel[s] > 0 && time >= skillReady[s]

    /** Uses a skill if it is ready; true when used. */
    fun useSkill(s: Int): Boolean {
        if (!skillReadyNow(s)) return false
        skillReady[s] = time + RogueMath.skillCooldown(RogueMath.skillBaseCooldown(s), skillLevel[s]) * cooldownMult
        newChain()
        when (s) {
            RogueMath.SKILL_POWER_STRIKE -> powerArmed = true
            RogueMath.SKILL_SHIELD -> blockCharges = RogueMath.SHIELD_HITS
            RogueMath.SKILL_SECOND_WIND -> heal(RogueMath.SECOND_WIND_HEAL * maxLife)
            RogueMath.SKILL_FRENZY -> frenzyUntil = time + RogueMath.FRENZY_LASTS
            RogueMath.SKILL_OVERDRIVE -> overdriveUntil = time + RogueMath.OVERDRIVE_LASTS
            RogueMath.SKILL_EXPOSE -> exposeAsked = true
            RogueMath.SKILL_LOOT -> lootArmed = true
            RogueMath.SKILL_COMMAND -> commandUntil = time + RogueMath.COMMAND_LASTS
        }
        fire(RoguePassives.T_SKILL_USED, 0.0)
        checkKill()
        return true
    }

    /** Time goes on: regeneration (Régénérant), Enragé's clock, Tick events. */
    fun advance(dt: Double) {
        time += dt; enemyTime += dt; tickTimer += dt
        if (!enemyDown && time >= regenPausedUntil && RoguePassives.has(traitMask, RoguePassives.REGENERANT))
            enemyHp = min(enemyMax, enemyHp + RoguePassives.REGEN_PER_SECOND * enemyRef * dt)
        if (!enemyDown && RoguePassives.has(traitMask, RoguePassives.BOUCLIER)) {
            enemyShieldTimer += dt
            if (enemyShieldTimer >= RoguePassives.BOUCLIER_EVERY) { enemyShieldTimer = 0.0; enemyShield = RoguePassives.BOUCLIER_SHARE * enemyMax }
        }
        while (tickTimer >= RoguePassives.TICK_EVERY) { tickTimer -= RoguePassives.TICK_EVERY; newChain(); fire(RoguePassives.T_TICK, 0.0) }
        checkKill()
    }

    // ---- inner workings

    private fun hitEnemy(d: Double): Double {
        if (enemyDown || d <= 0) return 0.0
        var d = d * damageTimes
        if (enemyShield > 0) { val soak = min(enemyShield, d); enemyShield -= soak; d -= soak; if (d <= 0) return 0.0 }
        val dealt = min(d, enemyHp) // what is past its health is lost
        enemyHp -= dealt
        this.dealt += dealt
        return dealt
    }

    private fun checkKill() {
        if (enemyDown || enemyHp > 0) return
        enemyDown = true
        kills++
        newChain()
        fire(RoguePassives.T_KILL, 0.0)
    }

    private fun takeDamage(hitIn: Double, fromEnemyHit: Boolean) {
        var hit = hitIn
        hit *= 1 - armor
        val absorbed = min(shield, hit)
        if (absorbed > 0) {
            shield -= absorbed
            if (shield <= 1e-9) { shield = 0.0; fire(RoguePassives.T_SHIELD_BROKEN, absorbed) }
        }
        val rest = hit - absorbed
        if (rest <= 0) { if (fromEnemyHit) fire(RoguePassives.T_BLOCK, hit); return }
        life -= rest
        taken += rest
        if (fromEnemyHit && RoguePassives.has(traitMask, RoguePassives.VAMPIRIQUE))
            enemyHp = min(enemyMax, enemyHp + RoguePassives.VAMPIRIQUE_HEAL * enemyRef)
        fire(RoguePassives.T_DAMAGE_TAKEN, rest)
        if (!lowLifeFired && life < RoguePassives.LOW_LIFE_SHARE * maxLife) { lowLifeFired = true; fire(RoguePassives.T_LOW_LIFE, 0.0) }
    }

    fun heal(amount: Double) {
        if (amount <= 0) return
        val real = min(amount, max(0.0, maxLife - life))
        val over = amount - real
        life += real
        healed += real
        if (forteresse && over > 0) shield = min(RoguePassives.SHIELD_CAP * maxLife, shield + over)
        if (real <= 0) return
        if (sangInverse) hitEnemy(real / maxLife * 100 * RoguePassives.SANG_INVERSE_CLICKS * clickValue())
        fire(RoguePassives.T_HEAL, real)
    }

    /** A new chain starts with each event from outside (not with events caused by effects). */
    private fun newChain() { if (depth == 0) chain++ }

    private fun fire(trigger: Int, @Suppress("UNUSED_PARAMETER") amount: Double) {
        if (depth >= RoguePassives.MAX_CHAIN_DEPTH) return
        depth++
        for (i in passives.indices) {
            val p = RoguePassives.ALL[passives[i]]
            if (p.trigger != trigger) continue
            if (firedInChain[i] == chain) continue // once per chain
            counters[i]++
            if (counters[i] < p.every) continue
            counters[i] = 0
            firedInChain[i] = chain
            apply(i, p)
        }
        depth--
    }

    private fun apply(i: Int, p: PassiveDef) {
        when (p.effect) {
            RoguePassives.E_HEAL -> heal(p.value * maxLife)
            RoguePassives.E_SHIELD -> shield = min(RoguePassives.SHIELD_CAP * maxLife, shield + p.value * maxLife)
            RoguePassives.E_NEXT_HIT -> nextHitBonus = min(RoguePassives.NEXT_HIT_CAP, nextHitBonus + p.value)
            RoguePassives.E_CLICK_STACK, RoguePassives.E_ALLY_STACK ->
                stacks[i] = min(p.value * p.cap * (if (rageEternelle) RoguePassives.RAGE_ETERNELLE_CAP else 1.0), stacks[i] + p.value)
            RoguePassives.E_ALLY_BUFF -> { allyBuffUntil = time + RoguePassives.ALLY_BUFF_LASTS; allyBuffAmount = max(allyBuffAmount, p.value) }
            RoguePassives.E_COOLDOWN -> // Second souffle (the healing skill) is not hurried by passives
                for (s in skillReady.indices) if (s != RogueMath.SKILL_SECOND_WIND) skillReady[s] -= p.value
            RoguePassives.E_CRITS -> pendingCrits = min(RoguePassives.PENDING_CRIT_CAP, pendingCrits + p.value.toInt())
            RoguePassives.E_DAMAGE -> {
                var d = p.value * clickValue()
                if (miroir && p.tag == RoguePassives.EPINES || miroir && p.trigger == RoguePassives.T_BLOCK) d *= RoguePassives.MIROIR_TIMES * crit()
                hitEnemy(d)
                checkKill()
            }
            RoguePassives.E_GOLD -> goldBonus += p.value
        }
    }
}
