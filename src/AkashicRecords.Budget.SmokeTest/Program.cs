using System.Globalization;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Budgeting;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

// The Budget's money logic, end to end, on made-up statements: what the overview counts, how rows get their category,
// how a statement is proven against the bank's figures, the CSV reader, and the verified re-import (the statement
// becomes the truth for its period, manual choices survive). Runs in this program's own output folder (never the app's).
//
//   dotnet run --project src/AkashicRecords.Budget.SmokeTest
//   dotnet run --project src/AkashicRecords.Budget.SmokeTest -- real <folder of PDF statements> [--db <akashic.db>] [--snapshots <folder>]
//
// `real` reads the user's own HelloBank PDFs with the app's reader. Nothing of them is written into the repository:
// each must still prove itself against the bank's totals, and the rows read are compared with the ones saved the
// previous time (snapshots, outside the repository), so a change to the reader that alters any row shows up. With
// --db (a copy is taken first, the database is never written), the rows the app holds for each statement period
// are compared with the statement.

var failures = 0;
var passed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "    ok    " : "    ECHEC ") + what);
    if (ok) passed++; else failures++;
}
void Section(string title) => Console.WriteLine($"\n[{title}]");
var fr = CultureInfo.GetCultureInfo("fr-FR");
string Eur(decimal v) => v.ToString("#,##0.00", fr) + " €";
DateTime D(string iso) => DateTime.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

if (args.Length >= 2 && args[0] == "real") return RealStatements.Run(args.Skip(1).ToArray());

// ------------------------------------------------------------------ 1. Totals (BudgetTotals)
Section("1. Totaux de la vue d'ensemble : l'épargne hors des totaux, « Non classé », mois, tendance");
{
    var cats = new List<BudgetCategory>
    {
        new() { Id = 1, Name = "Courses", Color = "#111111" },
        new() { Id = 2, Name = "Épargne", Color = "#222222" },
        new() { Id = 3, Name = "Salaire", Color = "#333333" },
    };
    BudgetTransaction T(string date, string label, decimal amount, int? cat) => new() { Date = D(date), Label = label, Amount = amount, CategoryId = cat };
    var txs = new List<BudgetTransaction>
    {
        T("2026-11-02", "VIR SALAIRE", 1800m, 3),
        T("2026-11-05", "CB CARREFOUR", -23.45m, 1),
        T("2026-11-06", "CB CARREFOUR", -10.05m, 1),
        T("2026-11-10", "VIR EPARGNE", -8000m, 2),     // to savings: neither spent
        T("2026-11-12", "VIR EPARGNE", 300m, 2),       // back from savings: neither earned
        T("2026-11-14", "CB BARNABE", -12.50m, null),
        T("2026-11-15", "REMBOURSEMENT ?", 20m, null),
        T("2026-10-03", "CB CARREFOUR", -40m, 1),
        T("2026-10-28", "VIR SALAIRE", 1700m, 3),
    };
    var nov = BudgetTotals.Summarize(txs, cats, "2026-11");
    Check(nov.Income == 1820m && nov.Expense == 46m && nov.Net == 1774m,
        $"novembre : revenus {Eur(nov.Income)}, dépenses {Eur(nov.Expense)}, solde {Eur(nov.Net)} (8 000 € vers l'épargne et 300 € revenus de l'épargne hors des totaux)");
    Check(nov.Counted.Count == 5 && nov.Counted.All(t => t.CategoryId != 2), "les opérations d'épargne restent hors du compte (5 comptées sur 7)");
    Check(nov.Spending.All(s => s.Name != "Épargne") && nov.Earnings.All(s => s.Name != "Épargne"), "pas de ligne « Épargne » dans les barres");
    Check(nov.Spending.Single(s => s.Name == "Courses").Amount == 33.50m, "Courses : 33,50 € (deux passages)");
    Check(nov.Spending.Single(s => s.Name == BudgetTotals.UncategorizedName).Amount == 12.50m
          && nov.Earnings.Single(s => s.Name == BudgetTotals.UncategorizedName).Amount == 20m,
        "« Non classé » : 12,50 € sortis, 20 € entrés");
    Check(nov.Spending.Where(s => s.CategoryId is not null).Sum(s => s.Amount) + 12.50m == nov.Expense
          && nov.Earnings.Sum(s => s.Amount) == nov.Income, "la somme des barres égale les totaux");
    var oct = BudgetTotals.Summarize(txs, cats, "2026-10");
    Check(oct.Income == 1700m && oct.Expense == 40m && oct.Spending.All(s => s.Name != BudgetTotals.UncategorizedName),
        "octobre seul : 1 700 € / 40 €, pas de « Non classé » quand il est vide");
    var all = BudgetTotals.Summarize(txs, cats, null);
    Check(all.Income == 3520m && all.Expense == 86m, "toute la période : 3 520 € / 86 €");
    var trend = BudgetTotals.Trend(txs, cats);
    Check(trend.Count == 2 && trend[0].Month == "2026-10" && trend[1].Month == "2026-11" && trend[1].Expense == 46m && trend[1].Income == 1820m,
        "tendance : octobre puis novembre, mêmes chiffres que la vue d'ensemble");
    var many = Enumerable.Range(1, 9).Select(m => T($"2026-{m:00}-10", "CB", -m, 1)).ToList();
    var t6 = BudgetTotals.Trend(many, cats);
    Check(t6.Count == 6 && t6[0].Month == "2026-04" && t6[5].Month == "2026-09", "tendance : les 6 derniers mois, du plus ancien au plus récent");
}

