// Ported from reference/everything/src/cad/src/render/camera.js (AGPL-3.0-only).
//
// 2D view: world point at the viewport centre and zoom in CSS pixels per
// world unit. Screen coordinates are CSS pixels from the canvas top-left,
// y down; world y is up.

namespace BkCad.Rendering;

public sealed class Camera
{
    public const double MinScale = 1e-9;
    public const double MaxScale = 1e9;

    public double Cx;
    public double Cy;
    public double Scale = 4;
    public double Width = 1;
    public double Height = 1;

    public void SetSize(double w, double h)
    {
        Width = Math.Max(1, w);
        Height = Math.Max(1, h);
    }

    public (double X, double Y) ToWorld(double sx, double sy) =>
        (Cx + (sx - Width / 2) / Scale, Cy - (sy - Height / 2) / Scale);

    public (double X, double Y) ToScreen(double x, double y) =>
        ((x - Cx) * Scale + Width / 2, Height / 2 - (y - Cy) * Scale);

    /// <summary>World units covered by one CSS pixel.</summary>
    public double Pixel => 1 / Scale;

    /// <summary>Visible world rectangle [minX, minY, maxX, maxY].</summary>
    public double[] Bounds(double margin = 0)
    {
        var hw = Width / 2 / Scale + margin;
        var hh = Height / 2 / Scale + margin;
        return [Cx - hw, Cy - hh, Cx + hw, Cy + hh];
    }

    /// <summary>Zoom by `factor` keeping the world point under (sx, sy) fixed.</summary>
    public void ZoomAt(double sx, double sy, double factor)
    {
        var before = ToWorld(sx, sy);
        Scale = ClampScale(Scale * factor);
        var after = ToWorld(sx, sy);
        Cx += before.X - after.X;
        Cy += before.Y - after.Y;
    }

    public void PanBy(double dxPx, double dyPx)
    {
        Cx -= dxPx / Scale;
        Cy += dyPx / Scale;
    }

    /// <summary>Fit a world rectangle with a margin in pixels.</summary>
    public void Fit(double minX, double minY, double maxX, double maxY, double marginPx = 24)
    {
        var w = Math.Max(maxX - minX, 1e-9);
        var h = Math.Max(maxY - minY, 1e-9);
        // A side too short for the margins gives them up, and a collapsed side
        // (a hidden or squeezed-out canvas) does not count: fitting to it would
        // zoom out until nothing can be seen once the canvas is back.
        double Room(double size) => size > 1 ? Math.Max(size - marginPx * 2, size / 2) : double.PositiveInfinity;
        var s = Math.Min(Room(Width) / w, Room(Height) / h);
        if (double.IsFinite(s)) Scale = ClampScale(s);
        Cx = (minX + maxX) / 2;
        Cy = (minY + maxY) / 2;
    }

    public void SetState(double cx, double cy, double scale)
    {
        Cx = cx;
        Cy = cy;
        Scale = ClampScale(scale);
    }

    public static double ClampScale(double s) => Math.Min(MaxScale, Math.Max(MinScale, s));
}
