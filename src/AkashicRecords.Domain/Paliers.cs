using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>What a level offers after an answer.</summary>
public enum PalierOffer { None, Next, Split }

/// <summary>A transition's levels (« paliers », its TransitionStep rows): held ones, the current one, those ahead; and the one
/// question the app may ask about the current one (« Tu dois encore y penser ? »).
///
/// The question must never nag. For the whole app, over every device (its state travels with the row): at most one card
/// every <see cref="AskEveryDays"/> days; shown for that day only; left unanswered twice in a row, no more cards until the
/// user answers from the transition's page or moves a level. A fact (« un cours d'essai ») is never asked about: it is
/// ticked once it happened. The phone has the same rules (android .../organisation/Paliers.kt): change both together.</summary>
public static class Paliers
{
    public const int Often = 0, Sometimes = 1, NoLonger = 2;
    public static readonly string[] Answers = ["Souvent", "Parfois", "Plus vraiment"];

    public const int AskEveryDays = 7;
    /// <summary>The same level is not asked about again before this long.</summary>
    public const int SameLevelDays = 14;
    public const int SilentAfter = 2;
    public const int SplitAfterDays = 60;

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private static int Days(DateTime from, DateTime to) => (to.Date - from.Date).Days;

    public static TransitionStep? Current(IReadOnlyList<TransitionStep> steps) => steps.FirstOrDefault(s => !s.IsDone);

    /// <summary>Since when the current level is being worked on: the day the one before was held, or the day it was added when
    /// that is later. Null when unknown.</summary>
    public static DateTime? StartedAt(IReadOnlyList<TransitionStep> steps, TransitionStep step)
    {
        var before = steps.TakeWhile(s => s.Id != step.Id).Where(s => s.IsDone && s.DoneAt is not null).Select(s => s.DoneAt).DefaultIfEmpty(null).Max();
        return before is null || step.CreatedAt > before ? step.CreatedAt : before;
    }

    /// <summary>« depuis 3 semaines », for the current level; "" when unknown.</summary>
    public static string ForHowLong(DateTime? since, DateTime now)
    {
        if (since is not { } d) return "";
        var days = Math.Max(0, Days(d, now));
        return days switch
        {
            0 => "depuis aujourd'hui",
            1 => "depuis hier",
            < 14 => $"depuis {days} jours",
            < 60 => $"depuis {days / 7} semaines",
            _ => $"depuis {days / 30} mois",
        };
    }

    /// <summary>« depuis septembre », for a level that is held; "" when unknown.</summary>
    public static string HeldSince(DateTime? doneAt, DateTime now)
    {
        if (doneAt is not { } d) return "";
        if (Days(d, now) < 31) return "depuis le " + (d.Day == 1 ? "1er" : d.Day.ToString(French)) + d.ToString(" MMMM", French);
        return "depuis " + d.ToString(d.Year == now.Year ? "MMMM" : "MMMM yyyy", French);
    }

    /// <summary>What the page says of the current level's last answer.</summary>
    public static string EffortLabel(int? effort) => effort switch
    {
        Often => "tu dois encore y penser souvent",
        Sometimes => "tu dois encore y penser de temps en temps",
        NoLonger => "tu n'as plus vraiment besoin d'y penser",
        _ => "",
    };

    /// <summary>The level to ask about now, or null. One already shown today and not answered comes back as it is
    /// (<paramref name="alreadyShown"/>); a new one must then be marked with <see cref="MarkAsked"/>.</summary>
    public static TransitionStep? ToAsk(IEnumerable<IReadOnlyList<TransitionStep>> transitions, DateTime now, out bool alreadyShown)
    {
        alreadyShown = false;
        var all = transitions.ToList();
        var current = all.Select(steps => (Steps: steps, Step: Current(steps))).Where(x => x.Step is { IsFact: false }).ToList();
        if (current.Select(x => x.Step!).FirstOrDefault(s => s.AskOpen && s.AskedAt is { } a && Days(a, now) == 0) is { } open)
        {
            alreadyShown = true;
            return open;
        }
        var rows = all.SelectMany(s => s).ToList();
        if (rows.Any(s => s.AskedAt is { } a && Days(a, now) < AskEveryDays)) return null;
        if (rows.Sum(s => s.AskMisses) >= SilentAfter) return null;
        return current
            .Where(x => StartedAt(x.Steps, x.Step!) is not { } start || Days(start, now) >= AskEveryDays)
            .Select(x => x.Step!)
            .Where(s => s.AskedAt is not { } a || Days(a, now) >= SameLevelDays)
            .Where(s => s.EffortAt is not { } a || Days(a, now) >= AskEveryDays)
            .OrderBy(s => s.AskedAt ?? DateTime.MinValue).ThenBy(s => s.Id)
            .FirstOrDefault();
    }

    /// <summary>The card is on screen: it counts as left unanswered until it is answered.</summary>
    public static void MarkAsked(TransitionStep step, DateTime now)
    {
        step.AskedAt = now;
        step.AskOpen = true;
        step.AskMisses++;
    }

    /// <summary>An answer, from the card or the page. The same one again counts once a week at most, so two clicks on one day
    /// are not « twice in a row ». (The caller also clears AskMisses on every row: the user is listening again.)</summary>
    public static void Answer(TransitionStep step, int effort, DateTime now)
    {
        if (step.Effort != effort)
        {
            step.Effort = effort;
            step.EffortSince = now;
            step.EffortCount = 1;
        }
        else if (step.EffortAt is not { } last || Days(last, now) >= AskEveryDays) step.EffortCount++;
        else { step.AskOpen = false; return; } // the same answer the same week: the first one's day stays
        step.EffortAt = now;
        step.AskOpen = false;
    }

    /// <summary>« Plus vraiment » twice in a row: the next level. « Souvent » for two months: cut it smaller.</summary>
    public static PalierOffer Offer(TransitionStep step, DateTime now)
    {
        if (step.IsDone || step.IsFact) return PalierOffer.None;
        if (step.Effort == NoLonger && step.EffortCount >= 2) return PalierOffer.Next;
        if (step.Effort == Often && step.EffortSince is { } since && Days(since, now) >= SplitAfterDays) return PalierOffer.Split;
        return PalierOffer.None;
    }

    /// <summary>« Pas encore »: the offer starts over from now.</summary>
    public static void Decline(TransitionStep step, DateTime now)
    {
        step.EffortCount = 0;
        step.EffortSince = now;
    }
}