// ------------------------------------------------------------------ 2. Classifier (pure)
Section("2. Classement automatique : règles perso d'abord, le mot le plus précis gagne, sens des montants");
{
    var user = new List<(string, int, bool?)> { ("tahini", 10, null), ("carrefour city", 11, null), ("noël", 12, null) };
    var system = new List<(string, int, bool?)>
    {
        ("CARREFOUR", 1, false), ("UBER", 2, false), ("UBER EATS", 3, false), ("SALAIRE", 4, true), ("FREE", 5, false),
    };
    var buckets = new List<(string, int, bool?)> { ("PRLV", 6, false), ("CARTE", 7, false) };
    var classify = BudgetTransactionRepository.Classifier(user, system, buckets);
    (string Label, decimal Amount, int? Expected, string Why)[] cases =
    [
        ("CB CARREFOUR CITY 0411", -23m, 11, "une règle perso passe avant une graine plus générale"),
        ("CB CARREFOURMARKET NANTES", -10m, 1, "mot de 5 lettres ou plus : trouvé même collé"),
        ("CB UBER EATS PARIS", -15m, 3, "UBER EATS l'emporte sur UBER (le plus précis)"),
        ("UBER TRIP", -8m, 2, "UBER seul : transports"),
        ("VIR SALAIRE NOV", 2000m, 4, "une graine de revenu classe une entrée d'argent"),
        ("SALAIRE AVANCE", -50m, null, "… mais jamais une sortie"),
        ("PRLV SEPA FREE MOBILE", -20m, 5, "un marchand l'emporte sur le type d'opération (PRLV)"),
        ("PRLV SEPA EDF", -60m, 6, "sans marchand connu : le type d'opération"),
        ("FREIN VELO", -30m, null, "un mot court ne se cache pas dans un autre (FREE ≠ FREIN)"),
        ("EPICERIE TAHINI", 5m, 10, "une règle perso vaut dans les deux sens"),
        ("CB NOEL STORE", -9m, 12, "les accents ne comptent pas (noël = NOEL)"),
        ("CB BARNABE", -12m, null, "inconnu : reste non classé"),
    ];
    foreach (var (label, amount, expected, why) in cases)
    {
        var got = classify(label, amount);
        Check(got == expected, $"{why} : « {label} » {Eur(amount)} -> {got?.ToString() ?? "rien"}");
    }
}

