// Native Windows printing for the CAD plot dialog: the plot page is rendered
// through the same raster path as PNG export at the printer's resolution,
// then drawn on the printer sheet scaled (and rotated 90 degrees when that
// fits larger) onto the printable area.

using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using BkCad.Core;
using BkCad.Io.Export;
using BkCad.Rendering;

namespace BkCad.App.Chrome;

internal sealed class PlotPrintDocument : PrintDocument
{
    // Cap on the rendered page bitmap (about 80 MB of pixels at 4 bytes each).
    private const double MaxPixels = 20_000_000;
    // Higher printer resolutions add nothing visible to line art at this size.
    private const double MaxDpi = 600;

    private readonly IReadOnlyList<DisplayItem> _items;
    private readonly PlotSettings _settings;
    private Bitmap? _page;

    public PlotPrintDocument(IReadOnlyList<DisplayItem> items, PlotSettings settings)
    {
        _items = items;
        _settings = settings;
    }

    /// <summary>Where the plot page lands on the printer sheet, in hundredths of an inch.</summary>
    internal readonly record struct PagePlacement(RectangleF Dest, bool Rotate);

    internal static PagePlacement PlacePage(RectangleF paper, double pageWmm, double pageHmm)
    {
        var w01 = (float)(pageWmm / 25.4 * 100);
        var h01 = (float)(pageHmm / 25.4 * 100);
        if (!(w01 > 0) || !(h01 > 0) || !(paper.Width > 0) || !(paper.Height > 0))
            return new(new RectangleF(paper.X, paper.Y, paper.Width, paper.Height), false);
        var straight = Math.Min(paper.Width / w01, paper.Height / h01);
        var turned = Math.Min(paper.Width / h01, paper.Height / w01);
        var rotate = turned > straight * 1.001f;
        var k = rotate ? turned : straight;
        var w = (rotate ? h01 : w01) * k;
        var h = (rotate ? w01 : h01) * k;
        return new(new RectangleF(
            paper.X + (paper.Width - w) / 2, paper.Y + (paper.Height - h) / 2, w, h), rotate);
    }

    protected override void OnPrintPage(PrintPageEventArgs e)
    {
        var g = e.Graphics;
        if (g == null)
        {
            e.Cancel = true;
            return;
        }
        DrawPage(g, new RectangleF(0, 0, e.PageBounds.Width, e.PageBounds.Height),
            e.PageSettings.HardMarginX, e.PageSettings.HardMarginY);
        e.HasMorePages = false;
        base.OnPrintPage(e);
    }

    internal void DrawPage(Graphics g, RectangleF paper, float hardMarginX, float hardMarginY)
    {
        var page = _page ??= RenderPage(g.DpiX, g.DpiY);
        var (pageW, pageH) = Plot.PageSize(_settings);
        var place = PlacePage(paper, pageW, pageH);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // The default origin is the printable corner; move it to the sheet corner.
        g.TranslateTransform(-hardMarginX, -hardMarginY);
        if (place.Rotate)
        {
            var d = place.Dest;
            g.TranslateTransform(d.Right, d.Top);
            g.RotateTransform(90);
            g.DrawImage(page, new RectangleF(0, 0, d.Height, d.Width));
        }
        else
        {
            g.DrawImage(page, place.Dest);
        }
    }

    private Bitmap RenderPage(float dpiX, float dpiY)
    {
        var (pageW, pageH) = Plot.PageSize(_settings);
        var dpi = Math.Min(MaxDpi, Math.Max(72, Math.Min(dpiX, dpiY)));
        if (pageW > 0 && pageH > 0)
            dpi = Math.Min(dpi, Math.Sqrt(MaxPixels / (pageW * pageH)) * 25.4);
        var s = _settings.Clone();
        s.Dpi = dpi;
        s.Background = "#ffffff";
        var png = PlotRaster.ExportPng(_items, s);
        using var ms = new MemoryStream(png);
        using var decoded = Image.FromStream(ms);
        return new Bitmap(decoded);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _page?.Dispose();
        base.Dispose(disposing);
    }
}
