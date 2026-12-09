using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AkashicRecords.Domain;

/// <summary>
/// What a line typed in the calendar's add field says, in French: « ven 19h30 dîner », « demain 8h », « 12/12
/// anniversaire Léa », « lundi » → the day and the time it names, and the rest as the title.
///
/// Understood (once each, anywhere in the line):
///  - times: 19h30, 19h, 8 h, 19:30, midi, minuit (« à » / « vers » before them is dropped);
///  - days: aujourd'hui, demain, après-demain; a weekday (lundi … dimanche, or lun. … dim. at the start of the line
///    or next to a time, since « mer », « jeu » or « sam » are words too), today included, « prochain » = after
///    today; a date 12/12, 12.12, 12/12/2027, « 12 décembre », « 1er mai 2027 » (« le » before it is dropped). A date
///    without a year that has passed this year is next year's.
/// Anything else stays in the title, as typed (first letter in capitals).
///
/// The phone has the same rule (calendar/QuickAdd.kt); both pass tests/calendar-quick-add.tsv.
/// </summary>
public static class QuickAdd
{
    public sealed record Parsed(string Title, DateOnly? Date, int? Hour, int? Minute)
    {
        public bool Understood => Date is not null || Hour is not null;
    }

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private static readonly Dictionary<string, DayOfWeek> Weekdays = new()
    {
        ["lundi"] = DayOfWeek.Monday, ["mardi"] = DayOfWeek.Tuesday, ["mercredi"] = DayOfWeek.Wednesday, ["jeudi"] = DayOfWeek.Thursday,
        ["vendredi"] = DayOfWeek.Friday, ["samedi"] = DayOfWeek.Saturday, ["dimanche"] = DayOfWeek.Sunday,
    };
    private static readonly Dictionary<string, DayOfWeek> WeekdayShort = new()
    {
        ["lun"] = DayOfWeek.Monday, ["mar"] = DayOfWeek.Tuesday, ["mer"] = DayOfWeek.Wednesday, ["jeu"] = DayOfWeek.Thursday,
        ["ven"] = DayOfWeek.Friday, ["sam"] = DayOfWeek.Saturday, ["dim"] = DayOfWeek.Sunday,
    };
    private static readonly Dictionary<string, int> Months = new()
    {
        ["janvier"] = 1, ["janv"] = 1, ["fevrier"] = 2, ["fevr"] = 2, ["fev"] = 2, ["mars"] = 3, ["avril"] = 4, ["avr"] = 4,
        ["mai"] = 5, ["juin"] = 6, ["juillet"] = 7, ["juil"] = 7, ["aout"] = 8, ["septembre"] = 9, ["sept"] = 9,
        ["octobre"] = 10, ["oct"] = 10, ["novembre"] = 11, ["nov"] = 11, ["decembre"] = 12, ["dec"] = 12,
    };
    private static readonly Regex TimeH = new(@"^([0-9]{1,2})h([0-9]{2})?$");
    private static readonly Regex TimeColon = new(@"^([0-9]{1,2}):([0-9]{2})$");
    private static readonly Regex NumDate = new(@"^([0-9]{1,2})[/.]([0-9]{1,2})(?:[/.]([0-9]{2}|[0-9]{4}))?$");
    private static readonly Regex DayNum = new(@"^([0-9]{1,2})(?:er)?$");
    private static readonly Regex Marks = new(@"\p{M}+");

    private static bool AllDigits(string s) => s.All(char.IsAsciiDigit);

    /// <summary>Lower case, no accents, no punctuation around: « Ven. » → « ven », « Août, » → « aout ».</summary>
    private static string Norm(string word) =>
        Marks.Replace(word.ToLower(French).Normalize(NormalizationForm.FormD), "")
            .Replace('’', '\'').Trim(',', ';', '.', '!', '?', '(', ')', '«', '»', '"');

