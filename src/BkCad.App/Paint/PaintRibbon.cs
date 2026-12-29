// The Paint module's ribbon pages: the picture commands, the tools, the stroke
// width and colours, on a shared RibbonBar.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Paint;

internal enum PaintTool
{
    Pen,
    Eraser,
    Fill,
    Picker,
    Line,
    Arrow,
    Rect,
    Ellipse,
    Text,
    Highlight,
    Number,
    Mosaic,
    Blur,
    Copy,
    Cut,
    Crop,
}

internal sealed class PaintRibbon
{
    private static readonly (PaintTool Tool, string Icon, string Label)[] Tools =
    {
        (PaintTool.Pen, "pencil", "Brush"),
        (PaintTool.Eraser, "erase", "Eraser"),
        (PaintTool.Fill, "paint-bucket", "Fill"),
        (PaintTool.Picker, "pipette", "Color picker"),
        (PaintTool.Line, "diagonal", "Line"),
        (PaintTool.Arrow, "arrow-up-right", "Arrow"),
        (PaintTool.Rect, "square", "Rectangle"),
        (PaintTool.Ellipse, "ring", "Ellipse"),
        (PaintTool.Text, "type", "Text"),
        (PaintTool.Copy, "copy", "Copy"),
        (PaintTool.Cut, "cut", "Cut"),
        (PaintTool.Highlight, "highlighter", "Highlight"),
        (PaintTool.Number, "hash", "Number"),
        (PaintTool.Mosaic, "grid-3x3", "Mosaic"),
        (PaintTool.Blur, "droplet", "Blur"),
        (PaintTool.Crop, "crop", "Crop"),
    };

    private static bool IsSmallTool(PaintTool tool) =>
        tool is PaintTool.Highlight or PaintTool.Number or PaintTool.Mosaic or PaintTool.Blur or PaintTool.Crop;

    private static readonly int[] Widths = { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 };

    private readonly PaintWorkspace _ws;

    private PaintRibbon(PaintWorkspace ws) => _ws = ws;

    public static List<RibbonBarTab> Build(PaintWorkspace ws)
    {
        var ribbon = new PaintRibbon(ws);
        return new List<RibbonBarTab> { ribbon.HomeTab() };
    }

