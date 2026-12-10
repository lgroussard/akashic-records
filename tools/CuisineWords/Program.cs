using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: dotnet run -- <kaikki French .jsonl> <output .tsv>");
    return 1;
}

var input = args[0];
var output = args[1];
var wordShape = new Regex(@"^[\p{L}][\p{L}\p{M}\d'’ -]{1,48}$", RegexOptions.Compiled);
var keySeparators = new Regex(@"[^\p{L}\d]+", RegexOptions.Compiled);
var whitespace = new Regex(@"\s+", RegexOptions.Compiled);
var skipStarts = new[]
{
    "Pluriel de", "Féminin de", "Masculin de", "Variante de", "Ancienne orthographe", "Graphie de",
    "Participe de", "Forme de", "Première personne", "Deuxième personne", "Troisième personne",
};
var skipTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "form-of", "obsolete", "archaic", "vulgar", "slur", "derogatory",
};

// Keep the hand-written glossary as the preferred source, then add one tagged culinary sense per new term.
var terms = new Dictionary<string, Row>(StringComparer.Ordinal);
var keys = new HashSet<string>(StringComparer.Ordinal);
if (File.Exists(output))
{
    foreach (var line in File.ReadLines(output, Encoding.UTF8))
    {
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
        var fields = line.Split('\t');
        if (fields.Length != 4) continue;
        var row = new Row(fields[0].Trim(), fields[1].Trim(), fields[2].Trim(), fields[3].Trim());
        var folded = Fold(row.Term);
        if (folded.Length > 0 && terms.TryAdd(folded, row) && !keys.Add(row.Key))
            throw new InvalidDataException($"Duplicate glossary key '{row.Key}' in {output}.");
    }
}

long lines = 0;
var added = 0;
var keyCollisions = 0;
var categories = new Dictionary<string, int>(StringComparer.Ordinal);
using (var reader = new StreamReader(input, Encoding.UTF8))
{
    string? line;
    while ((line = reader.ReadLine()) is not null)
    {
        lines++;
        if (lines % 250_000 == 0) Console.Error.WriteLine($"  {lines:N0} lignes, {terms.Count:N0} termes");
        if (!line.Contains("\"lang_code\": \"fr\"", StringComparison.Ordinal)) continue;

        using var doc = JsonDocument.Parse(line);
        var entry = doc.RootElement;
        if (String(entry, "lang_code") != "fr" || String(entry, "pos") is not ("noun" or "verb" or "adj" or "adv")) continue;
        var term = whitespace.Replace(String(entry, "word").Trim(), " ");
        if (!wordShape.IsMatch(term) || term.Length > 45) continue;
        var foldedTerm = Fold(term);
        if (foldedTerm.Length < 3 || terms.ContainsKey(foldedTerm)) continue;
        if (!entry.TryGetProperty("senses", out var senses) || senses.ValueKind != JsonValueKind.Array) continue;

        Row? found = null;
        foreach (var sense in senses.EnumerateArray())
        {
            if (sense.TryGetProperty("form_of", out _)) continue;
            if (HasSkippedTag(sense, skipTags)) continue;
            var topics = Strings(sense, "topics").Concat(Strings(sense, "tags")).ToList();
            if (!topics.Any(IsCulinaryTopic)) continue;
            var gloss = Strings(sense, "glosses").FirstOrDefault();
            if (gloss is null) continue;
            var definition = Clean(gloss, term, skipStarts, whitespace);
            if (definition is null) continue;

            var key = keySeparators.Replace(Fold(term), "_").Trim('_');
            if (key.Length == 0) continue;
            var category = Category(topics);
            found = new Row(key, term, definition, category);
            break;
        }

        if (found is null) continue;
        if (!keys.Add(found.Key))
        {
            keyCollisions++;
            continue;
        }
        if (!terms.TryAdd(foldedTerm, found))
        {
            keys.Remove(found.Key);
            continue;
        }
        added++;
        categories[found.Category] = categories.GetValueOrDefault(found.Category) + 1;
    }
}

