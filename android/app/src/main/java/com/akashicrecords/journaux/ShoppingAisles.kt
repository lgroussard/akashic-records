package com.akashicrecords.journaux

import java.text.Normalizer
import java.util.Locale

// The shopping list sorted the way a shop is walked: each line goes in an aisle found from the words of its name, by
// a short keyword list (no Android here: plain unit test). The first word of the name that is known decides
// (« sauce tomate » is Épicerie, « tomates cerises » Fruits et légumes); unknown lines go in « Autres », last.
internal object ShoppingAisles {
    const val FRUITS = "Fruits et légumes"
    const val FRESH = "Frais"
    const val BAKERY = "Boulangerie"
    const val SAVOURY = "Épicerie salée"
    const val SWEET = "Épicerie sucrée"
    const val DRINKS = "Boissons"
    const val FROZEN = "Surgelés"
    const val HOME = "Maison"
    const val OTHER = "Autres"

    /** The order of the aisles on the list. */
    val ORDER = listOf(FRUITS, BAKERY, FRESH, SAVOURY, SWEET, DRINKS, FROZEN, HOME, OTHER)

    // Several words, read before the single ones (« pomme de terre » is not a « pomme » and a « terre »).
    private val PHRASES = listOf(
        "pomme de terre" to FRUITS, "pommes de terre" to FRUITS, "haricot vert" to FRUITS, "haricots verts" to FRUITS,
        "petits pois" to FROZEN, "liquide vaisselle" to HOME, "papier toilette" to HOME, "lait de coco" to SAVOURY,
        "pois chiche" to SAVOURY, "pois chiches" to SAVOURY,
    )

    // Without accents, singular; a word matches as written, with an s or an x, or (5 letters and more) as its start.
    private val WORDS: Map<String, String> = buildMap {
        fun aisle(name: String, vararg words: String) = words.forEach { put(it, name) }
        aisle(
            FRUITS, "oignon", "ail", "echalote", "carotte", "tomate", "pomme", "poire", "banane", "citron", "orange", "salade",
            "laitue", "epinard", "chou", "courgette", "aubergine", "poivron", "concombre", "champignon", "persil", "coriandre",
            "menthe", "basilic", "gingembre", "patate", "avocat", "fraise", "framboise", "raisin", "poireau", "celeri", "radis",
            "betterave", "navet", "courge", "potiron", "potimarron", "brocoli", "fenouil", "thym", "romarin", "aneth",
            "ciboulette", "mangue", "ananas", "kiwi", "fruit", "legume", "herbe", "clementine", "mandarine", "peche", "abricot",
            "cerise", "melon", "pasteque", "grenade", "artichaut", "asperge", "endive", "roquette", "mache", "datte",
        )
        aisle(BAKERY, "pain", "baguette", "brioche", "pita", "tortilla", "galette", "viennoiserie")
        aisle(FRESH, "tofu", "tempeh", "seitan", "yaourt", "yogourt", "creme", "beurre", "margarine", "fromage", "lait", "houmous", "oeuf", "skyr")
        aisle(
            SAVOURY, "farine", "riz", "pate", "spaghetti", "nouille", "semoule", "boulgour", "quinoa", "lentille", "haricot",
            "huile", "vinaigre", "sel", "poivre", "epice", "cumin", "curcuma", "paprika", "cannelle", "sauce", "moutarde",
            "bouillon", "conserve", "tahini", "tahin", "sesame", "noix", "amande", "noisette", "cacahuete", "graine", "olive",
            "concentre", "levure", "fecule", "maizena", "soja", "miso", "chapelure", "zaatar", "sumac", "boulghour", "frik",
        )
        aisle(SWEET, "sucre", "chocolat", "cacao", "confiture", "miel", "sirop", "biscuit", "cereale", "flocon", "avoine", "vanille", "compote")
        aisle(DRINKS, "eau", "jus", "cafe", "the", "tisane", "vin", "biere", "soda", "limonade")
        aisle(FROZEN, "surgele", "glace")
        aisle(HOME, "savon", "lessive", "papier", "eponge", "sac", "dentifrice", "shampoing", "shampooing", "essuie", "bougie")
    }

    private fun norm(s: String): String =
        Normalizer.normalize(s.lowercase(Locale.FRENCH), Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "")
            .replace("œ", "oe").replace('’', '\'')

    /** The aisle of a line, from its name (« 200 g de farine » → its name « farine » → Épicerie salée). */
    fun of(name: String): String {
        val n = norm(name)
        PHRASES.firstOrNull { (p, _) -> Regex("(^|[^a-z])${Regex.escape(p)}([^a-z]|$)").containsMatchIn(n) }?.let { return it.second }
        for (word in n.split(Regex("[^a-z]+")).filter { it.isNotEmpty() }) {
            WORDS[word]?.let { return it }
            WORDS[word.removeSuffix("s")]?.let { return it }
            WORDS[word.removeSuffix("x")]?.let { return it }
            WORDS.entries.firstOrNull { (k, _) -> k.length >= 5 && word.startsWith(k) }?.let { return it.value }
        }
        return OTHER
    }

    /** The lines by aisle, in the order of [ORDER], each aisle keeping the lines' own order. */
    fun <T> group(items: List<T>, name: (T) -> String): List<Pair<String, List<T>>> =
        items.groupBy { of(name(it)) }.toList().sortedBy { ORDER.indexOf(it.first) }
}
