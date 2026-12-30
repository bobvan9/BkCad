// Draws the tray icon with an orange unread-count badge in the lower-right
// corner. The green clover stays visible in the upper-left; the orange pill
// has a white ring and outlined white digits so it reads on both light and
// dark taskbars.

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace BkCad.App.Chrome;

internal static class TrayBadgeIcon
{
    internal const int MaxCount = 99;

    private static readonly Color BadgeTop = Color.FromArgb(0xFF, 0xA2, 0x24);
    private static readonly Color BadgeBottom = Color.FromArgb(0xF5, 0x6A, 0x00);
    private static readonly Color DigitOutline = Color.FromArgb(0xCC, 0x7A, 0x2E, 0x00);

    internal static string FormatLabel(int count) =>
        count <= 0 ? "" : count <= MaxCount
            ? count.ToString(CultureInfo.InvariantCulture)
            : MaxCount.ToString(CultureInfo.InvariantCulture) + "+";

    internal static Bitmap Render(Icon baseIcon, int size, int count)
    {
        ArgumentNullException.ThrowIfNull(baseIcon);
        size = Math.Clamp(size, 16, 256);
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.Transparent);
            g.CompositingMode = CompositingMode.SourceOver;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawIcon(baseIcon, new Rectangle(0, 0, size, size));
            var label = FormatLabel(count);
            if (label.Length > 0) DrawBadge(g, size, label);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static IntPtr CreateHandle(Icon baseIcon, int size, int count)
    {
        using var bitmap = Render(baseIcon, size, count);
        return bitmap.GetHicon();
    }

    private static void DrawBadge(Graphics g, int size, string label)
    {
        var s = (float)size;
        var height = Math.Min(s, s * (label.Length >= 3 ? 0.68f : 0.72f));
        var width = label.Length switch
        {
            1 => height,
            2 => s * 0.88f,
            _ => s * 0.99f,
        };
        width = Math.Min(width, s);
        var margin = size >= 32 ? s * 0.02f : 0f;
        var outer = new RectangleF(s - width - margin, s - height - margin, width, height);
        // A single device pixel at 16 px keeps the white ring visible but thin.
        var ring = Math.Max(1f, s * 0.06f);
        using (var outerPath = Capsule(outer))
            g.FillPath(Brushes.White, outerPath);
        var inner = RectangleF.Inflate(outer, -ring, -ring);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        using (var innerPath = Capsule(inner))
        using (var brush = new LinearGradientBrush(inner, BadgeTop, BadgeBottom, LinearGradientMode.Vertical))
            g.FillPath(brush, innerPath);
        var hPad = label.Length == 1 ? 0.16f : label.Length == 2 ? 0.08f : 0.05f;
        var textRect = RectangleF.Inflate(inner, -inner.Height * hPad, -inner.Height * 0.08f);
        if (textRect.Width <= 0 || textRect.Height <= 0) return;
        using var textPath = BuildTextPath(label, textRect);
        var outlineWidth = Math.Max(0.55f, inner.Height * 0.065f);
        using var outline = new Pen(DigitOutline, outlineWidth) { LineJoin = LineJoin.Round };
        g.DrawPath(outline, textPath);
        g.FillPath(Brushes.White, textPath);
    }

    private static GraphicsPath BuildTextPath(string label, RectangleF target)
    {
        using var family = CreateFontFamily();
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Near,
        };
        var path = new GraphicsPath();
        try
        {
            path.AddString(label, family, (int)FontStyle.Bold, 100f, PointF.Empty, format);
            var bounds = path.GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0) return path;
            var scale = Math.Min(target.Width / bounds.Width, target.Height / bounds.Height);
            var cx = bounds.X + bounds.Width / 2f;
            var cy = bounds.Y + bounds.Height / 2f;
            var tx = target.X + target.Width / 2f - cx * scale;
            var ty = target.Y + target.Height / 2f - cy * scale;
            using var matrix = new Matrix(scale, 0, 0, scale, tx, ty);
            path.Transform(matrix);
            return path;
        }
        catch
        {
            path.Dispose();
            throw;
        }
    }

    private static FontFamily CreateFontFamily()
    {
        try
        {
            return new FontFamily("Segoe UI");
        }
        catch (ArgumentException)
        {
            return new FontFamily(GenericFontFamilies.SansSerif);
        }
    }

    private static GraphicsPath Capsule(RectangleF rect)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0 || rect.Height <= 0) return path;
        if (rect.Width <= rect.Height + 0.01f)
        {
            path.AddEllipse(rect);
            return path;
        }
        var d = rect.Height;
        path.AddArc(rect.X, rect.Y, d, d, 90f, 180f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 180f);
        path.CloseFigure();
        return path;
    }
}
