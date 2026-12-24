using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>Paints annotations in image pixels. Annotations reading pixels (mosaic, blur) use the base snapshot.</summary>
public static class AnnotationPainter
{
    public const float TextLineFactor = 1.35f;
    public const float TextPadding = 6f;

    private static readonly SKTypeface RegularTypeface = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyle.Normal) ?? SKTypeface.Default;
    private static readonly SKTypeface BoldTypeface = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyle.Bold) ?? SKTypeface.Default;

    public static void Draw(SKCanvas canvas, Annotation annotation, SKBitmap snapshot)
    {
        switch (annotation)
        {
            case LineAnnotation l:
                DrawLine(canvas, l.Start, l.End, l.Color, l.Width);
                break;
            case ArrowAnnotation a:
                DrawArrow(canvas, a.Start, a.End, a.Color, a.Width);
                break;
            case PenAnnotation p:
                DrawPen(canvas, p);
                break;
            case RectAnnotation r:
                if (r.Fill is { } rectFill) FillRect(canvas, r.Rect, rectFill);
                DrawRectStroke(canvas, r.Rect, r.Stroke, r.Width);
                break;
            case EllipseAnnotation e:
                if (e.Fill is { } ellipseFill) FillEllipse(canvas, e.Rect, ellipseFill);
                DrawEllipseStroke(canvas, e.Rect, e.Stroke, e.Width);
                break;
            case TextAnnotation t:
                DrawText(canvas, t);
                break;
            case HighlightAnnotation h:
                FillRect(canvas, h.Rect, h.Color);
                break;
            case NumberAnnotation n:
                DrawNumber(canvas, n);
                break;
            case MosaicAnnotation m:
                DrawMosaic(canvas, m, snapshot);
                break;
            case BlurAnnotation b:
                DrawBlur(canvas, b, snapshot);
                break;
            case ImageAnnotation i:
                DrawImage(canvas, i);
                break;
        }
    }

    /// <summary>The box the text occupies when drawn, with its top-left at <see cref="TextAnnotation.Position"/>.</summary>
    public static SKRect MeasureText(TextAnnotation t)
    {
        using var font = MakeFont(t.FontSize, t.Bold);
        var lines = SplitLines(t.Text);
        var width = 0f;
        foreach (var line in lines) width = MathF.Max(width, font.MeasureText(line));
        return new SKRect(t.Position.X, t.Position.Y, t.Position.X + width, t.Position.Y + lines.Length * t.FontSize * TextLineFactor);
    }

    public static void DrawLine(SKCanvas canvas, SKPoint start, SKPoint end, SKColor color, float width)
    {
        using var paint = StrokePaint(color, width);
        canvas.DrawLine(start, end, paint);
    }

    /// <summary>A straight line that ends at the tail of a filled triangular head, so the line never pokes out of the tip.</summary>
    public static void DrawArrow(SKCanvas canvas, SKPoint start, SKPoint end, SKColor color, float width)
    {
        float dx = end.X - start.X, dy = end.Y - start.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.001f) return;
        float ux = dx / len, uy = dy / len;
        var head = MathF.Min(len, MathF.Max(10f, width * 3.5f + 4f));
        var half = head * 0.42f;
        var tail = new SKPoint(end.X - ux * head, end.Y - uy * head);
        if (len - head > 0.01f)
        {
            using var line = StrokePaint(color, width);
            line.StrokeCap = SKStrokeCap.Butt;
            canvas.DrawLine(start, tail, line);
        }
        float nx = -uy, ny = ux;
        using var builder = new SKPathBuilder();
        builder.MoveTo(end);
        builder.LineTo(tail.X + nx * half, tail.Y + ny * half);
        builder.LineTo(tail.X - nx * half, tail.Y - ny * half);
        builder.Close();
        using var path = builder.Detach();
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color };
        canvas.DrawPath(path, fill);
    }

    public static void DrawPen(SKCanvas canvas, PenAnnotation p)
    {
        if (p.Points.Count == 0) return;
        using var paint = StrokePaint(p.Color, p.Width);
        if (p.Points.Count == 1)
        {
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawCircle(p.Points[0], MathF.Max(0.5f, p.Width / 2f), paint);
            return;
        }
        using var builder = new SKPathBuilder();
        builder.MoveTo(p.Points[0]);
        for (var i = 1; i < p.Points.Count; i++) builder.LineTo(p.Points[i]);
        using var path = builder.Detach();
        canvas.DrawPath(path, paint);
    }

    public static void FillRect(SKCanvas canvas, SKRect rect, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color };
        canvas.DrawRect(rect, paint);
    }

    private static void DrawRectStroke(SKCanvas canvas, SKRect rect, SKColor color, float width)
    {
        using var paint = StrokePaint(color, width);
        paint.StrokeJoin = SKStrokeJoin.Miter;
        canvas.DrawRect(rect, paint);
    }

    private static void FillEllipse(SKCanvas canvas, SKRect rect, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color };
        canvas.DrawOval(rect, paint);
    }

    private static void DrawEllipseStroke(SKCanvas canvas, SKRect rect, SKColor color, float width)
    {
        using var paint = StrokePaint(color, width);
        canvas.DrawOval(rect, paint);
    }

    private static void DrawText(SKCanvas canvas, TextAnnotation t)
    {
        if (string.IsNullOrEmpty(t.Text)) return;
        using var font = MakeFont(t.FontSize, t.Bold);
        var lines = SplitLines(t.Text);
        var lineH = t.FontSize * TextLineFactor;
        var width = 0f;
        foreach (var line in lines) width = MathF.Max(width, font.MeasureText(line));
        if (t.Background is { } bg)
        {
            using var bgPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = bg };
            canvas.DrawRoundRect(new SKRect(t.Position.X - TextPadding, t.Position.Y - TextPadding * 0.5f,
                t.Position.X + width + TextPadding, t.Position.Y + lines.Length * lineH + TextPadding * 0.5f), 4f, 4f, bgPaint);
        }
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = t.Color };
        var m = font.Metrics;
        var glyphH = m.Descent - m.Ascent;
        var baseline0 = t.Position.Y + (lineH - glyphH) / 2f - m.Ascent;
        for (var i = 0; i < lines.Length; i++)
            canvas.DrawText(lines[i], t.Position.X, baseline0 + i * lineH, SKTextAlign.Left, font, paint);
    }

    private static void DrawNumber(SKCanvas canvas, NumberAnnotation n)
    {
        using (var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = n.Color })
            canvas.DrawCircle(n.Center, n.Radius, fill);
        var label = n.Number.ToString();
        using var font = new SKFont(BoldTypeface, MathF.Max(1f, n.Radius * 1.15f));
        using var text = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = SKColors.White };
        var w = font.MeasureText(label);
        var m = font.Metrics;
        canvas.DrawText(label, n.Center.X - w / 2f, n.Center.Y - (m.Ascent + m.Descent) / 2f, SKTextAlign.Left, font, text);
    }

    private static void DrawMosaic(SKCanvas canvas, MosaicAnnotation m, SKBitmap snapshot)
    {
        var rect = SKRect.Intersect(m.Rect, new SKRect(0, 0, snapshot.Width, snapshot.Height));
        var area = SKRectI.Round(rect);
        if (area.Width < 1 || area.Height < 1) return;
        int block = Math.Max(2, m.Block);
        int bx = Math.Max(1, (area.Width + block - 1) / block);
        int by = Math.Max(1, (area.Height + block - 1) / block);
        var nearest = new SKSamplingOptions(SKFilterMode.Nearest);
        using var region = new SKBitmap(new SKImageInfo(area.Width, area.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var rc = new SKCanvas(region))
            rc.DrawBitmap(snapshot, area, new SKRect(0, 0, area.Width, area.Height), nearest, null);
        using var small = new SKBitmap(new SKImageInfo(bx, by, SKColorType.Rgba8888, SKAlphaType.Premul));
        unsafe
        {
            var sp = (uint*)region.GetPixels().ToPointer();
            var dp = (uint*)small.GetPixels().ToPointer();
            int ss = region.RowBytes / 4, ds = small.RowBytes / 4;
            for (var cellY = 0; cellY < by; cellY++)
            for (var cellX = 0; cellX < bx; cellX++)
            {
                int x0 = cellX * block, x1 = Math.Min(area.Width, x0 + block);
                int y0 = cellY * block, y1 = Math.Min(area.Height, y0 + block);
                ulong r = 0, g = 0, b = 0, a = 0, n = 0;
                for (var y = y0; y < y1; y++)
                {
                    var row = sp + y * ss;
                    for (var x = x0; x < x1; x++)
                    {
                        var p = row[x];
                        r += p & 0xFF;
                        g += p >> 8 & 0xFF;
                        b += p >> 16 & 0xFF;
                        a += p >> 24;
                        n++;
                    }
                }
                if (n == 0) n = 1;
                dp[cellY * ds + cellX] = (uint)(a / n) << 24 | (uint)(b / n) << 16 | (uint)(g / n) << 8 | (uint)(r / n);
            }
        }
        canvas.Save();
        canvas.ClipRect(rect);
        canvas.DrawBitmap(small, new SKRect(0, 0, bx, by), new SKRect(area.Left, area.Top, area.Right, area.Bottom), nearest, null);
        canvas.Restore();
    }

    public static void DrawImage(SKCanvas canvas, ImageAnnotation image)
    {
        if (image.Image.Width < 1 || image.Image.Height < 1) return;
        if (image.Rect.Width <= 0 || image.Rect.Height <= 0) return;
        canvas.DrawBitmap(image.Image, new SKRect(0, 0, image.Image.Width, image.Image.Height), image.Rect,
            new SKSamplingOptions(SKFilterMode.Nearest), null);
    }

    private static void DrawBlur(SKCanvas canvas, BlurAnnotation b, SKBitmap snapshot)
    {
        var rect = SKRect.Intersect(b.Rect, new SKRect(0, 0, snapshot.Width, snapshot.Height));
        if (rect.Width < 1 || rect.Height < 1) return;
        var sigma = MathF.Max(0.5f, b.Sigma);
        var pad = sigma * 3f + 2f;
        var src = new SKRect(
            MathF.Max(0, rect.Left - pad), MathF.Max(0, rect.Top - pad),
            MathF.Min(snapshot.Width, rect.Right + pad), MathF.Min(snapshot.Height, rect.Bottom + pad));
        if (src.Width <= 0 || src.Height <= 0) return;
        canvas.Save();
        canvas.ClipRect(rect);
        using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) };
        canvas.DrawBitmap(snapshot, src, src, new SKSamplingOptions(SKFilterMode.Nearest), paint);
        canvas.Restore();
    }

    private static SKFont MakeFont(float size, bool bold) => new(bold ? BoldTypeface : RegularTypeface, MathF.Max(1f, size));

    private static SKPaint StrokePaint(SKColor color, float width) => new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = MathF.Max(1f, width),
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        Color = color,
    };

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
}
