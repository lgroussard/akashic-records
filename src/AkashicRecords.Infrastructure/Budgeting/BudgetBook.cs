using System.Globalization;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.Infrastructure.Budgeting;

// The budget's arithmetic and its import, apart from the screen (BudgetView) so the Budget smoke test checks
// exactly what the app runs: what is counted, how much per category, the six-month trend, and the import of a
// statement (verified re-import or add-only) followed by the classification.

// One category's line of the overview: what went out of it (or came into it) in the period.
public sealed record BudgetCategoryTotal(int? CategoryId, string Name, string Color, decimal Amount);

public sealed record BudgetSummary(
    IReadOnlyList<BudgetTransaction> Counted,
    decimal Income,
    decimal Expense,
    IReadOnlyList<BudgetCategoryTotal> Spending,
    IReadOnlyList<BudgetCategoryTotal> Earnings)
{
    public decimal Net => Income - Expense;
}

public sealed record BudgetMonth(string Month, decimal Expense, decimal Income);

public static class BudgetTotals
{
    public const string UncategorizedName = "Non classé";
    public const string UncategorizedColor = "#6F6F8C";

    public static string MonthOf(DateTime date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // Money moved to (or back from) the user's own savings is neither spent nor earned: the "Épargne" category
    // stays listed in Transactions but is left out of every total, bar and trend.
    public static IReadOnlyList<BudgetTransaction> Counted(IEnumerable<BudgetTransaction> txs, IEnumerable<BudgetCategory> categories)
    {
        var savings = categories.Where(c => BudgetDefaults.IsSavings(c.Name)).Select(c => c.Id).ToHashSet();
        return txs.Where(t => t.CategoryId is not { } cid || !savings.Contains(cid)).ToList();
    }

    // The overview of one month ("yyyy-MM"), or of everything when month is null. Every category but savings gets
    // a line in both lists (0 when nothing moved); "Non classé" is added only when it holds money.
    public static BudgetSummary Summarize(IReadOnlyList<BudgetTransaction> txs, IReadOnlyList<BudgetCategory> categories, string? month)
    {
        var scoped = Counted(month is null ? txs : txs.Where(t => MonthOf(t.Date) == month), categories);
        var income = scoped.Where(t => t.Amount > 0).Sum(t => t.Amount);
        var expense = scoped.Where(t => t.Amount < 0).Sum(t => -t.Amount);
        var cats = categories.Where(c => !BudgetDefaults.IsSavings(c.Name)).ToList();

        var spending = cats.Select(c => new BudgetCategoryTotal(c.Id, c.Name, c.Color,
            scoped.Where(t => t.CategoryId == c.Id && t.Amount < 0).Sum(t => -t.Amount))).ToList();
        var uncatOut = scoped.Where(t => t.CategoryId is null && t.Amount < 0).Sum(t => -t.Amount);
        if (uncatOut > 0) spending.Add(new BudgetCategoryTotal(null, UncategorizedName, UncategorizedColor, uncatOut));

        var earnings = cats.Select(c => new BudgetCategoryTotal(c.Id, c.Name, c.Color,
            scoped.Where(t => t.CategoryId == c.Id && t.Amount > 0).Sum(t => t.Amount))).ToList();
        var uncatIn = scoped.Where(t => t.CategoryId is null && t.Amount > 0).Sum(t => t.Amount);
        if (uncatIn > 0) earnings.Add(new BudgetCategoryTotal(null, UncategorizedName, UncategorizedColor, uncatIn));

        return new BudgetSummary(scoped, income, expense, spending, earnings);
    }

    // The operations behind one line of the overview: one category (null = « Non classé ») in one month ("yyyy-MM",
    // null = all), newest first. Also « Non classé seulement » in Transactions (null category, any month).
    public static IReadOnlyList<BudgetTransaction> InCategory(IEnumerable<BudgetTransaction> txs, int? categoryId, string? month) =>
        txs.Where(t => t.CategoryId == categoryId && (month is null || MonthOf(t.Date) == month))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).ToList();

    // Spend and income of the last `count` months that hold rows, oldest first. Savings left out.
    public static IReadOnlyList<BudgetMonth> Trend(IReadOnlyList<BudgetTransaction> txs, IReadOnlyList<BudgetCategory> categories, int count = 6)
    {
        var counted = Counted(txs, categories);
        var months = txs.Select(t => MonthOf(t.Date)).Distinct(StringComparer.Ordinal)
            .OrderByDescending(m => m, StringComparer.Ordinal).Take(count).Reverse();
        return months.Select(m => new BudgetMonth(m,
            counted.Where(t => MonthOf(t.Date) == m && t.Amount < 0).Sum(t => -t.Amount),
            counted.Where(t => MonthOf(t.Date) == m && t.Amount > 0).Sum(t => t.Amount))).ToList();
    }
}

