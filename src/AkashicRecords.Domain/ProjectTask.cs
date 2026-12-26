namespace AkashicRecords.Domain;

// A single checklist item belonging to a PersonalProject.
public sealed class ProjectTask
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public required string Text { get; set; }
    public bool IsDone { get; set; }
    public int SortOrder { get; set; }
    // A stage of the project (« étape »): a line of the same list that holds others (see ProjectStages). StageId: the stage a
    // task belongs to; null = none, or the first one.
    public bool IsStage { get; set; }
    public int? StageId { get; set; }
    // The day it was ticked; null while open or unknown.
    public DateTime? DoneAt { get; set; }
}
