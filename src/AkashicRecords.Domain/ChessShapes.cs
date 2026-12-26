namespace AkashicRecords.Domain;

/// <summary>The chess pieces' drawings, made for this app: outlines in a square of 100, filled over their own stroke, then the
/// details. The phone's ChessShapes.kt has the same.</summary>
public static class ChessShapes
{
    private const string Foot = "M24 89 L76 89 L76 81 Q76 76 70 75 L30 75 Q24 76 24 81 Z ";

    /// <summary>By piece (1 pawn … 6 king).</summary>
    public static readonly string[] Outlines =
    {
        "",
        Foot + "M37 34 A13 13 0 1 1 63 34 A13 13 0 1 1 37 34 Z M35 47 L65 47 L60 54 L40 54 Z M43 52 L57 52 Q58 66 68 76 L32 76 Q42 66 43 52 Z",
        Foot + "M34 77 Q35 61 48 50 Q41 53 36 55 L29 62 Q20 61 18 52 Q26 42 30 32 Q34 24 42 21 L42 11 L52 19 Q75 26 77 52 Q77 66 73 77 Z",
        Foot + "M45 16 A5 5 0 1 1 55 16 A5 5 0 1 1 45 16 Z M50 19 Q70 34 65 50 L60 57 L40 57 L35 50 Q30 34 50 19 Z M34 56 L66 56 L62 63 L38 63 Z M42 61 L58 61 Q59 70 68 77 L32 77 Q41 70 42 61 Z",
        Foot + "M28 18 L38 18 L38 26 L45 26 L45 18 L55 18 L55 26 L62 26 L62 18 L72 18 L72 36 L64 43 L67 77 L33 77 L36 43 L28 36 Z",
        Foot + "M20 32 L36 50 L38 23 L50 46 L62 23 L64 50 L80 32 L70 66 L72 77 L28 77 L30 66 Z M16 29 A5 5 0 1 1 26 29 A5 5 0 1 1 16 29 Z M33 20 A5 5 0 1 1 43 20 A5 5 0 1 1 33 20 Z M57 20 A5 5 0 1 1 67 20 A5 5 0 1 1 57 20 Z M74 29 A5 5 0 1 1 84 29 A5 5 0 1 1 74 29 Z",
        Foot + "M46 9 L54 9 L54 16 L61 16 L61 24 L54 24 L54 34 L46 34 L46 24 L39 24 L39 16 L46 16 Z M50 32 Q59 32 61 41 Q81 35 81 51 Q81 61 68 70 L70 77 L30 77 L32 70 Q19 61 19 51 Q19 35 39 41 Q41 32 50 32 Z",
    };

    /// <summary>The lines drawn over the fill.</summary>
    public static readonly string[] Details =
    {
        "", "", "M37 33 L41 33 M25 53 L28 52 M56 30 Q68 38 68 58", "M50 28 L50 44 M43 36 L57 36", "M37 43 L63 43 M35 68 L65 68", "M31 66 L69 66", "M50 42 L50 68 M33 69 L67 69",
    };
}
