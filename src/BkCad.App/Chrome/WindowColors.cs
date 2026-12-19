// Title accents for open main windows: when several windows are open each
// window's document label takes a different colour so the windows can be told
// apart at a glance.

using System.Drawing;

namespace BkCad.App.Chrome;

internal static class WindowColors
{
    // Deep enough for white label text in both themes (contrast >= 4.9:1) and
    // spaced around the hue wheel so neighbouring windows look different.
    private static readonly Color[] Accents =
    {
        Color.FromArgb(0x1d, 0x4e, 0xd8), // blue
        Color.FromArgb(0xb4, 0x53, 0x09), // amber
        Color.FromArgb(0x04, 0x78, 0x57), // green
        Color.FromArgb(0x6d, 0x28, 0xd9), // violet
        Color.FromArgb(0xbe, 0x18, 0x5d), // rose
        Color.FromArgb(0x0e, 0x74, 0x90), // cyan
        Color.FromArgb(0xb9, 0x1c, 0x1c), // red
        Color.FromArgb(0x4d, 0x7c, 0x0f), // lime
    };

    public static int Count => Accents.Length;

    public static Color At(int index)
    {
        var i = index % Accents.Length;
        return Accents[i < 0 ? i + Accents.Length : i];
    }

    public static Color LabelText => Color.White;
}
