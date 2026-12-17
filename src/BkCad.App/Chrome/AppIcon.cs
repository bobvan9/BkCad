using System.Drawing.Drawing2D;

namespace BkCad.App.Chrome;

internal static class AppIcon
{
    private const string IconResource = "BkCad.App.Resources.bkcad.ico";
    private const string LogoResource = "BkCad.App.Resources.bkcad.png";
    private static Icon? _small;
    private static Bitmap? _logo;

    public static Icon? Small
    {
        get
        {
            if (_small != null) return _small;
            try
            {
                using var s = typeof(AppIcon).Assembly.GetManifestResourceStream(IconResource);
                if (s != null) _small = new Icon(s, new Size(48, 48));
            }
            catch
            {
                // A missing icon is cosmetic only.
            }
            return _small;
        }
    }

    public static Bitmap? Logo
    {
        get
        {
            if (_logo != null) return _logo;
            try
            {
                using var s = typeof(AppIcon).Assembly.GetManifestResourceStream(LogoResource);
                if (s != null)
                {
                    using var src = new Bitmap(s);
                    _logo = new Bitmap(src);
                }
            }
            catch
            {
                // A missing icon is cosmetic only.
            }
            return _logo;
        }
    }

    public static bool Draw(UiGraphics g, RectangleF box)
    {
        var bmp = Logo;
        if (bmp == null) return false;
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(bmp, box);
        g.Restore(state);
        return true;
    }
}
