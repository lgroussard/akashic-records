namespace AkashicRecords.Domain;

/// <summary>A project cut into stages (« étapes »). A stage is a line of the project's own list (ProjectTask.IsStage);
/// its tasks point at it (StageId). A project without any stage stays the plain list it was. The phone has the same rules
/// (android .../organisation/ProjectStages.kt): change both together.</summary>
public sealed record ProjectStage(ProjectTask Head, IReadOnlyList<ProjectTask> Tasks)
{
    public int Done => Tasks.Count(t => t.IsDone);
    /// <summary>« pas découpé »: named, but not cut into tasks yet.</summary>
    public bool IsUncut => Tasks.Count == 0;
    public bool IsFinished => Tasks.Count > 0 && Done == Tasks.Count;
    public string Progress => IsUncut ? "pas découpé" : IsFinished ? "fini" : $"{Done} sur {Tasks.Count}";
}

public static class ProjectStages
{
    /// <summary>The tasks of a project's lines, without its stages.</summary>
    public static List<ProjectTask> Tasks(IEnumerable<ProjectTask> lines) => lines.Where(t => !t.IsStage).ToList();

    /// <summary>The stages in their order, each with its tasks. A task without a stage (added before the project was cut, or
    /// by a device that does not know the stages) belongs to the first one. Empty when the project has no stage.</summary>
    public static List<ProjectStage> Of(IEnumerable<ProjectTask> lines)
    {
        var all = lines.ToList();
        var heads = all.Where(t => t.IsStage).OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        if (heads.Count == 0) return [];
        var known = heads.Select(h => h.Id).ToHashSet();
        return heads.Select(h => new ProjectStage(h, all
            .Where(t => !t.IsStage && (t.StageId is { } s && known.Contains(s) ? s : heads[0].Id) == h.Id)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList())).ToList();
    }

    /// <summary>Where the project stands: the first stage not finished; -1 when all are (or there is none).</summary>
    public static int Current(IReadOnlyList<ProjectStage> stages)
    {
        for (var i = 0; i < stages.Count; i++) if (!stages[i].IsFinished) return i;
        return -1;
    }

    /// <summary>The next task of a project: the first one open, in the current stage when it has stages.</summary>
    public static ProjectTask? Next(IEnumerable<ProjectTask> lines)
    {
        var all = lines.ToList();
        var stages = Of(all);
        if (stages.Count == 0) return all.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).FirstOrDefault(t => !t.IsDone);
        var current = Current(stages);
        return current < 0 ? null : stages[current].Tasks.FirstOrDefault(t => !t.IsDone);
    }

    /// <summary>« étape 2 sur 4 », « toutes les étapes finies »; "" without stages.</summary>
    public static string Where(IReadOnlyList<ProjectStage> stages)
    {
        if (stages.Count == 0) return "";
        var current = Current(stages);
        return current < 0 ? "toutes les étapes finies" : $"étape {current + 1} sur {stages.Count}";
    }
}