// ------------------------------------------------------------------ 3. StatementCheck
Section("3. Preuve d'un relevé : totaux de la banque, soldes, période");
StatementParseResult Statement(IReadOnlyList<ParsedRow> rows, StatementBankFigures? figures) =>
    new(true, null, rows, "pdf", null, null, null, null, null, false, 0, figures);
var period = (Start: D("2026-10-15"), End: D("2026-11-16"));
var novRows = new List<ParsedRow>
{
    new(D("2026-10-20"), "CB CARREFOUR 2010", -23.45m),
    new(D("2026-10-20"), "CB CARREFOUR 2010", -23.45m),   // two identical tickets the same day: two operations
    new(D("2026-11-02"), "VIR SALAIRE NOV", 1800m),
    new(D("2026-11-05"), "PRLV SEPA EDF", -60m),
    new(D("2026-11-10"), "VIR CPTE A CPTE EMIS /MOTIF EPARGNE", -500m),
    new(D("2026-11-16"), "CB UBER EATS 1611", -15.90m),   // on the statement's last day
};
StatementBankFigures Figures(decimal debit, decimal credit, decimal open, decimal close) =>
    new(debit, credit, period.Start, open, period.End, close);
var good = Figures(622.80m, 1800m, 1000m, 2177.20m);
{
    var ok = StatementCheck.Of(Statement(novRows, good));
    Check(ok.Status == StatementCheckStatus.Verified, $"lecture complète : prouvée ({ok.Summary})");
    var missing = StatementCheck.Of(Statement(novRows.Skip(1).ToList(), good));
    Check(missing.Status == StatementCheckStatus.Mismatch && missing.Summary.Contains("débits"), $"une opération manquante : écart signalé ({missing.Summary})");
    var flipped = novRows.Select((r, i) => i == 3 ? r with { Amount = 60m } : r).ToList();
    Check(StatementCheck.Of(Statement(flipped, good)).Status == StatementCheckStatus.Mismatch, "un montant au mauvais signe : écart signalé");
    var balance = StatementCheck.Of(Statement(novRows, Figures(622.80m, 1800m, 1000m, 2000m)));
    Check(balance.Status == StatementCheckStatus.Mismatch && balance.Summary.Contains("soldes"), "soldes qui ne s'enchaînent pas : écart signalé");
    var outside = novRows.Select((r, i) => i == 2 ? r with { Date = D("2026-10-15") } : r).ToList(); // the start day belongs to the previous statement
    Check(StatementCheck.Of(Statement(outside, good)).Summary.Contains("hors de la période"), "une opération hors de la période : signalée");
    Check(StatementCheck.Of(Statement(novRows, null)).Status == StatementCheckStatus.Unverified, "sans chiffres de la banque (CSV) : non prouvé, rien à comparer");
}

// ------------------------------------------------------------------ 4. CSV reader
Section("4. Lecture des exports CSV : montants à la française, colonnes débit / crédit");
{
    var importer = new StatementImporter();
    var a = importer.ParseText("Date;Libellé;Montant\n05/11/2026;CB CARREFOUR 0411;-23,45\n06/11/2026;VIR SALAIRE;1 234,56\n07/11/2026;FRAIS;(50,00)\n", "test");
    Check(a.Success && a.Rows.Select(r => r.Amount).SequenceEqual([-23.45m, 1234.56m, -50m]) && a.Rows[0].Date == D("2026-11-05"),
        $"« ; », virgule décimale, espace des milliers, (50,00) négatif [{string.Join(" | ", a.Rows.Select(r => $"{r.Date:dd/MM} {r.Amount}"))}]");
    var b = importer.ParseText("Date;Libellé;Débit;Crédit\n05/11/2026;PRLV EDF;60,00;\n06/11/2026;VIREMENT RECU;;100,00\n", "test");
    Check(b.Success && b.Rows.Select(r => r.Amount).SequenceEqual([-60m, 100m]), $"colonnes débit / crédit : -60 et +100 [{string.Join(" | ", b.Rows.Select(r => r.Amount))}]");
    var c = importer.ParseText("Date;Libellé;Montant\n", "test");
    Check(!c.Success, $"un export sans opérations est refusé ({c.Error})");
}

