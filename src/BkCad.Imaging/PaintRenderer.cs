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
    public const int MaxCanvasSide = 20000;

    public static PaintState AddAnnotation(PaintState state, Annotation annotation) => state.WithAnnotation(annotation);

    public static PaintState RemoveAnnotation(PaintState state, Annotation annotation) => state.WithoutAnnotation(annotation);

    /// <summary>Frames the flattened picture in a new canvas whose origin is <paramref name="bounds"/> in old coordinates.</summary>
    public static PaintState ResizeCanvas(PaintState state, SKRectI bounds)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (bounds.Width < 1 || bounds.Height < 1 || bounds.Width > MaxCanvasSide || bounds.Height > MaxCanvasSide ||
            (long)bounds.Width * bounds.Height > ImageCodec.MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(bounds));
        var flat = PaintRenderer.Flatten(state);
        try
        {
            var dst = new SKBitmap(new SKImageInfo(bounds.Width, bounds.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            try
            {
                using var canvas = new SKCanvas(dst);
                canvas.Clear(SKColors.Transparent);
                var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
                canvas.DrawBitmap(flat,
                    new SKRect(0, 0, flat.Width, flat.Height),
                    new SKRect(-bounds.Left, -bounds.Top, flat.Width - bounds.Left, flat.Height - bounds.Top),
                    sampling, null);
                return new PaintState(dst);
            }
            catch
            {
                dst.Dispose();
                throw;
            }
        }
        finally
        {
            flat.Dispose();
        }
    }

    /// <summary>
    /// Extends the canvas to the right and adds <paramref name="block"/> as a movable annotation there.
    /// The previous picture, annotations included, is baked into the new base.
    /// </summary>
    public static PaintState AppendRight(PaintState state, SKBitmap block, out ImageAnnotation placed)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(block);
        if (block.Width < 1 || block.Height < 1) throw new ArgumentException("The block has no pixels.", nameof(block));
        long width = (long)state.Width + block.Width;
        long height = Math.Max(state.Height, block.Height);
        if (width > MaxCanvasSide || height > MaxCanvasSide || width * height > ImageCodec.MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(block));
        var flat = PaintRenderer.Flatten(state);
        try
        {
            var dst = new SKBitmap(new SKImageInfo((int)width, (int)height, SKColorType.Rgba8888, SKAlphaType.Premul));
            try
            {
                using (var canvas = new SKCanvas(dst))
                {
                    canvas.Clear(SKColors.Transparent);
                    canvas.DrawBitmap(flat,
                        new SKRect(0, 0, flat.Width, flat.Height),
                        new SKRect(0, 0, flat.Width, flat.Height),
                        new SKSamplingOptions(SKFilterMode.Nearest), null);
                }
                placed = new ImageAnnotation(
                    new SKRect(state.Width, 0, state.Width + block.Width, block.Height), block, Guid.NewGuid());
                return new PaintState(dst, new Annotation[] { placed });
            }
            catch
            {
                dst.Dispose();
                throw;
            }
        }
        finally
        {
            flat.Dispose();
        }
    }

    /// <summary>
    /// Bakes the state and the pending picture blocks into one new bitmap. The canvas grows to
    /// include every block on the right/bottom; blocks are stretched into their placed rectangles.
    /// </summary>
    public static PaintState ComposeBlocks(PaintState state, IReadOnlyList<ImageAnnotation> blocks)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(blocks);
        long width = state.Width;
        long height = state.Height;
        foreach (var block in blocks)
        {
            if (block == null) throw new ArgumentException("The block is missing.", nameof(blocks));
            if (block.Image == null || block.Image.Width < 1 || block.Image.Height < 1)
                throw new ArgumentException("The block has no pixels.", nameof(blocks));
            var r = block.Rect;
            width = Math.Max(width, (long)MathF.Ceiling(r.Right));
            height = Math.Max(height, (long)MathF.Ceiling(r.Bottom));
        }
        if (width < 1 || height < 1 || width > MaxCanvasSide || height > MaxCanvasSide ||
            width * height > ImageCodec.MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(blocks));
        var flat = PaintRenderer.Flatten(state);
        try
        {
            var dst = new SKBitmap(new SKImageInfo((int)width, (int)height, SKColorType.Rgba8888, SKAlphaType.Premul));
            try
            {
                using (var canvas = new SKCanvas(dst))
                {
                    canvas.Clear(SKColors.Transparent);
                    var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
                    canvas.DrawBitmap(flat, new SKRect(0, 0, flat.Width, flat.Height),
                        new SKRect(0, 0, flat.Width, flat.Height), sampling, null);
                    foreach (var block in blocks)
                        AnnotationPainter.DrawImage(canvas, block);
                }
                return new PaintState(dst);
            }
            catch
            {
                dst.Dispose();
                throw;
            }
        }
        finally
        {
            flat.Dispose();
        }
    }

    /// <summary>Keeps an image annotation inside the canvas when it fits; oversized blocks stick to the top-left.</summary>
    public static SKRect ClampImageRect(SKRect rect, int canvasWidth, int canvasHeight)
    {
        var width = MathF.Max(1f, MathF.Round(rect.Width));
        var height = MathF.Max(1f, MathF.Round(rect.Height));
        var x = Math.Clamp(MathF.Round(rect.Left), 0f, MathF.Max(0f, canvasWidth - width));
        var y = Math.Clamp(MathF.Round(rect.Top), 0f, MathF.Max(0f, canvasHeight - height));
        return new SKRect(x, y, x + width, y + height);
    }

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
