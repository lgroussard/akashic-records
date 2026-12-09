using System.Text.RegularExpressions;

namespace AkashicRecords.Infrastructure.Budgeting;

// « Toujours ranger « X » ici ? »: the shop (or payee) in a bank label, as a rule keyword the user can keep.
//   DU 131126 PAY*FRITERIE TA 16.11                       -> FRITERIE TA      (card: date, processor and value date off)
//   FACTURE(S) CARTE 4974XXXX1655 DU 101126 ANTHROPIC* CLAU D04 -> ANTHROPIC
//   DU 230926 CARREFOUR CITY NANTES 24.09                 -> CARREFOUR CITY   (two words at most, the town off)
//   PRLV SEPA SOME CHARITY FRANCE 19.08                   -> SOME CHARITY
//   VIR SEPA RECU /DE SAS ACME /MOTIF 09/2026 X 30.09     -> ACME             (the sender, company form off)
// Null when the label names nobody (an own-account transfer, « VIR … EMIS /MOTIF … »): nothing to offer then.
// Always a keyword that matches its own label (LabelMatcher), so the rule files at least this row.
public static class BudgetKeyword
{
    // Card processors written before the shop: « PAY*FRITERIE », « SUMUP *CAFE ».
    private static readonly HashSet<string> Processors = new(StringComparer.OrdinalIgnoreCase)
        { "PAY", "NYX", "SUMUP", "SQ", "ZETTLE", "ZTL", "IZ", "SP", "PAYPAL", "LYF", "STRIPE", "PAYPLUG", "WL" };

    // Not part of a name: company forms, titles, and the towns that close card labels.
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
        { "SAS", "SARL", "SA", "EURL", "SCI", "SNC", "M", "MME", "MLLE", "MR", "MRS", "MONSIEUR", "MADAME", "STE", "CEDEX",
          "NANTES", "PARIS", "LYON", "RENNES", "BORDEAUX", "MARSEILLE", "LILLE", "TOULOUSE", "FRANCE", "FR" };

    private static readonly Regex CardHead = new(@"^(?:FACTURE\(S\)\s+CARTE\s+\S+\s+)?DU\s+\d{6}\s+", RegexOptions.IgnoreCase);
    private static readonly Regex ValueDate = new(@"\s+\d{2}\.\d{2}\s*$");
    private static readonly Regex Sender = new(@"/DE\s+(.+?)(?:\s*/MOTIF\b.*|\s*/REF\b.*|\s*/BEN\b.*)?$", RegexOptions.IgnoreCase);
    private static readonly Regex Debit = new(@"^PRLV\s+(?:SEPA\s+)?", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
        { "AND", "ET", "DE", "DU", "DES", "LE", "LA", "LES", "L", "D", "THE", "OF", "AU", "AUX", "EN", "SUR" };

    private static bool IsRealWord(string word) => word.Length >= 2 && !SmallWords.Contains(word);

    public static string? Suggest(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var text = ValueDate.Replace(label.Trim(), "");
        string? name = null;
        if (CardHead.Match(text) is { Success: true } card) name = text[card.Length..];
        else if (Debit.Match(text) is { Success: true } debit) name = text[debit.Length..];
        else if (text.StartsWith("VIR", StringComparison.OrdinalIgnoreCase) && Sender.Match(text) is { Success: true } from) name = from.Groups[1].Value;
        if (name is null) return null;

        // « PAY*SHOP » -> SHOP; « SHOP* REF » -> SHOP; « UBER *EATS » -> UBER EATS.
        var words = new List<string>();
        var tokens = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var star = token.IndexOf('*');
            if (star > 0 && words.Count == 0 && Processors.Contains(token[..star]))
                token = token[(star + 1)..];
            else if (star > 0)
            {
                words.Add(token[..star]);
                break; // the shop's own name ends at its star (what follows is a reference)
            }
            token = token.Trim('*', '-', '/', '.', ',');
            if (token.Length == 0) continue;
            if (token.Any(char.IsDigit)) break; // a store number, a reference: the name is over
            if (Noise.Contains(token)) { if (words.Count > 0) break; continue; }
            words.Add(token);
            // Two real words at most; « PULL AND BEAR », « LE RESTO », « A G DE L ILE »: small words don't count.
            if (words.Count(IsRealWord) == 2) break;
        }
        while (words.Count > 0 && !IsRealWord(words[^1])) words.RemoveAt(words.Count - 1); // « HELP.TWITCH.TV DE » -> no « DE »
        if (!words.Any(IsRealWord)) return null;
        // « GOOGLE *GOOGLE »: the same word twice is one.
        if (words.Count == 2 && words[0].Equals(words[1], StringComparison.OrdinalIgnoreCase)) words.RemoveAt(1);
        if (words.Count == 0) return null;

        var keyword = string.Join(' ', words).ToUpperInvariant();
        // A short single word (« GO », « AB ») would catch too much; and the rule must file this very row.
        if (LabelMatcher.Fold(keyword).Length < 3) return null;
        return LabelMatcher.Matches(LabelMatcher.Fold(label), LabelMatcher.Fold(keyword)) ? keyword : null;
    }
}
