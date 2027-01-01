// Text blocks stay objects on the canvas: a text can be selected, dragged, restyled,
// re-edited or deleted, and only becomes pixels when the user bakes it into the picture.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Paint;

internal sealed partial class PaintWorkspace
{
    public TextAnnotation? ActiveText => ActiveTextIn(State);

    internal TextAnnotation? ActiveTextIn(PaintState? state)
    {
        if (state == null || _activeTextId is not { } id) return null;
        foreach (var annotation in state.Annotations)
            if (annotation is TextAnnotation text && text.Id == id) return text;
        return null;
    }

    /// <summary>The topmost text block under a point in image pixels, or null.</summary>
    public TextAnnotation? TextAt(SKPoint point) => AnnotationGeometry.HitTestText(State, point);

    /// <summary>Selects a text block so its frame, move handle and bake button show; null clears it.</summary>
    public void SelectText(TextAnnotation? text)
    {
        var state = State;
        if (state == null || _viewing) text = null;
        Guid? id = null;
        if (text != null)
        {
            id = text.Id;
            if (id == Guid.Empty)
            {
                // A text that came from an old payload has no id yet; give it one so it can be
                // found again after it is moved or restyled.
                var tagged = text with { Id = Guid.NewGuid() };
                PushState(state!.ReplaceAnnotation(text, tagged));
                id = tagged.Id;
            }
        }
        if (_activeTextId == id) return;
        _activeTextId = id;
        _canvas.UpdateCursor();
        _canvas.Invalidate();
    }

    public void ClearTextSelection() => SelectText(null);

