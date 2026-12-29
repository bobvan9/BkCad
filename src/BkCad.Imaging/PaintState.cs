using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>
/// The picture being edited. <see cref="Base"/> is never mutated after it is handed to a state;
/// every operation produces a new state (bitmaps are shared when they did not change).
/// </summary>
public sealed class PaintState
{
    public SKBitmap Base { get; }
    public IReadOnlyList<Annotation> Annotations { get; }
    public int Width => Base.Width;
    public int Height => Base.Height;
    public long ByteSize => (long)Base.RowBytes * Base.Height;

    public PaintState(SKBitmap baseBitmap, IReadOnlyList<Annotation>? annotations = null)
    {
        Base = baseBitmap ?? throw new ArgumentNullException(nameof(baseBitmap));
        Annotations = annotations ?? Array.Empty<Annotation>();
    }

    public PaintState WithAnnotation(Annotation annotation)
    {
        var list = new List<Annotation>(Annotations.Count + 1);
        list.AddRange(Annotations);
        list.Add(annotation);
        return new PaintState(Base, list);
    }

    public PaintState ReplaceAnnotation(Annotation existing, Annotation replacement)
    {
        var list = new List<Annotation>(Annotations.Count);
        var replaced = false;
        for (var i = 0; i < Annotations.Count; i++)
        {
            var item = Annotations[i];
            if (!replaced && (ReferenceEquals(item, existing) || item == existing))
            {
                list.Add(replacement);
                replaced = true;
            }
            else list.Add(item);
        }
        return replaced ? new PaintState(Base, list) : this;
    }

    public PaintState WithoutAnnotation(Annotation annotation)
    {
        var list = new List<Annotation>(Math.Max(0, Annotations.Count - 1));
        var removed = false;
        foreach (var item in Annotations)
        {
            if (!removed && (ReferenceEquals(item, annotation) || item == annotation))
            {
                removed = true;
                continue;
            }
            list.Add(item);
        }
        return removed ? new PaintState(Base, list) : this;
    }
}
