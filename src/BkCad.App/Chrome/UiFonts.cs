using System.Drawing.Text;
using System.IO;

namespace BkCad.App.Chrome;

/// <summary>
/// The bundled UI typeface: Noto Sans SC (思源黑体, SIL OFL 1.1), one family for Chinese and
/// Latin text on every surface. The faces ship beside the PDF web app (pdf-app/fonts) and are
/// loaded from their files so they render on machines without Noto Sans SC installed.
/// </summary>
internal static class UiFonts
{
    public const string FamilyName = "Noto Sans SC";
    public const string RegularFile = "NotoSansSC-Regular.otf";
    public const string BoldFile = "NotoSansSC-Bold.otf";

    private static readonly Lazy<string?> FolderValue = new(LocateFolder, true);
    private static readonly Lazy<string?> RegularPathValue = new(() => Locate(RegularFile), true);
    private static readonly Lazy<string?> BoldPathValue = new(() => Locate(BoldFile), true);
    private static readonly Lazy<FontFamily?> GdiFamilyValue = new(LoadGdiFamily, true);
    private static PrivateFontCollection? _collection;

    public static string? Folder => FolderValue.Value;
    public static string? RegularPath => RegularPathValue.Value;
    public static string? BoldPath => BoldPathValue.Value;
    public static FontFamily? GdiFamily => GdiFamilyValue.Value;

    /// <summary>A GDI+ font descriptor for the bundled face; callers draw through WpfText.</summary>
    public static Font Create(float size, bool bold, GraphicsUnit unit)
    {
        var style = bold ? FontStyle.Bold : FontStyle.Regular;
        return GdiFamily is { } family
            ? new Font(family, size, style, unit)
            : new Font(FamilyName, size, style, unit);
    }

    private static string? LocateFolder()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "pdf-app", "fonts");
        return System.IO.Directory.Exists(dir) ? dir : null;
    }

    private static string? Locate(string file)
    {
        if (Folder is not { } dir) return null;
        var path = Path.Combine(dir, file);
        return File.Exists(path) ? path : null;
    }

    private static FontFamily? LoadGdiFamily()
    {
        try
        {
            var collection = new PrivateFontCollection();
            foreach (var path in new[] { RegularPath, BoldPath })
                if (path != null) collection.AddFontFile(path);
            if (collection.Families.Length == 0) return null;
            _collection = collection;
            return collection.Families[0];
        }
        catch (Exception ex)
        {
            AppLog.Warn("Bundled UI font could not be loaded; the installed family is used.", ex);
            return null;
        }
    }
}
