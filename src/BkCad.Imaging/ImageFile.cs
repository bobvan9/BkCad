namespace BkCad.Imaging;

public enum ImageFormat
{
    Png,
    Jpeg,
    Webp,
}

/// <summary>Which image files can be opened, and which formats can be written.</summary>
public static class ImageFile
{
    public static readonly string[] DecodeExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    public static bool IsSupported(string path) =>
        DecodeExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>The encodable format for a file path, or null when the type can only be decoded (BMP, GIF).</summary>
    public static ImageFormat? FormatFromPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => ImageFormat.Png,
            ".jpg" or ".jpeg" => ImageFormat.Jpeg,
            ".webp" => ImageFormat.Webp,
            _ => null,
        };

    public static string Extension(ImageFormat format) => format switch
    {
        ImageFormat.Png => ".png",
        ImageFormat.Jpeg => ".jpg",
        _ => ".webp",
    };

    public static string DisplayName(ImageFormat format) => format switch
    {
        ImageFormat.Png => "PNG",
        ImageFormat.Jpeg => "JPEG",
        _ => "WebP",
    };

    /// <summary>The format a file's contents are in, from its signature.</summary>
    public static string Sniff(byte[] data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return "PNG";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "JPEG";
        if (data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
            data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P') return "WebP";
        if (data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F') return "GIF";
        if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M') return "BMP";
        return "";
    }
}
