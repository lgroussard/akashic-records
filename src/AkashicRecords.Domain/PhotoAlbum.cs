namespace AkashicRecords.Domain;

public sealed class PhotoAlbum
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>« Ranger l'album »: when it was put away (kept, out of the sidebar and of « Tout »); null while in view.</summary>
    public DateTime? HiddenAt { get; set; }
    public bool IsHidden => HiddenAt is not null;
}
