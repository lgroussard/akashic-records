using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.Infrastructure.Budgeting;

// « Toujours ranger « X » ici ? », after the user changed a row's category: a user rule for X (it files the next
// statements' rows at import) and, if asked, the other rows of X already in the book moved there too.
public static class BudgetAutoFile
{
    /// <summary>Whether to offer at all: not when a user rule already files <paramref name="keyword"/> in that category.</summary>
    public static bool AlreadyRemembered(string keyword, int categoryId, BudgetRuleRepository rules)
    {
        var folded = LabelMatcher.Fold(keyword);
        return rules.GetAll().Any(r => r.CategoryId == categoryId && LabelMatcher.Fold(r.Keyword) == folded);
    }

    /// <summary>
    /// The other rows of <paramref name="keyword"/> filed elsewhere by the rules (or not filed): the ones « aussi » would
    /// move. A row filed by hand (its category is not the one the rules would give it, as the re-import tells them apart)
    /// is the user's choice and never offered.
    /// </summary>
    public static List<BudgetTransaction> Others(string keyword, int categoryId, int exceptId, BudgetTransactionRepository transactions,
        BudgetCategoryRepository categories, BudgetRuleRepository rules)
    {
        var folded = LabelMatcher.Fold(keyword);
        var (user, system, buckets) = BudgetClassification.Rules(categories, rules);
        var automatic = BudgetTransactionRepository.Classifier(user, system, buckets);
        return transactions.GetAll()
            .Where(t => t.Id != exceptId && t.CategoryId != categoryId && LabelMatcher.Matches(LabelMatcher.Fold(t.Label), folded))
            .Where(t => t.CategoryId is null || t.CategoryId == automatic(t.Label, t.Amount))
            .ToList();
    }

    /// <summary>Keeps the rule (replacing a rule of the same keyword pointing elsewhere); moves <paramref name="others"/>
    /// when given. Returns how many rows were moved.</summary>
    public static int Remember(string keyword, int categoryId, IEnumerable<BudgetTransaction>? others,
        BudgetRuleRepository rules, BudgetTransactionRepository transactions)
    {
        var folded = LabelMatcher.Fold(keyword);
        foreach (var old in rules.GetAll().Where(r => LabelMatcher.Fold(r.Keyword) == folded)) rules.Delete(old.Id);
        rules.Add(new BudgetRule { Keyword = keyword.Trim().ToUpperInvariant(), CategoryId = categoryId });
        var moved = 0;
        foreach (var t in others ?? [])
        {
            transactions.SetCategory(t.Id, categoryId);
            moved++;
        }
        return moved;
    }
}
