namespace AkashicRecords.Domain;

// Journaux → Références → « Séance de croquis »: pictures of the chosen boards, one after the other, each for the same
// time. Same two tables on the phone (data/Sketches.kt), synchronised.
public sealed class SketchSession
{
    public int Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public int Seconds { get; set; }
    /// <summary>The titles of the boards drawn from, as shown (« Poses, Plantes »): kept as text, a board may go.</summary>
    public string Boards { get; set; } = string.Empty;
    /// <summary>The photo of the sheet (media\sketches\…), when one was added.</summary>
    public string? SheetPath { get; set; }
}

/// <summary>Which pictures a session shows. Same rules on the phone (references/SketchRules.kt): change both.</summary>
public static class SketchDraw
{
    public static readonly int[] Durations = [30, 120, 300];
    public const int DefaultCount = 10;
    public const int MaxCount = 50;

    /// <summary>
    /// Up to <paramref name="count"/> of <paramref name="images"/>, none twice: those never seen first, then those seen
    /// the longest ago, by day (within a day, chance decides: a second round is not the first one again). The ones kept
    /// are shown in a random order. Fewer pictures than asked: all of them.
    /// </summary>
    public static List<T> Pick<T>(IEnumerable<T> images, Func<T, DateTime?> lastSeen, int count, Random random)
    {
        var kept = images
            .Select(image => (Image: image, Day: lastSeen(image)?.Date ?? DateTime.MinValue, Chance: random.NextDouble()))
            .OrderBy(x => x.Day).ThenBy(x => x.Chance)
            .Take(Math.Max(0, count)).Select(x => x.Image).ToList();
        for (var i = kept.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (kept[i], kept[j]) = (kept[j], kept[i]);
        }
        return kept;
    }

    /// <summary>« 30 s », « 2 min ».</summary>
    public static string DurationText(int seconds) => seconds < 60 ? $"{seconds} s" : $"{seconds / 60} min";

    /// <summary>« 10 images de 2 min : 20 minutes ».</summary>
    public static string PlanText(int images, int seconds)
    {
        var total = images * seconds;
        var length = total < 60 ? $"{total} secondes"
            : total % 60 != 0 ? $"{total / 60} min {total % 60} s"
            : total == 60 ? "1 minute" : $"{total / 60} minutes";
        return $"{CountText(images)} de {DurationText(seconds)} : {length}";
    }

    public static string CountText(int images) => images == 1 ? "1 image" : $"{images} images";

    /// <summary>The line under the choices: how many pictures there are, and what happens when there are too few.</summary>
    public static string PoolText(int available, int asked) =>
        available == 0 ? "Aucune image dans ces tableaux."
        : available < asked ? $"{CountText(available)} dans ces tableaux : la séance en montrera {available}, sans répétition."
        : $"{CountText(available)} dans ces tableaux. Celles que tu n'as pas vues depuis longtemps passent d'abord.";
}

/// <summary>The time of one picture, on a clock given in seconds that only goes forward. Paused, it stands still.</summary>
public sealed class SketchTimer(double seconds, Func<double> clock)
{
    private double _before;          // time counted up to the last pause
    private double? _since = clock(); // when it last started running (null: paused)

    public bool Paused => _since is null;
    public double Elapsed => Math.Min(seconds, _before + (_since is { } s ? Math.Max(0, clock() - s) : 0));
    public double Remaining => seconds - Elapsed;
    public double Fraction => seconds <= 0 ? 1 : Elapsed / seconds;
    public bool Done => Remaining <= 0;

    /// <summary>« 1:12 »: whole seconds left, 0:00 only once it is over.</summary>
    public string Text
    {
        get
        {
            var left = (int)Math.Ceiling(Remaining);
            return $"{left / 60}:{left % 60:00}";
        }
    }

    public void Pause()
    {
        _before = Elapsed;
        _since = null;
    }

    public void Resume() => _since ??= clock();

    /// <summary>The next picture: the whole time again. Still paused if it was.</summary>
    public void Restart()
    {
        _before = 0;
        if (_since is not null) _since = clock();
    }
}
