using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>Bounds, hit testing and translation of annotations in image pixel coordinates.</summary>
public static class AnnotationGeometry
{
    private const float HitPadding = 4f;

    public static SKRect Bounds(Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        return annotation switch
        {
            LineAnnotation l => SegmentBounds(l.Start, l.End, l.Width),
            ArrowAnnotation a => SegmentBounds(a.Start, a.End, a.Width),
            PenAnnotation p => PenBounds(p),
            RectAnnotation r => Inflate(Normalize(r.Rect), r.Width / 2f),
            EllipseAnnotation e => Inflate(Normalize(e.Rect), e.Width / 2f),
            TextAnnotation t => TextBounds(t),
            HighlightAnnotation h => Normalize(h.Rect),
            NumberAnnotation n => new SKRect(n.Center.X - n.Radius, n.Center.Y - n.Radius,
                n.Center.X + n.Radius, n.Center.Y + n.Radius),
            MosaicAnnotation m => Normalize(m.Rect),
            BlurAnnotation b => Normalize(b.Rect),
            ImageAnnotation i => Normalize(i.Rect),
            _ => SKRect.Empty,
        };
    }

    public static SKRect Bounds(IReadOnlyList<Annotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        var hasBounds = false;
        float left = 0, top = 0, right = 0, bottom = 0;
        foreach (var annotation in annotations)
        {
            var r = Bounds(annotation);
            if (r.Width <= 0 && r.Height <= 0) continue;
            if (!hasBounds)
            {
                left = r.Left; top = r.Top; right = r.Right; bottom = r.Bottom;
                hasBounds = true;
            }
            else
            {
                left = MathF.Min(left, r.Left);
                top = MathF.Min(top, r.Top);
                right = MathF.Max(right, r.Right);
                bottom = MathF.Max(bottom, r.Bottom);
            }
        }
        return hasBounds ? new SKRect(left, top, right, bottom) : SKRect.Empty;
    }

    /// <summary>The topmost annotation under <paramref name="point"/>, or null.</summary>
    public static Annotation? HitTest(PaintState? state, SKPoint point)
    {
        if (state == null) return null;
        for (var i = state.Annotations.Count - 1; i >= 0; i--)
            if (Hit(state.Annotations[i], point)) return state.Annotations[i];
        return null;
    }

    /// <summary>The topmost text block under <paramref name="point"/>, or null when no text is there.</summary>
    public static TextAnnotation? HitTestText(PaintState? state, SKPoint point)
    {
        if (state == null) return null;
        for (var i = state.Annotations.Count - 1; i >= 0; i--)
            if (state.Annotations[i] is TextAnnotation text && Hit(text, point)) return text;
        return null;
    }

    /// <summary>The text position that keeps a block inside the canvas (oversized text sticks to the top-left).</summary>
    public static SKPoint ClampTextPosition(PaintState state, TextAnnotation text, SKPoint position)
    {
        var bounds = Bounds(text);
        var delta = PlacementDelta(
            new SKRect(position.X, position.Y, position.X + bounds.Width, position.Y + bounds.Height),
            state.Width, state.Height);
        return new SKPoint(MathF.Round(position.X + delta.X), MathF.Round(position.Y + delta.Y));
    }

    /// <summary>
    /// Moves a group's bounds just inside the target canvas: they keep their coordinates when they fit,
    /// otherwise they slide to the nearest edge. Oversized content sticks to the top-left corner.
    /// </summary>
    public static SKPoint PlacementDelta(SKRect bounds, int targetWidth, int targetHeight)
    {
        var width = MathF.Max(0f, bounds.Width);
        var height = MathF.Max(0f, bounds.Height);
        var maxLeft = MathF.Max(0f, targetWidth - width);
        var maxTop = MathF.Max(0f, targetHeight - height);
        var left = width <= targetWidth ? Math.Clamp(bounds.Left, 0f, maxLeft) : 0f;
        var top = height <= targetHeight ? Math.Clamp(bounds.Top, 0f, maxTop) : 0f;
        return new SKPoint(left - bounds.Left, top - bounds.Top);
    }