    public static Parsed Parse(string text, DateOnly today)
    {
        var words = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var n = words.Select(Norm).ToArray();
        var used = new bool[words.Length];
        string? At(int i) => i >= 0 && i < n.Length ? n[i] : null;
        int? hour = null, minute = null;
        var timeAt = -1;

        // The time.
        for (var i = 0; i < words.Length; i++)
        {
            var w = n[i];
            var m = TimeH.Match(w);
            if (!m.Success) m = TimeColon.Match(w);
            (int H, int M)? hm =
                m.Success ? (int.Parse(m.Groups[1].Value), m.Groups[2].Success && m.Groups[2].Length > 0 ? int.Parse(m.Groups[2].Value) : 0)
                : w == "midi" ? (12, 0)
                : w == "minuit" ? (0, 0)
                : AllDigits(w) && w.Length is >= 1 and <= 2 && At(i + 1) == "h" ? (int.Parse(w), 0)
                : null;
            if (hm is not { } t || t.H > 23 || t.M > 59) continue;
            hour = t.H; minute = t.M; timeAt = i;
            used[i] = true;
            if (!m.Success && AllDigits(w)) used[i + 1] = true; // « 8 h »
            if (i > 0 && n[i - 1] is "a" or "vers") used[i - 1] = true;
            break;
        }
        var timeEnd = timeAt >= 0 && timeAt + 1 < used.Length && used[timeAt + 1] && AllDigits(n[timeAt]) ? timeAt + 1 : timeAt;

        // The day.
        DateOnly? date = null;
        void DropLe(int i) { if (i > 0 && !used[i - 1] && n[i - 1] == "le") used[i - 1] = true; }
        DateOnly NextOf(DayOfWeek day, bool strictlyAfter)
        {
            var d = strictlyAfter ? today.AddDays(1) : today;
            while (d.DayOfWeek != day) d = d.AddDays(1);
            return d;
        }
        DateOnly? Make(int y, int month, int day) =>
            y is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(y, month) ? new DateOnly(y, month, day) : null;
        DateOnly? WithYear(int day, int month, string? year)
        {
            int? y = year is null ? null : year.Length == 2 ? 2000 + int.Parse(year) : int.Parse(year);
            if (Make(y ?? today.Year, month, day) is not { } d) return null;
            return y is null && d < today ? Make(today.Year + 1, month, day) : d;
        }
        for (var i = 0; i < words.Length; i++)
        {
            if (used[i]) continue;
            var w = n[i];
            var nearTime = timeAt >= 0 && (i == timeAt - 1 || i == timeEnd + 1 || (i == timeAt - 2 && used[timeAt - 1]));
            var nextIsProchain = At(i + 1)?.StartsWith("prochain", StringComparison.Ordinal) == true;
            Match nm, dm;
            if (w is "aujourd'hui" or "aujourdhui") { date = today; used[i] = true; }
            else if (w == "demain") { date = today.AddDays(1); used[i] = true; }
            else if (w == "apres-demain") { date = today.AddDays(2); used[i] = true; }
            else if (w == "apres" && At(i + 1) == "demain") { date = today.AddDays(2); used[i] = true; used[i + 1] = true; }
            else if (Weekdays.ContainsKey(w) || (WeekdayShort.ContainsKey(w) && (i == 0 || nearTime || nextIsProchain)))
            {
                date = NextOf(Weekdays.TryGetValue(w, out var full) ? full : WeekdayShort[w], nextIsProchain);
                used[i] = true;
                if (nextIsProchain) used[i + 1] = true;
                DropLe(i);
            }
            else if ((nm = NumDate.Match(w)).Success)
            {
                var month = int.Parse(nm.Groups[2].Value);
                var d = month is >= 1 and <= 12
                    ? WithYear(int.Parse(nm.Groups[1].Value), month, nm.Groups[3].Success && nm.Groups[3].Length > 0 ? nm.Groups[3].Value : null)
                    : null;
                if (d is not null) { date = d; used[i] = true; DropLe(i); }
            }
            else if ((dm = DayNum.Match(w)).Success && At(i + 1) is { } monthWord && Months.TryGetValue(monthWord, out var mo))
            {
                var year = At(i + 2) is { Length: 4 } y4 && AllDigits(y4) ? y4 : null;
                var d = WithYear(int.Parse(dm.Groups[1].Value), mo, year);
                if (d is not null)
                {
                    date = d; used[i] = true; used[i + 1] = true;
                    if (year is not null) used[i + 2] = true;
                    DropLe(i);
                }
            }
            if (date is not null) break;
        }

        var rest = string.Join(" ", words.Where((_, i) => !used[i])).Trim(' ', ',', '-', '–', ':');
        var title = rest.Length > 0 ? char.ToUpper(rest[0], French) + rest[1..] : rest;
        return new Parsed(title, date, hour, minute);
    }

    /// <summary>« vendredi 11 décembre · 19:30 »: what <see cref="Parse"/> understood, to show before it is applied.</summary>
    public static string Describe(Parsed p) => string.Join(" · ", new[]
    {
        p.Date?.ToString("dddd d MMMM", French),
        p.Hour is int h ? $"{h:D2}:{p.Minute ?? 0:D2}" : null,
    }.Where(s => s is not null));

    // Words that make a line an appointment: « rdv dentiste jeudi 9h » is a Rendez-vous, not a Sortie.
    private static readonly HashSet<string> AppointmentWords = ["rdv", "rendez-vous", "dentiste", "medecin", "docteur"];

    /// <summary>The kind a line names (« rdv », « dentiste », « médecin » → Rendez-vous); null = the field's default.</summary>
    public static CalendarEventKind? GuessKind(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Norm).Any(AppointmentWords.Contains)
            ? CalendarEventKind.Rendezvous : null;
}
