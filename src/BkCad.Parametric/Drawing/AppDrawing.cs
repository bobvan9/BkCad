// Ported from reference/everything/src/parametric/src/app/drawing.ts (AGPL-3.0-only).
// Helpers the drawing workspace and views share: the next view letter and a detail view's scale.

using BkCad.Parametric.Model;

namespace BkCad.Parametric.Drawing;

public static class AppDrawing
{
    private const string LETTERS = "ABCDEFGHJKLMNPRSTUVWXYZ";

    /// <summary>The next unused view letter (I, O and Q are skipped: they read as numbers).</summary>
    public static string NextLetter(DrawingDoc d)
    {
        var used = new HashSet<string>(d.Views
            .Where(v => !string.IsNullOrEmpty(v.Type) && v.Type != "model" && v.Type != "projected")
            .Select(v => (v.Label ?? "").ToUpperInvariant()));
        for (var k = 1; k < 4; k++)
            foreach (var c in LETTERS)
            {
                var s = new string(c, k);
                if (!used.Contains(s)) return s;
            }
        return "X";
    }

    /// <summary>A detail view's scale: the standard scale at least twice its parent's.</summary>
    public static double DetailScale(double parent)
    {
        var want = parent * 2;
        for (var i = Sheet.StandardScales.Length - 1; i >= 0; i--)
            if (Sheet.StandardScales[i] >= want - 1e-9) return Sheet.StandardScales[i];
        return want;
    }
}
