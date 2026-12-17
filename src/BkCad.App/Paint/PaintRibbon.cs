// The Paint module's ribbon pages: the picture commands, the fourteen tools, the stroke
// width and colours, on a shared RibbonBar like the 2D and 3D workspaces.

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
    Crop,
}

internal sealed class PaintRibbon
{
    private static readonly (PaintTool Tool, string Icon, string Label, string Key)[] Tools =
    {
        (PaintTool.Pen, "pencil", "Brush", "B"),
        (PaintTool.Eraser, "erase", "Eraser", "E"),
        (PaintTool.Fill, "paint-bucket", "Fill", "G"),
        (PaintTool.Picker, "pipette", "Color picker", "I"),
        (PaintTool.Line, "diagonal", "Line", "L"),
        (PaintTool.Arrow, "arrow-up-right", "Arrow", "A"),
        (PaintTool.Rect, "square", "Rectangle", "R"),
        (PaintTool.Ellipse, "ring", "Ellipse", "O"),
        (PaintTool.Text, "type", "Text", "T"),
        (PaintTool.Highlight, "highlighter", "Highlight", "H"),
        (PaintTool.Number, "hash", "Number", "N"),
        (PaintTool.Mosaic, "grid-3x3", "Mosaic", "M"),
        (PaintTool.Blur, "droplet", "Blur", "U"),
        (PaintTool.Crop, "crop", "Crop", "C"),
    };

    private static readonly int[] Widths = { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 };

    private readonly PaintWorkspace _ws;

    private PaintRibbon(PaintWorkspace ws) => _ws = ws;

    public static List<RibbonBarTab> Build(PaintWorkspace ws)
    {
        var ribbon = new PaintRibbon(ws);
        return new List<RibbonBarTab> { ribbon.HomeTab(), ribbon.ViewTab() };
    }

    private static Color ToGdi(SKColor c) => Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);

    private bool ShapesTool => _ws.Tool is PaintTool.Rect or PaintTool.Ellipse;

    private static RibbonBarItem Big(string id, string icon, string label, string? keys, Action click,
        Func<bool>? disabled = null) => new()
    {
        Id = id, Icon = icon, Label = label, Keys = keys, Click = click, Disabled = disabled,
    };

    private static RibbonBarItem Small(string id, string icon, string label, string? keys, Action click,
        Func<bool>? disabled = null) => new()
    {
        Id = id, Icon = icon, Label = label, Keys = keys, Click = click, Disabled = disabled, Small = true,
    };

    private RibbonBarTab HomeTab()
    {
        Func<bool> noDoc = () => _ws.State == null;

        var file = new RibbonBarPanel { Title = "File" };
        file.Items.Add(Big("new", "file-plus", "New picture", "Ctrl+N", () => _ws.NewPicture()));
        file.Items.Add(Big("open", "folder-open", "Open picture...", "Ctrl+O", () => _ws.OpenPicture()));
        file.Items.Add(Big("save", "save", "Save picture", "Ctrl+S", () => _ws.Save(), noDoc));
        file.Items.Add(Small("save-as", "save-all", "Save picture as...", "Ctrl+Shift+S", () => _ws.SaveAs(), noDoc));
        file.Items.Add(Small("export", "download", "Export picture...", null, () => _ws.ExportPicture(), noDoc));
        file.Items.Add(Small("merge", "layers", "Merge pictures...", null, () => _ws.MergePictures()));
        file.Items.Add(Small("batch", "images", "Batch compress...", null, () => _ws.BatchCompress()));

        var edit = new RibbonBarPanel { Title = "Edit" };
        edit.Items.Add(Big("undo", "undo", "Undo", "Ctrl+Z", () => _ws.Undo(), () => !_ws.CanUndo));
        edit.Items.Add(Big("redo", "redo", "Redo", "Ctrl+Y", () => _ws.Redo(), () => !_ws.CanRedo));

        var image = new RibbonBarPanel { Title = "Image" };
        image.Items.Add(Small("rot-ccw", "rotate-ccw", "Rotate left 90°", null, () => _ws.Rotate(-1), noDoc));
        image.Items.Add(Small("rot-cw", "rotate-cw", "Rotate right 90°", null, () => _ws.Rotate(1), noDoc));
        image.Items.Add(Small("rot-angle", "rotate", "Rotate by angle...", null, () => _ws.RotateByAngle(), noDoc));
        image.Items.Add(Small("flip-h", "flip-horizontal", "Flip horizontal", null, () => _ws.Flip(true), noDoc));
        image.Items.Add(Small("flip-v", "flip-vertical", "Flip vertical", null, () => _ws.Flip(false), noDoc));
        image.Items.Add(Small("resize", "scale", "Resize picture...", null, () => _ws.ResizePicture(), noDoc));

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
                Keys = t.Key,
                Small = i >= 9,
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
        colors.Items.Add(Small("color-custom", "palette", "More colors...", null, PickCustomColor));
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

        return new RibbonBarTab
        {
            Id = "home",
            Label = "Home",
            Panels = { file, edit, image, tools, colors },
        };
    }

    private RibbonBarTab ViewTab()
    {
        var zoom = new RibbonBarPanel { Title = "Zoom" };
        zoom.Items.Add(Big("fit", "maximize", "Fit to window", "Ctrl+0", () => _ws.FitToWindow()));
        zoom.Items.Add(Big("actual", "expand", "Actual size", "Ctrl+1", () => _ws.ActualSize()));
        zoom.Items.Add(Big("zoom-in", "zoom-in", "Zoom in", "Ctrl++", () => _ws.ZoomIn()));
        zoom.Items.Add(Big("zoom-out", "zoom-out", "Zoom out", "Ctrl+-", () => _ws.ZoomOut()));
        return new RibbonBarTab { Id = "view", Label = "View", Panels = { zoom } };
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
        using var dlg = new ColorDialog { Color = Color.FromArgb(255, c.Red, c.Green, c.Blue), FullOpen = true };
        if (dlg.ShowDialog(_ws.FindForm()) == DialogResult.OK)
            _ws.SetColor(new SKColor(dlg.Color.R, dlg.Color.G, dlg.Color.B, 255));
    }
}