    /// <summary>Inserts a new text block at a point; the block stays selected and editable.</summary>
    public void AddTextAt(SKPoint position)
    {
        var state = State;
        if (state == null || _viewing) return;
        var defaultSize = Math.Clamp(MathF.Round(MathF.Min(state.Width, state.Height) * 0.04f), 14f, 96f);
        (string Text, float FontSize, bool Bold)? result;
        using (var dlg = new PaintTextDialog(defaultSize))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            result = dlg.Result;
        }
        if (result is not { } r) return;
        var text = new TextAnnotation(position, r.Text, r.FontSize, _color, r.Bold, null, Guid.NewGuid());
        CommitAnnotation(text);
        _activeTextId = text.Id;
        _canvas.UpdateCursor();
        _canvas.Invalidate();
        AppLog.Info("PIC: added a text block");
    }

    /// <summary>Re-opens the text dialog on the selected block to change its words, size or weight.</summary>
    public void EditActiveText()
    {
        var state = State;
        if (state == null || _viewing) return;
        if (ActiveTextIn(state) is not { } text) return;
        (string Text, float FontSize, bool Bold)? result;
        using (var dlg = new PaintTextDialog(text.FontSize, text.Text, text.Bold))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            result = dlg.Result;
        }
        if (result is not { } r) return;
        var updated = text with { Text = r.Text, FontSize = r.FontSize, Bold = r.Bold };
        if (updated == text) return;
        PushState(state.ReplaceAnnotation(text, updated));
        AppLog.Info("PIC: edited the selected text");
    }

    public void SetActiveTextColor(SKColor color)
    {
        var state = State;
        if (state == null || _viewing) return;
        if (ActiveTextIn(state) is not { } text) return;
        var rgb = new SKColor(color.Red, color.Green, color.Blue);
        if (text.Color == rgb) return;
        PushState(state.ReplaceAnnotation(text, text with { Color = rgb }));
        AppLog.Info("PIC: recoloured the selected text");
    }

    public void DeleteActiveText()
    {
        var state = State;
        if (state == null || _viewing) return;
        if (ActiveTextIn(state) is not { } text) return;
        _activeTextId = null;
        PushState(PaintOps.RemoveAnnotation(state, text));
        AppLog.Info("PIC: deleted the selected text");
    }

    /// <summary>Moves a text block to a new top-left, kept inside the canvas.</summary>
    public void CommitTextMove(Guid id, SKPoint position)
    {
        var state = State;
        if (state == null || _viewing) return;
        TextAnnotation? text = null;
        foreach (var annotation in state.Annotations)
            if (annotation is TextAnnotation found && found.Id == id)
            {
                text = found;
                break;
            }
        if (text == null) return;
        var clamped = AnnotationGeometry.ClampTextPosition(state, text, position);
        if (clamped == text.Position) return;
        PushState(state.ReplaceAnnotation(text, text.WithPosition(clamped)));
    }

    /// <summary>Bakes the selected text into the pixels, so it stops being an editable object.</summary>
    public bool FlattenActiveText()
    {
        var state = State;
        if (state == null || _viewing) return false;
        if (ActiveTextIn(state) is not { } text) return false;
        var baked = state.Base.Copy(SKColorType.Rgba8888) ?? state.Base.Copy();
        if (baked == null) return false;
        using (var canvas = new SKCanvas(baked)) AnnotationPainter.Draw(canvas, text, state.Base);
        var remaining = new List<Annotation>(state.Annotations.Count);
        var removed = false;
        foreach (var annotation in state.Annotations)
        {
            if (!removed && annotation == (Annotation)text)
            {
                removed = true;
                continue;
            }
            remaining.Add(annotation);
        }
        if (!removed)
        {
            baked.Dispose();
            return false;
        }
        _activeTextId = null;
        try
        {
            PushState(new PaintState(baked, remaining));
        }
        catch
        {
            baked.Dispose();
            throw;
        }
        AppLog.Info("PIC: baked the selected text into the picture");
        return true;
    }

    private void PickActiveTextColor()
    {
        if (ActiveText is not { } text) return;
        Tooltips.Hide();
        var color = text.Color;
        var picked = ColorPickerDialog.Pick(FindForm(), System.Drawing.Color.FromArgb(255, color.Red, color.Green, color.Blue));
        if (picked is { } chosen)
            SetActiveTextColor(new SKColor(chosen.R, chosen.G, chosen.B));
    }

    internal List<MenuItem> BuildTextContextMenu(TextAnnotation text)
    {
        MenuItem Item(string label, string icon, Action action, bool enabled = true) => new()
        {
            Label = Loc.T(label),
            Icon = MenuIcon.FromName(icon),
            Action = action,
            Disabled = !enabled,
        };
        var colors = new List<MenuItem>();
        for (var i = 0; i < Palette.Length; i++)
        {
            var swatch = Palette[i];
            colors.Add(new MenuItem
            {
                Label = Loc.T("Color: " + PaletteNames[i]),
                Icon = MenuIcon.Swatch(System.Drawing.Color.FromArgb(255, swatch.Red, swatch.Green, swatch.Blue)),
                Radio = true,
                Checked = text.Color.Alpha == 255 && text.Color.Red == swatch.Red &&
                          text.Color.Green == swatch.Green && text.Color.Blue == swatch.Blue,
                Action = () => SetActiveTextColor(swatch),
            });
        }
        colors.Add(new MenuItem { Separator = true });
        colors.Add(Item("More colors...", "palette", PickActiveTextColor));
        return new List<MenuItem>
        {
            Item("Edit text...", "type", EditActiveText),
            new()
            {
                Label = Loc.T("Text color"),
                Icon = MenuIcon.FromName("palette"),
                Submenu = colors,
            },
            Item("Bake into picture", "check", () => FlattenActiveText()),
            new() { Separator = true },
            Item("Delete text", "trash", DeleteActiveText),
        };
    }

    public void ShowTextContextMenu(TextAnnotation text, Point screenPoint)
    {
        Tooltips.Hide();
        var owner = FindForm();
        if (owner == null) return;
        MenuPopup.ShowMenu(owner, BuildTextContextMenu(text), new Rectangle(screenPoint.X, screenPoint.Y, 0, 0),
            theme: ModuleTheme.Ui(ModuleKind.Pic));
    }
}