public static class BudgetClassification
{
    // The three rule tiers the classifier runs on — user rules, merchant seeds, operation-type buckets —
    // creating any seed category on first use.
    public static (List<(string Keyword, int CategoryId, bool? Gate)> User, List<(string Keyword, int CategoryId, bool? Gate)> System, List<(string Keyword, int CategoryId, bool? Gate)> Buckets)
        Rules(BudgetCategoryRepository categories, BudgetRuleRepository rules)
    {
        var cats = categories.GetAll().ToList();
        var nextSort = cats.Count == 0 ? 0 : cats.Max(c => c.SortOrder) + 1;
        var system = new List<(string, int, bool?)>();
        var buckets = new List<(string, int, bool?)>();
        foreach (var seed in BudgetDefaults.Classification)
        {
            var cat = cats.FirstOrDefault(c => c.Name.Equals(seed.Category, StringComparison.OrdinalIgnoreCase));
            if (cat is null)
            {
                var id = categories.Add(new BudgetCategory { Name = seed.Category, Color = seed.Color, MonthlyCap = seed.Cap, SortOrder = nextSort++ });
                cat = new BudgetCategory { Id = id, Name = seed.Category, Color = seed.Color, MonthlyCap = seed.Cap };
                cats.Add(cat);
            }
            // Expense seeds may only tag money-out rows, income seeds only money-in — a merchant can
            // never sweep a salary line into its bucket, and vice versa.
            (seed.TypeBucket ? buckets : system).Add((seed.Keyword, cat.Id, seed.Income ? true : false));
        }
        // User rules are the higher tier (gate = null: they match either sign, the user picked a
        // sign-appropriate category themselves). The whole set goes in one CategorizeAll pass so
        // "most specific keyword wins" is decided across every rule, not by call order.
        var user = rules.GetAll().Select(r => (r.Keyword, r.CategoryId, (bool?)null)).ToList();
        return (user, system, buckets);
    }

    // Classifies every row still without a category; manual choices never move. Returns how many got one.
    public static int ApplyAll(BudgetTransactionRepository transactions, BudgetCategoryRepository categories, BudgetRuleRepository rules)
    {
        var (user, system, buckets) = Rules(categories, rules);
        return transactions.CategorizeAll(user, system, buckets);
    }

    // After a row typed by hand or a new rule (« ＋ Régler »): the user's rules only, all at once so the most precise
    // keyword wins (not the first rule in the list); rows still without a category only. Returns how many got one.
    public static int ApplyUserRules(BudgetTransactionRepository transactions, BudgetRuleRepository rules)
    {
        var user = rules.GetAll().Select(r => (r.Keyword, r.CategoryId, (bool?)null)).ToList();
        return transactions.CategorizeAll(user, []);
    }
}

// What one import did. Replaced = the statement was proven against the bank's figures and now is the truth for its
// period (Inserted / Updated / Deleted / Unchanged); otherwise rows were only added (Added / Duplicates).
public sealed record StatementImportOutcome(
    StatementCheck Check, bool Replaced, int Inserted, int Updated, int Deleted, int Unchanged, int Added, int Duplicates, int Classified)
{
    public string Text => Replaced
        ? $"{Inserted} opération(s) ajoutée(s), {Updated} corrigée(s), {Deleted} en trop retirée(s), {Unchanged} déjà à jour"
        : $"{Added} opération(s) importée(s), {Duplicates} doublon(s) ignoré(s)";
}

public static class StatementImport
{
    public static StatementImportOutcome Run(StatementParseResult parse, string source, DateTime now,
        BudgetTransactionRepository transactions, BudgetCategoryRepository categories, BudgetRuleRepository rules)
    {
        var check = StatementCheck.Of(parse);
        var incoming = StatementReimport.WithIds(parse.Rows);
        StatementImportOutcome outcome;
        if (check.Status == StatementCheckStatus.Verified && parse.BankFigures is { PeriodStart: { } start, PeriodEnd: { } end })
        {
            // Proven complete against the bank's own totals: the statement becomes the truth for its
            // period — leftovers of an older, worse read are relabelled or removed, not kept beside it.
            var (user, system, buckets) = BudgetClassification.Rules(categories, rules);
            var plan = StatementReimport.Plan(incoming, transactions.GetImportedInPeriod(start, end),
                BudgetTransactionRepository.Classifier(user, system, buckets));
            transactions.ApplyReimport(plan, source, now);
            outcome = new(check, true, plan.Inserts.Count, plan.Updates.Count, plan.Deletes.Count, plan.Unchanged, 0, 0, 0);
        }
        else
        {
            // Not provable (CSV, or a read that disagrees with the bank): only ever add, never remove.
            int added = 0, dupes = 0;
            foreach (var n in incoming)
            {
                if (transactions.ExistsByExternalId(n.ExternalId)) { dupes++; continue; }
                transactions.Add(new BudgetTransaction
                {
                    Date = n.Row.Date, Label = n.Row.Label, Amount = n.Row.Amount,
                    Source = source, ExternalId = n.ExternalId, ImportedAt = now
                });
                added++;
            }
            outcome = new(check, false, 0, 0, 0, 0, added, dupes, 0);
        }

        // Classify the fresh rows in one managed pass: the user's own rules first (higher tier), then the
        // built-in merchant/income seeds fill the rest; only still-NULL rows move.
        return outcome with { Classified = BudgetClassification.ApplyAll(transactions, categories, rules) };
    }
}
