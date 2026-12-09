using System.Windows.Media;

namespace AkashicRecords.App.Views;

/// <summary>
/// The neutral purple look of « Personnalisation »'s own windows (LookEditorPanel, LookIconPicker), the same in every
/// section and both looks: one place for its colours (they were copied in each window).
/// </summary>
internal static class EditorPalette
{
    public static readonly Color Purple = Color.FromRgb(0x6D, 0x4A, 0xFF);
    public static readonly Color PurpleInk = Color.FromRgb(0x4A, 0x2F, 0xD0);
    public static readonly Color PurpleSoft = Color.FromRgb(0xEF, 0xEA, 0xFF);
    /// <summary>The pale wash behind a preview or a hint.</summary>
    public static readonly Color Wash = Color.FromRgb(0xF7, 0xF4, 0xFF);
    /// <summary>Text on <see cref="Wash"/>, and the app's icons in the picker.</summary>
    public static readonly Color DeepInk = Color.FromRgb(0x3B, 0x2F, 0x7A);
    public static readonly Color Ink = Color.FromRgb(0x1E, 0x18, 0x38);
    public static readonly Color Muted = Color.FromRgb(0x5F, 0x58, 0x80);
    public static readonly Color Line = Color.FromRgb(0xE6, 0xE1, 0xF7);
    /// <summary>The border of the « + » and own-picture tiles.</summary>
    public static readonly Color LineStrong = Color.FromRgb(0xB7, 0xAC, 0xE6);
    public static readonly Color Warn = Color.FromRgb(0xB4, 0x23, 0x18);
}
