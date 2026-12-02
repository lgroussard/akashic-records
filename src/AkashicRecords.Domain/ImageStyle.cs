namespace AkashicRecords.Domain;

// A style (profile slot only): add-on files for the Qwen image engine, called by a name typed in the edit sentence.
// When the sentence holds `Name` as a whole word, it is sent with `Trigger` in its place and `Words` after it, and
// the files of `Layers` are loaded with their strengths. The phone has the same table (Room).
public sealed class ImageStyle
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Trigger { get; set; } = string.Empty;
    public string Words { get; set; } = string.Empty;
    public List<StyleLayer> Layers { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

// One file of a style: its stored relative path (media\styles\...), its strength (1 = full), the name it was imported with.
public sealed record StyleLayer(string Path, double Strength, string Label);
