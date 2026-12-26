namespace BkCad.App.Chrome;

internal static class AppIcon
{
    private const string IconResource = "BkCad.App.Resources.bkcad.ico";
    private const string StemPath = "M509.110653 468.575015l-18.010922 5.220557C548.003803 900.576112 317.516209 966.616159 317.516209 966.616159a46.985014 46.985014 0 0 0 10.96317 45.418846 50.117348 50.117348 0 0 0 39.415205 11.485226s234.141984-135.212428 141.216069-554.945216z";
    private const string LeavesPath = "M916.053076 348.76323C839.571915 425.244391 531.036993 466.225764 511.198876 444.560452s19.577089-328.895095 96.841333-405.898312c85.356108-85.356108 173.061467-18.794005 212.476673 96.580306 115.113283 40.198289 180.892302 128.164676 95.536194 213.520784zM106.344676 540.357674C182.825837 463.876513 491.360759 422.89514 511.198876 444.560452s-19.577089 328.895095-96.841334 405.898312c-85.356108 85.356108-173.061467 18.794005-212.476672-96.580306-115.113283-40.198289-180.892302-128.164676-95.536194-213.520784z M415.401654 39.706252C491.882815 116.187413 532.864188 424.722335 511.198876 444.560452s-328.895095-19.577089-405.898312-96.841333c-84.311997-84.311997-17.749894-172.017355 97.624417-211.432561 39.154178-116.157395 127.120565-181.936414 212.476673-96.580306zM606.996098 849.414653C530.514937 772.933492 489.533564 464.398569 511.198876 444.560452s328.895095 19.577089 405.898312 96.841334c85.356108 85.356108 18.794005 173.061467-96.580306 212.476672-40.198289 115.113283-128.164676 180.892302-213.520784 95.536195z";
    private static readonly System.Windows.Media.Geometry StemGeometry = CreateGeometry(StemPath);
    private static readonly System.Windows.Media.Geometry LeavesGeometry = CreateGeometry(LeavesPath);
    private static readonly System.Windows.Media.Brush StemBrush = CreateBrush(0x1F, 0xA3, 0x40);
    private static readonly System.Windows.Media.Brush LeafBrush = CreateBrush(0x34, 0xC7, 0x59);
    private static Icon? _small;
    private static Icon? _tray;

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
            catch (Exception ex)
            {
                AppLog.Warn("App icon resource could not be loaded.", ex);
            }
            return _small;
        }
    }

    public static Icon? Tray
    {
        get
        {
            if (_tray != null) return _tray;
            try
            {
                using var s = typeof(AppIcon).Assembly.GetManifestResourceStream(IconResource);
                var size = Math.Max(16, (int)Math.Round(16 * Win32Screen.SystemScale()));
                if (s != null) _tray = new Icon(s, new Size(size, size));
            }
            catch (Exception ex)
            {
                AppLog.Warn("Tray icon resource could not be loaded.", ex);
            }
            return _tray;
        }
    }

    /// <summary>Draws the green four-leaf clover mark from the original SVG paths.</summary>
    public static void Draw(UiGraphics g, RectangleF box)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        var k = Math.Min(box.Width, box.Height) / 1024f;
        if (k <= 0) return;
        var state = g.Save();
        g.TranslateTransform(box.X, box.Y);
        g.ScaleTransform(k, k);
        g.Context.DrawGeometry(StemBrush, null, StemGeometry);
        g.Context.DrawGeometry(LeafBrush, null, LeavesGeometry);
        g.Restore(state);
    }

    private static System.Windows.Media.Geometry CreateGeometry(string path)
    {
        var geometry = System.Windows.Media.Geometry.Parse("F1 " + path);
        geometry.Freeze();
        return geometry;
    }

    private static System.Windows.Media.Brush CreateBrush(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
