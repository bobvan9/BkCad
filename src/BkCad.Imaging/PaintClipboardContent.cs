using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace BkCad.Imaging;

public enum PaintClipboardContentType
{
    Region,
    Annotations,
}

/// <summary>
/// Structured picture clipboard payload: a copied region keeps its source canvas rectangle, and
/// annotations keep their editable records and coordinates, so another picture can paste them at
/// the same place when they fit or at the nearest edge when the target canvas is smaller.
/// </summary>
public sealed class PaintClipboardContent
{
    public const string AppId = "bkcad";
    public const string PayloadKind = "paint";
    public const int Version = 1;

    private const float MaxCoordinate = 10_000_000f;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public PaintClipboardContentType Type { get; init; }
    public int SourceWidth { get; init; }
    public int SourceHeight { get; init; }
    public SKRectI Region { get; init; }
    public SKBitmap? Bitmap { get; init; }
    public IReadOnlyList<Annotation> Annotations { get; init; } = Array.Empty<Annotation>();

    public static string SerializeRegion(SKBitmap region, int sourceWidth, int sourceHeight, SKRectI rect)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (!ValidSize(sourceWidth, sourceHeight)) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (rect.Width <= 0 || rect.Height <= 0) throw new ArgumentOutOfRangeException(nameof(rect));
        var png = ImageCodec.Encode(region, ImageFormat.Png, 100);
        var dto = new RegionDto
        {
            Source = new SizeDto { Width = sourceWidth, Height = sourceHeight },
            Rect = new IntRectDto { X = rect.Left, Y = rect.Top, Width = rect.Width, Height = rect.Height },
            Png = Convert.ToBase64String(png),
        };
        return BuildEnvelope(JsonSerializer.SerializeToNode(dto, JsonOptions));
    }

    public static string SerializeAnnotations(IReadOnlyList<Annotation> annotations, int sourceWidth, int sourceHeight)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        if (!ValidSize(sourceWidth, sourceHeight)) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        var items = new List<AnnotationDto>(annotations.Count);
        foreach (var annotation in annotations)
            if (ToDto(annotation) is { } item) items.Add(item);
        if (items.Count == 0) throw new ArgumentException("No annotations can be copied.", nameof(annotations));
        var dto = new AnnotationsDto
        {
            Source = new SizeDto { Width = sourceWidth, Height = sourceHeight },
            Items = items,
        };
        return BuildEnvelope(JsonSerializer.SerializeToNode(dto, JsonOptions));
    }

    public static string PlainText(Annotation annotation) =>
        annotation is TextAnnotation text ? text.Text : "";

    public static PaintClipboardContent? Parse(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return null;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!TryString(root, "app", out var app) || app != AppId) return null;
            if (!TryInt(root, "v", out var version) || version != Version) return null;
            if (!TryString(root, "kind", out var kind) || kind != PayloadKind) return null;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            if (!TrySource(data, out var sourceWidth, out var sourceHeight)) return null;
            if (!TryString(data, "type", out var type)) return null;
            if (type == "region") return ParseRegion(data, sourceWidth, sourceHeight);
            if (type == "annotations") return ParseAnnotations(data, sourceWidth, sourceHeight);
            return null;
        }
    }

    private static PaintClipboardContent? ParseRegion(JsonElement data, int sourceWidth, int sourceHeight)
    {
        if (!data.TryGetProperty("rect", out var rectEl) || rectEl.ValueKind != JsonValueKind.Object) return null;
        if (!TryInt(rectEl, "x", out var x) || !TryInt(rectEl, "y", out var y) ||
            !TryInt(rectEl, "width", out var width) || !TryInt(rectEl, "height", out var height) ||
            width <= 0 || height <= 0)
            return null;
        if (!TryString(data, "png", out var encoded) || encoded.Length == 0) return null;
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return null;
        }
        if (bytes.Length == 0) return null;
        SKBitmap? bitmap;
        try
        {
            bitmap = ImageCodec.Decode(bytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or ArgumentException)
        {
            return null;
        }
        if (bitmap == null) return null;
        if (bitmap.Width != width || bitmap.Height != height)
        {
            bitmap.Dispose();
            return null;
        }
        return new PaintClipboardContent
        {
            Type = PaintClipboardContentType.Region,
            SourceWidth = sourceWidth,
            SourceHeight = sourceHeight,
            Region = new SKRectI(x, y, x + width, y + height),
            Bitmap = bitmap,
        };
    }

    private static PaintClipboardContent? ParseAnnotations(JsonElement data, int sourceWidth, int sourceHeight)
    {
        if (!data.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array) return null;
        var items = new List<Annotation>();
        foreach (var itemEl in itemsEl.EnumerateArray())
        {
            if (itemEl.ValueKind != JsonValueKind.Object) continue;
            if (FromDto(itemEl) is { } annotation) items.Add(annotation);
        }
        if (items.Count == 0) return null;
        return new PaintClipboardContent
        {
            Type = PaintClipboardContentType.Annotations,
            SourceWidth = sourceWidth,
            SourceHeight = sourceHeight,
            Annotations = items,
        };
    }

    private static string BuildEnvelope(JsonNode? data) =>
        new JsonObject
        {
            ["app"] = AppId,
            ["v"] = Version,
            ["kind"] = PayloadKind,
            ["data"] = data,
        }.ToJsonString(JsonOptions);

    private static bool ValidSize(int width, int height) =>
        width > 0 && height > 0 && width <= PaintOps.MaxCanvasSide && height <= PaintOps.MaxCanvasSide &&
        (long)width * height <= ImageCodec.MaxPixels;

    private static bool TrySource(JsonElement data, out int width, out int height)
    {
        width = height = 0;
        if (!data.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object) return false;
        return TryInt(source, "width", out width) && TryInt(source, "height", out height) && ValidSize(width, height);
    }

    private static AnnotationDto? ToDto(Annotation annotation)
    {
        switch (annotation)
        {
            case LineAnnotation l:
                return new AnnotationDto
                {
                    Kind = "line", X1 = l.Start.X, Y1 = l.Start.Y, X2 = l.End.X, Y2 = l.End.Y,
                    Color = ColorHex(l.Color), Width = l.Width,
                };
            case ArrowAnnotation a:
                return new AnnotationDto
                {
                    Kind = "arrow", X1 = a.Start.X, Y1 = a.Start.Y, X2 = a.End.X, Y2 = a.End.Y,
                    Color = ColorHex(a.Color), Width = a.Width,
                };
            case PenAnnotation p:
                return new AnnotationDto
                {
                    Kind = "pen", Points = p.Points.Select(pt => new PointDto { X = pt.X, Y = pt.Y }).ToList(),
                    Color = ColorHex(p.Color), Width = p.Width,
                };
            case RectAnnotation r:
                return new AnnotationDto
                {
                    Kind = "rect", Rect = FloatRectDto.From(r.Rect), Stroke = ColorHex(r.Stroke),
                    Width = r.Width, Fill = r.Fill is { } rectFill ? ColorHex(rectFill) : null,
                };
            case EllipseAnnotation e:
                return new AnnotationDto
                {
                    Kind = "ellipse", Rect = FloatRectDto.From(e.Rect), Stroke = ColorHex(e.Stroke),
                    Width = e.Width, Fill = e.Fill is { } ellipseFill ? ColorHex(ellipseFill) : null,
                };
            case TextAnnotation t:
                return new AnnotationDto
                {
                    Kind = "text", X = t.Position.X, Y = t.Position.Y, Text = t.Text,
                    FontSize = t.FontSize, Color = ColorHex(t.Color), Bold = t.Bold,
                    Background = t.Background is { } background ? ColorHex(background) : null,
                };
            case HighlightAnnotation h:
                return new AnnotationDto
                {
                    Kind = "highlight", Rect = FloatRectDto.From(h.Rect), Color = ColorHex(h.Color),
                };
            case NumberAnnotation n:
                return new AnnotationDto
                {
                    Kind = "number", X = n.Center.X, Y = n.Center.Y, Number = n.Number,
                    Radius = n.Radius, Color = ColorHex(n.Color),
                };
            case MosaicAnnotation m:
                return new AnnotationDto
                {
                    Kind = "mosaic", Rect = FloatRectDto.From(m.Rect), Block = m.Block,
                };
            case BlurAnnotation b:
                return new AnnotationDto
                {
                    Kind = "blur", Rect = FloatRectDto.From(b.Rect), Sigma = b.Sigma,
                };
            case ImageAnnotation i:
                return new AnnotationDto
                {
                    Kind = "image", Rect = FloatRectDto.From(i.Rect),
                    Png = Convert.ToBase64String(ImageCodec.Encode(i.Image, ImageFormat.Png, 100)),
                };
            default:
                return null;
        }
    }

    private static Annotation? FromDto(JsonElement e)
    {
        if (!TryString(e, "kind", out var kind)) return null;
        switch (kind)
        {
            case "line":
            case "arrow":
            {
                if (!TryNumber(e, "x1", out var x1) || !TryNumber(e, "y1", out var y1) ||
                    !TryNumber(e, "x2", out var x2) || !TryNumber(e, "y2", out var y2) ||
                    !TryColorProperty(e, "color", out var color) || !TryWidth(e, out var width))
                    return null;
                return kind == "line"
                    ? new LineAnnotation(new SKPoint(x1, y1), new SKPoint(x2, y2), color, width)
                    : new ArrowAnnotation(new SKPoint(x1, y1), new SKPoint(x2, y2), color, width);
            }
            case "pen":
            {
                if (!e.TryGetProperty("points", out var pointsEl) || pointsEl.ValueKind != JsonValueKind.Array ||
                    !TryColorProperty(e, "color", out var color) || !TryWidth(e, out var width))
                    return null;
                var points = new List<SKPoint>();
                foreach (var pointEl in pointsEl.EnumerateArray())
                {
                    if (pointEl.ValueKind != JsonValueKind.Object ||
                        !TryNumber(pointEl, "x", out var px) || !TryNumber(pointEl, "y", out var py))
                        return null;
                    points.Add(new SKPoint(px, py));
                    if (points.Count > 200_000) return null;
                }
                if (points.Count == 0) return null;
                return new PenAnnotation(points.ToArray(), color, width);
            }
            case "rect":
            case "ellipse":
            {
                if (!TryRectProperty(e, "rect", out var rect) ||
                    !TryColorProperty(e, "stroke", out var stroke) || !TryWidth(e, out var width) ||
                    !TryOptionalColor(e, "fill", out var fill))
                    return null;
                return kind == "rect"
                    ? new RectAnnotation(rect, stroke, width, fill)
                    : new EllipseAnnotation(rect, stroke, width, fill);
            }
            case "text":
            {
                if (!TryNumber(e, "x", out var x) || !TryNumber(e, "y", out var y) ||
                    !TryString(e, "text", out var text) || string.IsNullOrWhiteSpace(text) ||
                    !TryNumber(e, "fontSize", out var fontSize) || fontSize <= 0 || fontSize > 2000 ||
                    !TryColorProperty(e, "color", out var color) ||
                    !TryOptionalColor(e, "background", out var background))
                    return null;
                var bold = false;
                if (e.TryGetProperty("bold", out var boldEl))
                {
                    if (boldEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    bold = boldEl.GetBoolean();
                }
                return new TextAnnotation(new SKPoint(x, y), text, fontSize, color, bold, background, Guid.NewGuid());
            }
            case "highlight":
            {
                if (!TryRectProperty(e, "rect", out var rect) || !TryColorProperty(e, "color", out var color))
                    return null;
                return new HighlightAnnotation(rect, color);
            }
            case "number":
            {
                if (!TryNumber(e, "x", out var x) || !TryNumber(e, "y", out var y) ||
                    !TryInt(e, "number", out var number) ||
                    !TryNumber(e, "radius", out var radius) || radius <= 0 ||
                    !TryColorProperty(e, "color", out var color))
                    return null;
                return new NumberAnnotation(new SKPoint(x, y), number, radius, color);
            }
            case "mosaic":
            {
                if (!TryRectProperty(e, "rect", out var rect) || !TryInt(e, "block", out var block) || block <= 0)
                    return null;
                return new MosaicAnnotation(rect, block);
            }
            case "blur":
            {
                if (!TryRectProperty(e, "rect", out var rect) ||
                    !TryNumber(e, "sigma", out var sigma) || sigma <= 0)
                    return null;
                return new BlurAnnotation(rect, sigma);
            }
            case "image":
            {
                if (!TryRectProperty(e, "rect", out var rect) ||
                    !TryString(e, "png", out var encoded) || encoded.Length == 0)
                    return null;
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(encoded);
                }
                catch (FormatException)
                {
                    return null;
                }
                if (bytes.Length == 0) return null;
                SKBitmap? bitmap;
                try
                {
                    bitmap = ImageCodec.Decode(bytes);
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or ArgumentException)
                {
                    return null;
                }
                if (bitmap == null) return null;
                return new ImageAnnotation(rect, bitmap, Guid.NewGuid());
            }
            default:
                return null;
        }
    }

    private static bool TryWidth(JsonElement e, out float width)
    {
        if (!TryNumber(e, "width", out width) || width < 0 || width > 1000)
        {
            width = 0;
            return false;
        }
        return true;
    }

    private static bool TryString(JsonElement e, string name, out string value)
    {
        value = "";
        if (!e.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return false;
        value = el.GetString() ?? "";
        return true;
    }

    private static bool TryNumber(JsonElement e, string name, out float value)
    {
        value = 0;
        if (!e.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return false;
        if (!el.TryGetDouble(out var raw) || !double.IsFinite(raw)) return false;
        var f = (float)raw;
        if (!float.IsFinite(f) || MathF.Abs(f) > MaxCoordinate) return false;
        value = f;
        return true;
    }

    private static bool TryInt(JsonElement e, string name, out int value)
    {
        value = 0;
        if (!e.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return false;
        return el.TryGetInt32(out value);
    }

    private static bool TryRectProperty(JsonElement e, string name, out SKRect rect)
    {
        rect = default;
        if (!e.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Object) return false;
        if (!TryNumber(el, "x", out var x) || !TryNumber(el, "y", out var y) ||
            !TryNumber(el, "width", out var width) || !TryNumber(el, "height", out var height) ||
            width <= 0 || height <= 0)
            return false;
        rect = new SKRect(x, y, x + width, y + height);
        return float.IsFinite(rect.Right) && float.IsFinite(rect.Bottom);
    }

    private static bool TryColorProperty(JsonElement e, string name, out SKColor color)
    {
        color = default;
        if (!e.TryGetProperty(name, out var el)) return false;
        return TryColor(el, out color);
    }

    private static bool TryOptionalColor(JsonElement e, string name, out SKColor? color)
    {
        color = null;
        if (!e.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return true;
        if (!TryColor(el, out var parsed)) return false;
        color = parsed;
        return true;
    }

    private static bool TryColor(JsonElement el, out SKColor color)
    {
        color = default;
        if (el.ValueKind != JsonValueKind.String) return false;
        var text = el.GetString();
        if (string.IsNullOrEmpty(text)) return false;
        var hex = text[0] == '#' ? text[1..] : text;
        if (hex.Length is not (6 or 8)) return false;
        if (!TryHexByte(hex, 0, out var first) || !TryHexByte(hex, 2, out var second) ||
            !TryHexByte(hex, 4, out var third))
            return false;
        if (hex.Length == 6)
        {
            color = new SKColor(first, second, third, 255);
            return true;
        }
        if (!TryHexByte(hex, 6, out var fourth)) return false;
        // #AARRGGBB stores alpha first to match the app's colour notation.
        color = new SKColor(second, third, fourth, first);
        return true;
    }

    private static bool TryHexByte(string hex, int start, out byte value) =>
        byte.TryParse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

    private static string ColorHex(SKColor c) => c.Alpha == 255
        ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}"
        : $"#{c.Alpha:X2}{c.Red:X2}{c.Green:X2}{c.Blue:X2}";

    private sealed class SizeDto
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private sealed class IntRectDto
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private sealed class FloatRectDto
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }

        public static FloatRectDto From(SKRect r) => new()
        {
            X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height,
        };
    }

    private sealed class PointDto
    {
        public float X { get; set; }
        public float Y { get; set; }
    }

    private sealed class RegionDto
    {
        public string Type { get; set; } = "region";
        public SizeDto Source { get; set; } = new();
        public IntRectDto Rect { get; set; } = new();
        public string Png { get; set; } = "";
    }

    private sealed class AnnotationsDto
    {
        public string Type { get; set; } = "annotations";
        public SizeDto Source { get; set; } = new();
        public List<AnnotationDto> Items { get; set; } = new();
    }

    private sealed class AnnotationDto
    {
        public string Kind { get; set; } = "";
        public float? X { get; set; }
        public float? Y { get; set; }
        public float? X1 { get; set; }
        public float? Y1 { get; set; }
        public float? X2 { get; set; }
        public float? Y2 { get; set; }
        public string? Text { get; set; }
        public float? FontSize { get; set; }
        public bool? Bold { get; set; }
        public string? Color { get; set; }
        public string? Stroke { get; set; }
        public string? Fill { get; set; }
        public string? Background { get; set; }
        public float? Width { get; set; }
        public FloatRectDto? Rect { get; set; }
        public List<PointDto>? Points { get; set; }
        public int? Number { get; set; }
        public float? Radius { get; set; }
        public int? Block { get; set; }
        public float? Sigma { get; set; }
        public string? Png { get; set; }
    }
}