// ------------------------------------------------------------------ 5. Import into a database
Section("5. Import dans la base : relevé prouvé = vérité de sa période, choix manuels gardés, jamais de doublon");
{
    var dbPath = Path.Combine(AppPaths.Base, "data", "akashic.db");
    foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" }) if (File.Exists(f)) File.Delete(f);
    var factory = new SqliteConnectionFactory();
    new SchemaInitializer(factory).EnsureCreated();
    var txRepo = new BudgetTransactionRepository(factory);
    var catRepo = new BudgetCategoryRepository(factory);
    var ruleRepo = new BudgetRuleRepository(factory);
    var now = new DateTime(2026, 12, 8, 20, 0, 0);
    BudgetTransaction Row(string label) => txRepo.GetAll().Single(t => t.Label == label);
    int? CatId(string name) => catRepo.GetAll().FirstOrDefault(c => c.Name == name)?.Id;

    // A row typed by hand inside the period, and an older, worse read of the statement (add-only: not proven).
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-03"), Label = "Marché", Amount = -12m, Source = "manuel", ImportedAt = now });
    var oldRead = Statement(
    [
        new(D("2026-11-02"), "VIR SALAIRE NOV.", 1800m),
        new(D("2026-11-05"), "PRLV SEPA E DF", -60m),
        new(D("2026-11-07"), "FANTOME LU DE TRAVERS", -9.99m),
    ], null);
    var first = StatementImport.Run(oldRead, "ancien.pdf", now, txRepo, catRepo, ruleRepo);
    Check(!first.Replaced && first.Added == 3, $"une lecture non prouvée ne fait qu'ajouter ({first.Text})");
    var mine = catRepo.Add(new BudgetCategory { Name = "Revenus perso", Color = "#444444" });
    txRepo.SetCategory(Row("VIR SALAIRE NOV.").Id, mine); // the user's own choice

    var proven = StatementImport.Run(Statement(novRows, good), "RLV_novembre.pdf", now, txRepo, catRepo, ruleRepo);
    Check(proven.Replaced && proven.Check.Status == StatementCheckStatus.Verified, "le relevé prouvé remplace sa période");
    Check(proven.Updated == 2 && proven.Inserted == 4 && proven.Deleted == 1 && proven.Unchanged == 0, $"2 corrigées, 4 ajoutées, 1 en trop retirée ({proven.Text})");
    var rows = txRepo.GetAll();
    Check(rows.Count == 7, $"7 opérations : les 6 du relevé et celle tapée à la main (il y en a {rows.Count})");
    Check(rows.All(t => t.Label != "FANTOME LU DE TRAVERS") && rows.All(t => t.Label != "PRLV SEPA E DF"), "l'opération absente du relevé est retirée, le libellé abîmé corrigé");
    Check(Row("Marché").Amount == -12m && Row("Marché").Source == "manuel", "l'opération tapée à la main n'est pas touchée");
    Check(Row("VIR SALAIRE NOV").CategoryId == mine, "la catégorie choisie à la main survit à la correction du libellé");
    Check(rows.Count(t => t.Label == "CB CARREFOUR 2010") == 2, "deux tickets identiques le même jour : deux opérations");
    Check(rows.Count(t => t.Date == D("2026-11-16")) == 1, "l'opération du dernier jour du relevé est comptée une fois");
    Check(Row("VIR CPTE A CPTE EMIS /MOTIF EPARGNE").CategoryId == CatId("Épargne"), "le virement vers l'épargne est classé « Épargne »");
    Check(Row("CB UBER EATS 1611").CategoryId == CatId("Restaurants"), "UBER EATS est classé « Restaurants » (pas « Transports »)");

    var again = StatementImport.Run(Statement(novRows, good), "RLV_novembre.pdf", now, txRepo, catRepo, ruleRepo);
    Check(again.Unchanged == 6 && again.Inserted + again.Updated + again.Deleted == 0 && txRepo.GetAll().Count == 7,
        $"réimporter le même relevé ne change rien ({again.Text})");

    var bad = StatementImport.Run(Statement(novRows.Skip(1).ToList(), good), "RLV_abime.pdf", now, txRepo, catRepo, ruleRepo);
    Check(!bad.Replaced && bad.Check.Status == StatementCheckStatus.Mismatch && txRepo.GetAll().Count == 7,
        $"une lecture en écart avec la banque n'enlève rien ({bad.Text} — {bad.Check.Summary})");

    // The user's manual category is never overwritten by a later classification, and a user rule fills the rest.
    var food = CatId("Courses")!.Value;
    txRepo.SetCategory(Row("PRLV SEPA EDF").Id, food);
    ruleRepo.Add(new BudgetRule { Keyword = "barnabe", CategoryId = food });
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-20"), Label = "CB BARNABE 2011", Amount = -7m, Source = "manuel", ImportedAt = now });
    BudgetClassification.ApplyAll(txRepo, catRepo, ruleRepo);
    Check(Row("PRLV SEPA EDF").CategoryId == food && Row("CB BARNABE 2011").CategoryId == food, "un classement manuel ne bouge plus ; une règle perso classe le reste");

    var sum = BudgetTotals.Summarize(txRepo.GetAll(), catRepo.GetAll(), "2026-11");
    Check(sum.Income == 1800m && sum.Expense == 60m + 15.90m + 12m + 7m,
        $"novembre depuis la base : revenus {Eur(sum.Income)}, dépenses {Eur(sum.Expense)} (les 500 € d'épargne hors du compte)");
    Check(txRepo.GetAll().All(t => t.Date.TimeOfDay == TimeSpan.Zero), "les dates sont des jours (pas d'heure qui ferait sortir une opération de sa période)");

    var csv = new StatementImporter().ParseText("Date;Libellé;Montant\n01/12/2026;CB CARREFOUR;-5,00\n02/12/2026;CB CARREFOUR;-5,00\n", "export");
    var c1 = StatementImport.Run(csv, "export.csv", now, txRepo, catRepo, ruleRepo);
    var c2 = StatementImport.Run(csv, "export.csv", now, txRepo, catRepo, ruleRepo);
    Check(c1.Added == 2 && c2.Added == 0 && c2.Duplicates == 2, $"un CSV importé deux fois : la deuxième fois, que des doublons ({c2.Text})");

    // « Toujours ranger ici ? » (BudgetAutoFile): the rule kept, the other rows of the shop moved, an old rule replaced.
    var fun = CatId("Divertissement") ?? catRepo.Add(new BudgetCategory { Name = "Divertissement", Color = "#444444" });
    foreach (var (day, amount) in new[] { ("2026-11-20", -6m), ("2026-11-21", -9m), ("2026-11-22", -11m) })
        txRepo.Add(new BudgetTransaction { Date = D(day), Label = $"DU {day[8..]}1126 PAY*CINE LUMIERE 23.11", Amount = amount, Source = "manuel", ImportedAt = now });
    var handFiled = Row("DU 201126 PAY*CINE LUMIERE 23.11");
    txRepo.SetCategory(handFiled.Id, food); // a choice made by hand: never moved by « aussi »
    var picked = Row("DU 221126 PAY*CINE LUMIERE 23.11");
    txRepo.SetCategory(picked.Id, fun);
    var kw = BudgetKeyword.Suggest(picked.Label)!;
    var others = BudgetAutoFile.Others(kw, fun, picked.Id, txRepo, catRepo, ruleRepo);
    Check(kw == "CINE LUMIERE" && !BudgetAutoFile.AlreadyRemembered(kw, fun, ruleRepo) && others.Count == 1
          && others[0].Label.StartsWith("DU 211126"),
        $"toujours ranger ici : « {kw} » proposé, 1 autre opération à déplacer (pas celle rangée à la main)");
    var movedRows = BudgetAutoFile.Remember(kw, fun, others, ruleRepo, txRepo);
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-25"), Label = "DU 251126 CINE LUMIERE 26.11", Amount = -8m, Source = "manuel", ImportedAt = now });
    BudgetClassification.ApplyAll(txRepo, catRepo, ruleRepo);
    Check(movedRows == 1 && txRepo.GetAll().Where(t => t.Label.Contains("CINE LUMIERE") && t.Id != handFiled.Id).All(t => t.CategoryId == fun)
          && Row(handFiled.Label).CategoryId == food && BudgetAutoFile.AlreadyRemembered(kw, fun, ruleRepo),
        "toujours ranger ici : la règle gardée, l'autre opération déplacée, celle rangée à la main laissée, la suivante rangée à l'import");
    BudgetAutoFile.Remember("cine lumiere", food, null, ruleRepo, txRepo);
    Check(ruleRepo.GetAll().Count(r => LabelMatcher.Fold(r.Keyword) == "cine lumiere") == 1 && BudgetAutoFile.AlreadyRemembered(kw, food, ruleRepo),
        "toujours ranger ici : une règle du même nom vers une autre catégorie est remplacée, pas doublée");

    // Manual add and « ＋ Régler »: the user's rules together, the most precise keyword wins (not the first in the list).
    ruleRepo.Add(new BudgetRule { Keyword = "ZEPHYRMART", CategoryId = food });
    ruleRepo.Add(new BudgetRule { Keyword = "ZEPHYRMART CAFE", CategoryId = fun });
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-26"), Label = "CB ZEPHYRMART CAFE 2611", Amount = -4m, Source = "manuel", ImportedAt = now });
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-27"), Label = "CB ZEPHYRMART 2711", Amount = -30m, Source = "manuel", ImportedAt = now });
    var byUserRules = BudgetClassification.ApplyUserRules(txRepo, ruleRepo);
    Check(byUserRules == 2 && Row("CB ZEPHYRMART CAFE 2611").CategoryId == fun && Row("CB ZEPHYRMART 2711").CategoryId == food,
        "ajout à la main / « Régler » : le mot-clé le plus précis gagne");

    // A click on an envelope: that category's operations of that month, newest first; « Non classé seulement ».
    var funNov = BudgetTotals.InCategory(txRepo.GetAll(), fun, "2026-11");
    var allRows = txRepo.GetAll();
    Check(funNov.Count > 0 && funNov.All(t => t.CategoryId == fun && t.Date.Month == 11)
          && funNov.Count == allRows.Count(t => t.CategoryId == fun && BudgetTotals.MonthOf(t.Date) == "2026-11")
          && funNov.Zip(funNov.Skip(1)).All(p => p.First.Date >= p.Second.Date)
          && BudgetTotals.InCategory(allRows, fun, "2026-10").Count == 0
          && BudgetTotals.InCategory(allRows, null, null).Count == allRows.Count(t => t.CategoryId is null),
        $"une enveloppe cliquée : ses {funNov.Count} opérations du mois ; « Non classé seulement »");

    // « ＋ Régler » (BudgetAutoFile.AddRule): a rule typed in the panel also moves the rows a built-in rule had filed;
    // a row filed by hand, or one a more precise rule keeps, stays; the statement's re-import then keeps the move.
    var restaurants = CatId("Restaurants")!.Value;
    Check(Row("CB UBER EATS 1611").CategoryId == restaurants, "avant la règle : UBER EATS rangé par la règle intégrée");
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-17"), Label = "CB UBER EATS 1711", Amount = -14m, Source = "manuel", ImportedAt = now });
    txRepo.SetCategory(Row("CB UBER EATS 1711").Id, food); // by hand
    ruleRepo.Add(new BudgetRule { Keyword = "UBER EATS PASS", CategoryId = food });
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-18"), Label = "CB UBER EATS PASS 1811", Amount = -5m, Source = "manuel", ImportedAt = now });
    BudgetClassification.ApplyUserRules(txRepo, ruleRepo);
    txRepo.Add(new BudgetTransaction { Date = D("2026-11-19"), Label = "CB UBER EATS 1911", Amount = -11m, Source = "manuel", ImportedAt = now }); // no category yet
    var movedByRule = BudgetAutoFile.AddRule("uber eats", fun, txRepo, catRepo, ruleRepo);
    Check(movedByRule == 2 && Row("CB UBER EATS 1611").CategoryId == fun && Row("CB UBER EATS 1911").CategoryId == fun,
        $"« Régler » : la ligne rangée par la règle intégrée et celle sans catégorie déplacées ({movedByRule} déplacée(s))");
    Check(Row("CB UBER EATS 1711").CategoryId == food && Row("CB UBER EATS PASS 1811").CategoryId == food,
        "« Régler » : la ligne rangée à la main et celle d'une règle plus précise ne bougent pas");
    var afterRule = StatementImport.Run(Statement(novRows, good), "RLV_novembre.pdf", now, txRepo, catRepo, ruleRepo);
    Check(afterRule.Updated == 0 && afterRule.Deleted == 0 && Row("CB UBER EATS 1611").CategoryId == fun,
        $"« Régler » puis réimport du relevé : la ligne reste dans la catégorie de la règle ({afterRule.Text})");
    Check(BudgetAutoFile.AddRule("uber eats", fun, txRepo, catRepo, ruleRepo) == 0, "« Régler » une seconde fois : rien à déplacer");
}

