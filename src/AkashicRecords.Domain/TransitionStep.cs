namespace AkashicRecords.Domain;

// A single step toward a Transition's desired state.
public sealed class TransitionStep
{
    public int Id { get; set; }
    public int TransitionId { get; set; }
    public required string Text { get; set; }
    public bool IsDone { get; set; }
    public int SortOrder { get; set; }
    // When the step was added / marked done. Null = unknown (steps from before these columns, or a device that
    // does not know them yet); DoneAt is also null while the step is not done.
    public DateTime? CreatedAt { get; set; }
    public DateTime? DoneAt { get; set; }
    // A fact (« un cours d'essai »), ticked once it happened; otherwise a habit, asked about (see Paliers).
    public bool IsFact { get; set; }
    // The last answer to « Tu dois encore y penser ? » (Paliers.Often / Sometimes / NoLonger), its day, since when it is the
    // same one and how many times in a row.
    public int? Effort { get; set; }
    public DateTime? EffortAt { get; set; }
    public DateTime? EffortSince { get; set; }
    public int EffortCount { get; set; }
    // The card: the day it was last shown, whether it still waits for an answer, how many went unanswered.
    public DateTime? AskedAt { get; set; }
    public bool AskOpen { get; set; }
    public int AskMisses { get; set; }
}