var header = new[]
{
    "# Jeux → Cuisine : clé <TAB> terme <TAB> définition <TAB> catégorie.",
    "# Lexique hors ligne : entrées du Wiktionnaire extraites par sens culinaire (CC BY-SA) + entrées rédigées pour Akashic.",
    "# Source : https://fr.wiktionary.org/ — extraction : tools/CuisineWords; les clés des entrées existantes sont conservées.",
};
var rows = terms.Values.OrderBy(r => Fold(r.Term), StringComparer.Ordinal)
    .Select(r => $"{r.Key}\t{r.Term}\t{r.Definition}\t{r.Category}");
File.WriteAllLines(output, header.Concat(rows), new UTF8Encoding(false));

Console.Error.WriteLine($"{lines:N0} lignes lues; {added:N0} termes culinaires ajoutés; {terms.Count:N0} au total; {keyCollisions:N0} collisions de clés ignorées.");
foreach (var category in categories.OrderBy(c => c.Key, StringComparer.Ordinal))
    Console.Error.WriteLine($"  {category.Key} : +{category.Value:N0}");
return 0;

static string String(JsonElement element, string name) =>
    element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

static IEnumerable<string> Strings(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out var values) || values.ValueKind != JsonValueKind.Array) yield break;
    foreach (var value in values.EnumerateArray())
        if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
            yield return value.GetString()!;
}

static bool HasSkippedTag(JsonElement sense, HashSet<string> skipped) =>
    sense.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
    tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String && skipped.Contains(tag.GetString() ?? ""));

static bool IsCulinaryTopic(string topic)
{
    var value = Fold(topic).Replace('_', ' ').Replace('-', ' ');
    return new[]
    {
        "cuisine", "culinary", "cookery", "cooking", "gastronomy", "gastronomie", "food", "alimentation",
        "culinaire", "patisserie", "boulangerie", "boisson", "beverage", "drink", "ingredient",
    }.Any(value.Contains);
}

static string Category(IReadOnlyCollection<string> topics)
{
    var value = string.Join(" ", topics.Select(t => Fold(t).Replace('_', ' ').Replace('-', ' ')));
    if (value.Contains("technique") || value.Contains("cooking method") || value.Contains("food preparation")) return "technique";
    if (value.Contains("utensil") || value.Contains("kitchenware") || value.Contains("cookware")) return "ustensile";
    if (value.Contains("beverage") || value.Contains("drink") || value.Contains("boisson")) return "boisson";
    if (value.Contains("ingredient") || value.Contains("alimentation") || value.Contains("foodstuff")) return "ingrédient";
    if (value.Contains("dish") || value.Contains("meal") || value.Contains("plat")) return "plat";
    if (value.Contains("cuisine")) return "cuisine du monde";
    return "gastronomie";
}

static string? Clean(string gloss, string term, IReadOnlyList<string> skipStarts, Regex whitespace)
{
    var definition = whitespace.Replace(gloss, " ").Trim().Trim('"', '“', '”');
    if (definition.Length is < 20 or > 220) return null;
    if (skipStarts.Any(start => definition.StartsWith(start, StringComparison.OrdinalIgnoreCase))) return null;
    var foldedTerm = Fold(term);
    var foldedDefinition = Fold(definition);
    if (Regex.IsMatch(foldedDefinition, @"(?<![\p{L}\d])" + Regex.Escape(foldedTerm) + @"(s|x|es)?(?![\p{L}\d])")) return null;
    if (definition.Contains('\t') || definition.Contains('\n') || definition.Contains('\r')) return null;
    return char.ToUpperInvariant(definition[0]) + definition[1..];
}

static string Fold(string value)
{
    var decomposed = value.ToLowerInvariant().Replace("œ", "oe").Replace("æ", "ae").Normalize(NormalizationForm.FormD);
    var result = new StringBuilder(decomposed.Length);
    foreach (var ch in decomposed)
        if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) result.Append(ch);
    return result.ToString();
}

sealed record Row(string Key, string Term, string Definition, string Category);
