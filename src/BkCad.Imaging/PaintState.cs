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
}