// ------------------------------------------------------------------ Shop names for « toujours ranger ici ? »
Section("Nom du commerce lu dans un libellé (BudgetKeyword)");
foreach (var (label, expected) in new (string, string?)[]
{
    ("DU 131126 PAY*FRITERIE TA 16.11", "FRITERIE TA"),
    ("FACTURE(S) CARTE 4974XXXXXXXX1234 DU 101126 ACMEAI* SUBS D04 TR29 DUBL 12.11", "ACMEAI"),
    ("DU 230926 CARREFOUR CITY NANTES 24.09", "CARREFOUR CITY"),
    ("DU 190826 BOULANGERIE NANTES 20.08", "BOULANGERIE"),
    ("DU 180926 VEGAN PLACE 10 CHAMPAGNE- 21.09", "VEGAN PLACE"),
    ("DU 220926 GOOGLE *GOOGLE 23.09", "GOOGLE"),
    ("DU 031026 PULL AND BEAR NANTES 05.10", "PULL AND BEAR"),
    ("DU 040926 A G DE L ILE NANTES 07.09", "A G DE L ILE"),
    ("FACTURE(S) CARTE 4974XXXXXXXX1234 DU 060926 HELP.STREAM.TV DE 80807 MUENCH 07.09", "HELP.STREAM.TV"),
    ("DU 071026 UBER *EATS HELP 09.10", "UBER EATS"),
    ("DU 311026 SAS NPEV DISTRI NANTES 02.11", "NPEV DISTRI"),
    ("DU 121126 SERVICE NAVIGO PARIS2209524/ 16.11", "SERVICE NAVIGO"),
    ("PRLV SEPA SOME CHARITY FRANCE 19.08", "SOME CHARITY"),
    ("VIR SEPA RECU /DE SAS ACME /MOTIF 09/2026 XYZ 30.09", "ACME"),
    ("VIR SEPA INSTANT RECU /DE M. DUPONT 18.08", "DUPONT"),
    ("VIR SEPA INSTANT EMIS /MOTIF VETEMENTS 18.07", null),
    ("VIR CPTE A CPTE EMIS /MOTIF EPARGNE /BEN 16.11", null),
    ("CB CARREFOUR", null),
})
{
    var got = BudgetKeyword.Suggest(label);
    Check(got == expected, $"« {label} » → {(got is null ? "rien" : "« " + got + " »")}" + (got == expected ? "" : $" (attendu {(expected ?? "rien")})"));
}