    private static Color ToGdi(SKColor c) => Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);

    private bool ShapesTool => _ws.Tool is PaintTool.Rect or PaintTool.Ellipse;

    private static RibbonBarItem Big(string id, string icon, string label, Action click,
        Func<bool>? disabled = null) => new()
    {
        Id = id, Icon = icon, Label = label, Click = click, Disabled = disabled,
    };

    private static RibbonBarItem Small(string id, string icon, string label, Action click,
        Func<bool>? disabled = null) => new()
    {
        Id = id, Icon = icon, Label = label, Click = click, Disabled = disabled, Small = true,
    };

    private RibbonBarTab HomeTab()
    {
        Func<bool> noDoc = () => _ws.State == null;

        var clipboard = new RibbonBarPanel { Title = "Clipboard" };
        clipboard.Items.Add(Big("paste", "paste", "Paste from clipboard", () => _ws.PasteFromClipboard()));
        clipboard.Items.Add(Small("copy", "copy", "Copy to clipboard", () => _ws.CopyToClipboard(), noDoc));

        var file = new RibbonBarPanel { Title = "File" };
        file.Items.Add(Big("new", "file-plus", "New picture", () => _ws.NewPicture()));
        file.Items.Add(Small("save-as", "save-all", "Save picture as...", () => _ws.SaveAs(), noDoc));
        file.Items.Add(Small("export", "download", "Export picture...", () => _ws.ExportPicture(), noDoc));
        file.Items.Add(Small("merge", "layers", "Merge pictures...", () => _ws.MergePictures()));
        file.Items.Add(Small("batch", "images", "Batch compress...", () => _ws.BatchCompress()));

        var image = new RibbonBarPanel { Title = "Image" };
        image.Items.Add(Small("rot-ccw", "rotate-ccw", "Rotate left 90°", () => _ws.Rotate(-1), noDoc));
        image.Items.Add(Small("rot-cw", "rotate-cw", "Rotate right 90°", () => _ws.Rotate(1), noDoc));
        image.Items.Add(Small("rot-angle", "rotate", "Rotate by angle...", () => _ws.RotateByAngle(), noDoc));
        image.Items.Add(Small("flip-h", "flip-horizontal", "Flip horizontal", () => _ws.Flip(true), noDoc));
        image.Items.Add(Small("flip-v", "flip-vertical", "Flip vertical", () => _ws.Flip(false), noDoc));
        image.Items.Add(Small("resize", "scale", "Resize picture...", () => _ws.ResizePicture(), noDoc));

        var tools = new RibbonBarPanel { Title = "Tools" };
        for (var i = 0; i < Tools.Length; i++)
        {
            var t = Tools[i];
            var tool = t.Tool;
            tools.Items.Add(new RibbonBarItem
            {
                Id = "tool:" + tool,
                Icon = t.Icon,
                Label = t.Label,
                Small = IsSmallTool(tool),
                Click = () => _ws.SetTool(tool),
                Checked = () => _ws.Tool == tool,
            });
        }

        var colors = new RibbonBarPanel { Title = "Colors" };
        colors.Items.Add(new RibbonBarItem
        {
            Id = "color",
            Label = "Current color",
            Desc = "Pick a custom color",
            Swatch = () => ToGdi(_ws.Color),
            Click = PickCustomColor,
        });
        for (var i = 0; i < PaintWorkspace.Palette.Length; i++)
        {
            var c = PaintWorkspace.Palette[i];
            colors.Items.Add(new RibbonBarItem
            {
                Id = "swatch:" + i,
                Small = true,
                IconOnly = true,
                Swatch = () => ToGdi(c),
                Tip = "Color: " + PaintWorkspace.PaletteNames[i],
                Checked = () => _ws.Color.Alpha == 255 && _ws.Color.Red == c.Red && _ws.Color.Green == c.Green && _ws.Color.Blue == c.Blue,
                Click = () => _ws.SetColor(c),
            });
        }
        colors.Items.Add(Small("color-custom", "palette", "More colors...", PickCustomColor));
        colors.Items.Add(new RibbonBarItem
        {
            Id = "width",
            Small = true,
            Icon = "ruler",
            LabelOf = () => string.Format(CultureInfo.InvariantCulture, "{0:0} px", _ws.StrokeWidth),
            Tip = "Stroke width",
            Menu = WidthMenu,
            MenuOnClick = true,
        });
        colors.Items.Add(new RibbonBarItem
        {
            Id = "fill-shapes",
            Small = true,
            Icon = "square",
            Label = "Fill shapes",
            Desc = "Draw rectangles and ellipses filled with the current color",
            Checked = () => ShapesTool && _ws.FillShapes,
            Disabled = () => !ShapesTool,
            Click = () => _ws.ToggleFillShapes(),
        });

        var zoom = new RibbonBarPanel { Title = "Zoom" };
        zoom.Items.Add(Big("fit", "maximize", "Fit to window", () => _ws.FitToWindow()));
        zoom.Items.Add(Big("actual", "expand", "Actual size", () => _ws.ActualSize()));
        zoom.Items.Add(Big("zoom-in", "zoom-in", "Zoom in", () => _ws.ZoomIn()));
        zoom.Items.Add(Big("zoom-out", "zoom-out", "Zoom out", () => _ws.ZoomOut()));

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { clipboard, file, image, tools, colors, zoom },
        };
    }

    private List<MenuItem> WidthMenu()
    {
        var items = new List<MenuItem>();
        foreach (var w in Widths)
        {
            var width = w;
            items.Add(new MenuItem
            {
                Label = string.Format(CultureInfo.InvariantCulture, "{0} px", width),
                Radio = true,
                Checked = Math.Abs(_ws.StrokeWidth - width) < 0.01f,
                Action = () => _ws.SetStrokeWidth(width),
            });
        }
        return items;
    }

    private void PickCustomColor()
    {
        Tooltips.Hide();
        var c = _ws.Color;
        var picked = ColorPickerDialog.Pick(_ws.FindForm(), Color.FromArgb(255, c.Red, c.Green, c.Blue));
        if (picked is { } col)
            _ws.SetColor(new SKColor(col.R, col.G, col.B, 255));
    }
}
