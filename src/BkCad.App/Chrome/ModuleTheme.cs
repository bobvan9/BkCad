// One soft accent per workspace module: a pastel wash for the title bar, ribbon,
// status bar and window tabs, plus a matching darker ink for labels and the
// ERP | MAIL | PDF | PIC | 2D | 3D | REMOTE switch pills. Kept faint on purpose so the
// workspaces stay recognisable without loud colour.

using System.Drawing;

namespace BkCad.App.Chrome;

internal enum ModuleKind
{
    TwoD,
    Erp,
    Pdf,
    Pic,
    ThreeD,
    Mail,
    Remote,
}

internal static class ModuleTheme
{
    public const int Count = 7;

    // Light theme: soft pastel backdrops with readable ink on top (contrast >= 4.5:1).
    private static readonly Color[] LightSoft =
    {
        Color.FromArgb(0xd8, 0xec, 0xdf), // 2D — mint
        Color.FromArgb(0xd7, 0xe5, 0xfa), // ERP — light blue
        Color.FromArgb(0xf8, 0xed, 0xc8), // PDF — light yellow
        Color.FromArgb(0xf9, 0xdc, 0xd6), // PIC — light red
        Color.FromArgb(0xe6, 0xde, 0xf8), // 3D — lavender
        Color.FromArgb(0xd5, 0xec, 0xf0), // MAIL — pale teal
        Color.FromArgb(0xfb, 0xe3, 0xcc), // REMOTE — light apricot
    };

    private static readonly Color[] LightInk =
    {
        Color.FromArgb(0x17, 0x5c, 0x3a),
        Color.FromArgb(0x1a, 0x4f, 0x9e),
        Color.FromArgb(0x6b, 0x4e, 0x05),
        Color.FromArgb(0x96, 0x30, 0x1f),
        Color.FromArgb(0x4f, 0x36, 0x9e),
        Color.FromArgb(0x0d, 0x55, 0x60),
        Color.FromArgb(0x8a, 0x4a, 0x0c),
    };

    // Dark theme: muted low-luminance backdrops with light ink on top.
    private static readonly Color[] DarkSoft =
    {
        Color.FromArgb(0x23, 0x3a, 0x2d),
        Color.FromArgb(0x24, 0x37, 0x4f),
        Color.FromArgb(0x3c, 0x34, 0x21),
        Color.FromArgb(0x45, 0x2a, 0x25),
        Color.FromArgb(0x34, 0x2e, 0x4f),
        Color.FromArgb(0x1f, 0x3b, 0x40),
        Color.FromArgb(0x44, 0x30, 0x1f),
    };

    private static readonly Color[] DarkInk =
    {
        Color.FromArgb(0x8f, 0xd4, 0xa4),
        Color.FromArgb(0xa4, 0xc8, 0xff),
        Color.FromArgb(0xf0, 0xce, 0x82),
        Color.FromArgb(0xf4, 0xad, 0xa1),
        Color.FromArgb(0xc6, 0xb4, 0xfa),
        Color.FromArgb(0x8b, 0xd5, 0xdd),
        Color.FromArgb(0xf0, 0xbf, 0x8a),
    };

    private const float LightAppMix = 0.46f;
    private const float DarkAppMix = 0.30f;
    private const float LightChromeMix = 0.36f;
    private const float DarkChromeMix = 0.26f;

    public static Color Soft(ModuleKind kind, bool dark) =>
        (dark ? DarkSoft : LightSoft)[(int)kind];

    public static Color Ink(ModuleKind kind, bool dark) =>
        (dark ? DarkInk : LightInk)[(int)kind];

    /// <summary>Linear channel blend; t=0 is a, t=1 is b.</summary>
    public static Color Mix(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        static int Ch(int x, int y, float k) => (int)Math.Round(x + (y - x) * k);
        return Color.FromArgb(Ch(a.R, b.R, t), Ch(a.G, b.G, t), Ch(a.B, b.B, t));
    }

    /// <summary>Washes a neutral surface with the module's soft colour.</summary>
    public static Color Surface(Color surface, ModuleKind kind, bool dark, bool chrome = false)
    {
        var mix = dark
            ? (chrome ? DarkChromeMix : DarkAppMix)
            : (chrome ? LightChromeMix : LightAppMix);
        return Mix(surface, Soft(kind, dark), mix);
    }

    private static readonly object UiGate = new();
    private static readonly Dictionary<(UiTheme Source, ModuleKind Kind), UiTheme> UiCache = new();

    /// <summary>The app palette tinted for a module (based on the active app theme).</summary>
    public static UiTheme Ui(ModuleKind kind) => Ui(kind, ThemeManager.Active);

    /// <summary>A tinted copy of the given palette; the source palette is never modified.</summary>
    public static UiTheme Ui(ModuleKind kind, UiTheme source)
    {
        lock (UiGate)
        {
            if (UiCache.TryGetValue((source, kind), out var cached)) return cached;
            var dark = source.IsDark;
            var tinted = source.ShallowCopy();
            tinted.BgApp = Surface(source.BgApp, kind, dark);
            tinted.BgChrome = Surface(source.BgChrome, kind, dark, chrome: true);
            tinted.BgHover = Mix(source.BgHover, Soft(kind, dark), dark ? 0.22f : 0.35f);
            tinted.BgActive = Mix(source.BgActive, Soft(kind, dark), dark ? 0.28f : 0.40f);
            if (UiCache.Count > 32) UiCache.Clear();
            UiCache[(source, kind)] = tinted;
            return tinted;
        }
    }
}
