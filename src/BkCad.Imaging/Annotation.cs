using SkiaSharp;

namespace BkCad.Imaging;

/// <summary>An overlay drawn on top of the base bitmap, in image pixel coordinates.</summary>
public abstract record Annotation;

public sealed record LineAnnotation(SKPoint Start, SKPoint End, SKColor Color, float Width) : Annotation;

public sealed record ArrowAnnotation(SKPoint Start, SKPoint End, SKColor Color, float Width) : Annotation;

public sealed record PenAnnotation(IReadOnlyList<SKPoint> Points, SKColor Color, float Width) : Annotation;

public sealed record RectAnnotation(SKRect Rect, SKColor Stroke, float Width, SKColor? Fill = null) : Annotation;

public sealed record EllipseAnnotation(SKRect Rect, SKColor Stroke, float Width, SKColor? Fill = null) : Annotation;

/// <summary>
/// A text block that stays editable until the user bakes it into the picture: <see cref="Id"/>
/// identifies it while it is selected, moved or restyled.
/// </summary>
public sealed record TextAnnotation(SKPoint Position, string Text, float FontSize, SKColor Color, bool Bold = false, SKColor? Background = null, Guid Id = default) : Annotation
{
    public TextAnnotation WithPosition(SKPoint position) => this with { Position = position };
}

public sealed record HighlightAnnotation(SKRect Rect, SKColor Color) : Annotation;

public sealed record NumberAnnotation(SKPoint Center, int Number, float Radius, SKColor Color) : Annotation;

/// <summary>Pixelates the base bitmap inside the rectangle.</summary>
public sealed record MosaicAnnotation(SKRect Rect, int Block) : Annotation;

/// <summary>Blurs the base bitmap inside the rectangle.</summary>
public sealed record BlurAnnotation(SKRect Rect, float Sigma) : Annotation;

/// <summary>A pasted picture block that can be moved around the canvas.</summary>
public sealed record ImageAnnotation(SKRect Rect, SKBitmap Image, Guid Id) : Annotation
{
    public ImageAnnotation WithRect(SKRect rect) => this with { Rect = rect };
}
