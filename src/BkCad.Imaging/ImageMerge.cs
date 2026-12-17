using SkiaSharp;

namespace BkCad.Imaging;

public enum MergeDirection
{
    Vertical,
    Horizontal,
    Grid,
}

public enum MergeAlign
{
    Start,
    Center,
    End,
}

public sealed record MergeOptions
{
    public MergeDirection Direction { get; init; } = MergeDirection.Vertical;
    public int Columns { get; init; } = 2;
    public int Gap { get; init; } = 0;
    public MergeAlign Align { get; init; } = MergeAlign.Center;
    public SKColor Background { get; init; } = SKColors.White;
}

/// <summary>Stitches images into one: stacked vertically, side by side, or in a grid.</summary>
public static class ImageMerge
{
    public static SKSizeI MergedSize(IReadOnlyList<SKSizeI> sizes, MergeOptions options)
    {
        if (sizes == null || sizes.Count == 0) throw new ArgumentException("At least one image is required.", nameof(sizes));
        int n = sizes.Count, gap = Math.Max(0, options.Gap);
        switch (options.Direction)
        {
            case MergeDirection.Vertical:
            {
                int w = 0, h = gap * (n - 1);
                foreach (var s in sizes) { w = Math.Max(w, s.Width); h += s.Height; }
                return new SKSizeI(Math.Max(1, w), Math.Max(1, h));
            }
            case MergeDirection.Horizontal:
            {
                int w = gap * (n - 1), h = 0;
                foreach (var s in sizes) { w += s.Width; h = Math.Max(h, s.Height); }
                return new SKSizeI(Math.Max(1, w), Math.Max(1, h));
            }
            default:
            {
                int cols = Math.Clamp(options.Columns, 1, n);
                int rows = (n + cols - 1) / cols, cw = 0, ch = 0;
                foreach (var s in sizes) { cw = Math.Max(cw, s.Width); ch = Math.Max(ch, s.Height); }
                return new SKSizeI(Math.Max(1, cols * cw + gap * (cols - 1)), Math.Max(1, rows * ch + gap * (rows - 1)));
            }
        }
    }

    public static SKBitmap Merge(IReadOnlyList<SKBitmap> images, MergeOptions options)
    {
        if (images == null || images.Count == 0) throw new ArgumentException("At least one image is required.", nameof(images));
        var sizes = images.Select(b => new SKSizeI(b.Width, b.Height)).ToList();
        var total = MergedSize(sizes, options);
        var dst = new SKBitmap(new SKImageInfo(total.Width, total.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(options.Background);
        int gap = Math.Max(0, options.Gap);
        var nearest = new SKSamplingOptions(SKFilterMode.Nearest);
        void Place(SKBitmap img, int x, int y) => canvas.DrawBitmap(img, new SKRect(x, y, x + img.Width, y + img.Height), nearest, null);
        switch (options.Direction)
        {
            case MergeDirection.Vertical:
            {
                var y = 0;
                foreach (var img in images)
                {
                    Place(img, Offset(total.Width, img.Width, options.Align), y);
                    y += img.Height + gap;
                }
                break;
            }
            case MergeDirection.Horizontal:
            {
                var x = 0;
                foreach (var img in images)
                {
                    Place(img, x, Offset(total.Height, img.Height, options.Align));
                    x += img.Width + gap;
                }
                break;
            }
            default:
            {
                int cols = Math.Clamp(options.Columns, 1, images.Count);
                int cw = 0, ch = 0;
                foreach (var s in sizes) { cw = Math.Max(cw, s.Width); ch = Math.Max(ch, s.Height); }
                for (var i = 0; i < images.Count; i++)
                {
                    var cellX = i % cols * (cw + gap);
                    var cellY = i / cols * (ch + gap);
                    Place(images[i], cellX + Offset(cw, images[i].Width, options.Align), cellY + Offset(ch, images[i].Height, options.Align));
                }
                break;
            }
        }
        return dst;
    }

    private static int Offset(int outer, int inner, MergeAlign align) => align switch
    {
        MergeAlign.Start => 0,
        MergeAlign.End => outer - inner,
        _ => (outer - inner) / 2,
    };
}
