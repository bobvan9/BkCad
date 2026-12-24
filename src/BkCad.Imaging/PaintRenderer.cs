using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>Draws a state (base bitmap plus annotations) to a canvas, and flattens it to a single bitmap.</summary>
public static class PaintRenderer
{
    private static readonly SKSamplingOptions Exact = new(SKFilterMode.Nearest);

    /// <summary>Draws the base bitmap with the given sampling, then every annotation in image coordinates.</summary>
    public static void Draw(SKCanvas canvas, PaintState state, SKSamplingOptions sampling)
    {
        canvas.DrawBitmap(state.Base, 0, 0, sampling, null);
        DrawAnnotations(canvas, state);
    }

    public static void DrawAnnotations(SKCanvas canvas, PaintState state)
    {
        for (var i = 0; i < state.Annotations.Count; i++)
            AnnotationPainter.Draw(canvas, state.Annotations[i], state.Base);
    }

    /// <summary>Renders the whole state into a new bitmap at 1:1 pixel size.</summary>
    public static SKBitmap Render(PaintState state)
    {
        var dst = new SKBitmap(new SKImageInfo(state.Width, state.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(state.Base, 0, 0, Exact, null);
        DrawAnnotations(canvas, state);
        return dst;
    }

    /// <summary>Bakes the annotations into a new, independent bitmap (RGBA8888 premultiplied).</summary>
    public static SKBitmap Flatten(PaintState state) =>
        state.Annotations.Count == 0 ? state.Base.Copy(SKColorType.Rgba8888) ?? state.Base.Copy() : Render(state);
}

/// <summary>State-producing operations shared by the workspace and the tests.</summary>
public static class PaintOps
{
    public static PaintState AddAnnotation(PaintState state, Annotation annotation) => state.WithAnnotation(annotation);

    /// <summary>Bakes annotations into pixels, replaces the bitmap through <paramref name="transform"/> and drops the annotations.</summary>
    public static PaintState Transform(PaintState state, Func<SKBitmap, SKBitmap> transform)
    {
        var flat = PaintRenderer.Flatten(state);
        try
        {
            return new PaintState(transform(flat));
        }
        finally
        {
            flat.Dispose();
        }
    }

    /// <summary>
    /// Cuts a rectangular region out of the flattened picture: returns the picture with the region
    /// cleared to transparent and hands the removed pixels back in <paramref name="cut"/>.
    /// </summary>
    public static PaintState CutRegion(PaintState state, SKRectI rect, out SKBitmap cut)
    {
        var flat = PaintRenderer.Flatten(state);
        try
        {
            rect.Intersect(new SKRectI(0, 0, flat.Width, flat.Height));
            if (rect.Width <= 0 || rect.Height <= 0) throw new ArgumentOutOfRangeException(nameof(rect));
            cut = ImageTransforms.Crop(flat, rect);
            try
            {
                unsafe
                {
                    var pixels = (uint*)flat.GetPixels().ToPointer();
                    var stride = flat.RowBytes / 4;
                    for (var y = rect.Top; y < rect.Bottom; y++)
                        new Span<uint>(pixels + y * stride + rect.Left, rect.Width).Clear();
                }
            }
            catch
            {
                cut.Dispose();
                throw;
            }
            return new PaintState(flat);
        }
        catch
        {
            flat.Dispose();
            throw;
        }
    }

    /// <summary>Copies a rectangular region of the flattened picture without changing the picture.</summary>
    public static SKBitmap CopyRegion(PaintState state, SKRectI rect)
    {
        var flat = PaintRenderer.Flatten(state);
        try
        {
            rect.Intersect(new SKRectI(0, 0, flat.Width, flat.Height));
            if (rect.Width <= 0 || rect.Height <= 0) throw new ArgumentOutOfRangeException(nameof(rect));
            return ImageTransforms.Crop(flat, rect);
        }
        finally
        {
            flat.Dispose();
        }
    }

    /// <summary>Bakes annotations into pixels, edits the pixels in place and drops the annotations.</summary>
    public static PaintState EditPixels(PaintState state, Action<SKBitmap> edit)
    {
        var flat = PaintRenderer.Flatten(state);
        try
        {
            edit(flat);
            return new PaintState(flat);
        }
        catch
        {
            flat.Dispose();
            throw;
        }
    }
}
