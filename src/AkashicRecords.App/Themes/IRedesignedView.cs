namespace AkashicRecords.App.Themes;

/// <summary>A section view with a redesigned look (« Style de l'app » = Nouveau): restyles itself at once when the
/// style or the « Thème » changes (Settings, or Windows' light/dark with « Comme le système »).</summary>
public interface IRedesignedView
{
    void ApplyAppStyle();
}