Console.WriteLine($"\n{passed} verifications reussies, {failures} en echec.");
return failures == 0 ? 0 : 1;

// The user's own statements, read locally. See the top of this file.
static class RealStatements
{
    // ..\akashic-tools\budget-statements\snapshots next to the repository (the folder holding AkashicRecords.sln).
    private static string DefaultSnapshots()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AkashicRecords.sln"))) dir = dir.Parent;
        var parent = dir?.Parent?.FullName ?? Directory.GetCurrentDirectory();
        return Path.Combine(parent, "akashic-tools", "budget-statements", "snapshots");
    }

    public static int Run(string[] args)
    {
        var folder = args[0];
        string? db = null;
        // Default: akashic-tools beside the repository (check-budget.ps1 passes --snapshots the same way).
        var snapshots = DefaultSnapshots();
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (args[i] == "--db") db = args[++i];
            else if (args[i] == "--snapshots") snapshots = args[++i];
        }
        Directory.CreateDirectory(snapshots);
        var failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "    ok    " : "    ECHEC ") + what);
            if (!ok) failures++;
        }

        SqliteConnection? copy = null;
        if (db is not null)
        {
            // A copy through SQLite's own backup (the WAL included): the app's database is only read.
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly }.ToString());
            source.Open();
            copy = new SqliteConnection("Data Source=:memory:");
            copy.Open();
            source.BackupDatabase(copy);
            using var cmd = copy.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM BudgetTransaction WHERE length(Date) <> 10";
            var odd = (long)cmd.ExecuteScalar()!;
            Console.WriteLine($"\n[Base de l'app : {db}]");
            Check(odd == 0, $"toutes les dates sont des jours « aaaa-mm-jj » ({odd} autre(s))");
        }

        var files = Directory.GetFiles(folder, "RLV_*.pdf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) { Console.WriteLine($"Aucun relevé RLV_*.pdf dans {folder}."); return 1; }
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            Console.WriteLine($"\n[{name}]");
            var parse = new StatementImporter().ParseFile(file);
            var check = StatementCheck.Of(parse);
            Check(check.Status == StatementCheckStatus.Verified, $"{parse.Rows.Count} opérations — {check.Summary}");
            var lines = StatementReimport.WithIds(parse.Rows).Select(r => r.ExternalId).ToList();

            var snap = Path.Combine(snapshots, Path.GetFileNameWithoutExtension(name) + ".rows.txt");
            if (!File.Exists(snap))
            {
                File.WriteAllLines(snap, lines);
                Console.WriteLine($"    note  lecture enregistrée pour les prochaines fois ({snap})");
            }
            else
            {
                var before = File.ReadAllLines(snap);
                var gone = before.Except(lines).ToList();
                var added = lines.Except(before).ToList();
                Check(gone.Count == 0 && added.Count == 0, "même lecture que la dernière fois" +
                    string.Concat(gone.Select(g => "\n          - " + g)) + string.Concat(added.Select(a => "\n          + " + a)));
            }

            if (copy is not null && parse.BankFigures is { PeriodStart: { } start, PeriodEnd: { } end } && check.Status == StatementCheckStatus.Verified)
            {
                using var cmd = copy.CreateCommand();
                cmd.CommandText = "SELECT ExternalId FROM BudgetTransaction WHERE Source <> 'manuel' AND Date > $s AND Date <= $e";
                cmd.Parameters.AddWithValue("$s", start.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("$e", end.ToString("yyyy-MM-dd"));
                var held = new List<string>();
                using (var r = cmd.ExecuteReader()) while (r.Read()) held.Add(r.IsDBNull(0) ? "(sans identifiant)" : r.GetString(0));
                var extra = held.Except(lines).ToList();
                var absent = lines.Except(held).ToList();
                Check(extra.Count == 0 && absent.Count == 0 && held.Count == lines.Count,
                    $"la base de l'app tient exactement ce relevé ({held.Count} opérations du {start:dd/MM} au {end:dd/MM})" +
                    string.Concat(absent.Select(a => "\n          manque : " + a)) + string.Concat(extra.Select(x => "\n          en trop : " + x)));
            }
        }
        copy?.Dispose();
        Console.WriteLine(failures == 0 ? "\nTous les relevés sont conformes." : $"\n{failures} vérification(s) en échec.");
        return failures == 0 ? 0 : 1;
    }
}