    public static Annotation Translate(Annotation annotation, float dx, float dy)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (dx == 0f && dy == 0f) return annotation;
        return annotation switch
        {
            LineAnnotation l => l with { Start = Shift(l.Start, dx, dy), End = Shift(l.End, dx, dy) },
            ArrowAnnotation a => a with { Start = Shift(a.Start, dx, dy), End = Shift(a.End, dx, dy) },
            PenAnnotation p => p with { Points = p.Points.Select(pt => Shift(pt, dx, dy)).ToArray() },
            RectAnnotation r => r with { Rect = Shift(r.Rect, dx, dy) },
            EllipseAnnotation e => e with { Rect = Shift(e.Rect, dx, dy) },
            TextAnnotation t => t with { Position = Shift(t.Position, dx, dy) },
            HighlightAnnotation h => h with { Rect = Shift(h.Rect, dx, dy) },
            NumberAnnotation n => n with { Center = Shift(n.Center, dx, dy) },
            MosaicAnnotation m => m with { Rect = Shift(m.Rect, dx, dy) },
            BlurAnnotation b => b with { Rect = Shift(b.Rect, dx, dy) },
            ImageAnnotation i => i with { Rect = Shift(i.Rect, dx, dy) },
            _ => annotation,
        };
    }

    private static bool Hit(Annotation annotation, SKPoint point)
    {
        switch (annotation)
        {
            case LineAnnotation l:
                return DistanceToSegment(point, l.Start, l.End) <= MathF.Max(4f, l.Width / 2f + HitPadding);
            case ArrowAnnotation a:
                return DistanceToSegment(point, a.Start, a.End) <= MathF.Max(4f, a.Width / 2f + HitPadding);
            case PenAnnotation p:
            {
                if (p.Points.Count == 0) return false;
                var tolerance = MathF.Max(4f, p.Width / 2f + HitPadding);
                if (p.Points.Count == 1) return Distance(point, p.Points[0]) <= tolerance;
                for (var i = 1; i < p.Points.Count; i++)
                    if (DistanceToSegment(point, p.Points[i - 1], p.Points[i]) <= tolerance) return true;
                return false;
            }
            case RectAnnotation r:
                return Inflate(Normalize(r.Rect), MathF.Max(r.Width, 1f) / 2f + HitPadding).Contains(point);
            case EllipseAnnotation e:
                return Inflate(Normalize(e.Rect), MathF.Max(e.Width, 1f) / 2f + HitPadding).Contains(point);
            case TextAnnotation t:
                return Inflate(TextBounds(t), HitPadding).Contains(point);
            case HighlightAnnotation h:
                return Inflate(Normalize(h.Rect), HitPadding).Contains(point);
            case NumberAnnotation n:
                return Distance(point, n.Center) <= n.Radius + HitPadding;
            case MosaicAnnotation m:
                return Inflate(Normalize(m.Rect), HitPadding).Contains(point);
            case BlurAnnotation b:
                return Inflate(Normalize(b.Rect), HitPadding).Contains(point);
            case ImageAnnotation i:
                return Inflate(Normalize(i.Rect), HitPadding).Contains(point);
            default:
                return false;
        }
    }

    private static SKRect TextBounds(TextAnnotation text)
    {
        var r = AnnotationPainter.MeasureText(text);
        if (text.Background == null) return Normalize(r);
        return new SKRect(
            r.Left - AnnotationPainter.TextPadding,
            r.Top - AnnotationPainter.TextPadding * 0.5f,
            r.Right + AnnotationPainter.TextPadding,
            r.Bottom + AnnotationPainter.TextPadding * 0.5f);
    }

    private static SKRect PenBounds(PenAnnotation pen)
    {
        if (pen.Points.Count == 0) return SKRect.Empty;
        float left = pen.Points[0].X, top = pen.Points[0].Y;
        float right = left, bottom = top;
        for (var i = 1; i < pen.Points.Count; i++)
        {
            var p = pen.Points[i];
            left = MathF.Min(left, p.X);
            top = MathF.Min(top, p.Y);
            right = MathF.Max(right, p.X);
            bottom = MathF.Max(bottom, p.Y);
        }
        return Inflate(new SKRect(left, top, right, bottom), MathF.Max(1f, pen.Width) / 2f);
    }

    private static SKRect SegmentBounds(SKPoint start, SKPoint end, float width)
    {
        var rect = new SKRect(
            MathF.Min(start.X, end.X), MathF.Min(start.Y, end.Y),
            MathF.Max(start.X, end.X), MathF.Max(start.Y, end.Y));
        return Inflate(rect, MathF.Max(1f, width) / 2f);
    }

    private static SKRect Normalize(SKRect r) => new(
        MathF.Min(r.Left, r.Right), MathF.Min(r.Top, r.Bottom),
        MathF.Max(r.Left, r.Right), MathF.Max(r.Top, r.Bottom));

    private static SKRect Inflate(SKRect r, float amount) =>
        new(r.Left - amount, r.Top - amount, r.Right + amount, r.Bottom + amount);

    private static SKPoint Shift(SKPoint p, float dx, float dy) => new(p.X + dx, p.Y + dy);

    private static SKRect Shift(SKRect r, float dx, float dy) =>
        new(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy);

    private static float Distance(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static float DistanceToSegment(SKPoint p, SKPoint a, SKPoint b)
    {
        float vx = b.X - a.X, vy = b.Y - a.Y;
        var lengthSq = vx * vx + vy * vy;
        if (lengthSq < 0.0001f) return Distance(p, a);
        var t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lengthSq, 0f, 1f);
        return Distance(p, new SKPoint(a.X + vx * t, a.Y + vy * t));
    }
}
