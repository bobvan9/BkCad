// Ported from reference/everything/src/parametric/src/app/pm.ts (AGPL-3.0-only).
// PropertyManager panel base and the pick-aware SelectionBox in its rows.

using BkCad.Editor;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal abstract class PropertyPanel
{
    public abstract string Title { get; }
    public string Icon { get; set; } = "settings";
    internal ThreeDPmControl? Host { get; set; }
    public SelectionBox? ActiveBox { get; private set; }
    public Action? OnFilterChange;
    public List<SelectionBox> Boxes { get; private set; } = new();
    public bool Confirm { get; set; } = true;
    public string HelpText { get; set; } = "";
    public string CloseLabel { get; set; } = Loc.IsZh ? "关闭" : "Close";
    public Action? OnCloseClick;
    internal PmMsgNode? MsgNode;

    public abstract List<PmNode> Render();
    public abstract bool Ok();
    public virtual void Cancel() { }
    public virtual bool Edited => false;
    public virtual PickFilter Filter() => ActiveBox?.Filter ?? new PickFilter();
    public virtual bool OnPick(SelItem item, bool additive) => ActiveBox != null && ActiveBox.Toggle(item, additive);
    public virtual void OnBuild(BuildResult res) { }
    public virtual void Dispose() { }
    internal virtual void Rebind(ThreeDWorkspace workspace) { }
    internal virtual void ReleaseOverlay() { }

    internal virtual List<PmNode> Mount()
    {
        var previous = ActiveBox;
        var index = previous != null ? Boxes.IndexOf(previous) : -1;
        Boxes = new();
        var msg = new PmMsgNode();
        MsgNode = msg;
        var body = Render();
        if (previous == null || !Boxes.Contains(previous))
        {
            SelectionBox? next = null;
            if (previous != null)
            {
                next = Boxes.FirstOrDefault(b => b.Label == previous.Label);
                if (next == null && index >= 0 && index < Boxes.Count) next = Boxes[index];
            }
            ActiveBox = next ?? Boxes.FirstOrDefault();
        }
        foreach (var b in Boxes) b.SetActive(b == ActiveBox);
        var roots = new List<PmNode> { msg };
        roots.AddRange(body);
        return roots;
    }

    public void SetMessage(string? kind, string text = "")
    {
        MsgNode?.Set(kind ?? "", text);
        Host?.Relayout();
    }

    public bool CheckFields()
    {
        var bad = Host?.FirstInvalidNumber();
        if (bad == null) return true;
        var err = ThreeDText.Error(bad.TitleError.Length > 0 ? bad.TitleError : Loc.T("not a valid value"));
        SetMessage("error", Loc.IsZh ? $"{Loc.T(bad.Label)}：{err}" : $"{bad.Label}: {err}");
        Host?.FocusNode(bad);
        return false;
    }

    internal void Activate(SelectionBox box)
    {
        var changed = box != ActiveBox;
        ActiveBox = box;
        foreach (var b in Boxes) b.SetActive(b == ActiveBox);
        Host?.Invalidate();
        if (changed) OnFilterChange?.Invoke();
    }
}

internal static class PanelKit
{
    public static PmSectionNode Sec(string title, IEnumerable<PmNode?> children, bool collapsed = false, bool hasCheck = false, bool isChecked = false, Action<bool>? onCheck = null, string? icon = null) =>
        new(title, children, collapsed, hasCheck, isChecked, onCheck, icon);

    public static PmCheckNode Check(string label, bool isChecked, Action<bool> onChange) => new(label, isChecked, onChange);
}

internal sealed class SelBoxItem
{
    public SelItem? Item { get; set; }
    public Func<List<SelItem>>? Highlights { get; set; }
    public object? Data { get; set; }
    public string Label { get; set; } = "";
}

internal sealed class SelectionBox
{
    private readonly PropertyPanel panel;
    private readonly Func<SelItem, SelBoxItem?> convert;
    private readonly Action<List<SelBoxItem>> onChange;
    private readonly bool single;
    public string Label { get; }
    public PickFilter Filter { get; }
    public string Placeholder { get; }
    public string? IconName { get; }
    public List<SelBoxItem> Items { get; private set; } = new();
    public bool Active { get; private set; }
    internal PmSelBoxNode Node { get; }

    public SelectionBox(PropertyPanel panel, string label, PickFilter filter, Func<SelItem, SelBoxItem?> convert,
        Action<List<SelBoxItem>> onChange, bool single = false, string? placeholder = null, string? icon = null)
    {
        this.panel = panel;
        this.convert = convert;
        this.onChange = onChange;
        this.single = single;
        Placeholder = Loc.T(placeholder ?? "Select in the graphics area");
        IconName = icon;
        Label = Loc.T(label);
        Filter = filter;
        Node = new PmSelBoxNode(this);
        panel.Boxes.Add(this);
        Draw();
    }

    public void SetItems(List<SelBoxItem> items, bool notify = false)
    {
        Items = items;
        Draw();
        if (notify) onChange(new List<SelBoxItem>(Items));
    }

    public void SetActive(bool active)
    {
        Active = active;
        Node.SetActive(active);
    }

    public void Draw() => Node.Redraw();

    public void Activate() => panel.Activate(this);

    public bool Toggle(SelItem it, bool additive)
    {
        var conv = convert(it);
        if (conv == null) return false;
        var key = Named(conv.Item);
        var idx = key != null
            ? Items.FindIndex(x => Named(x.Item) == key)
            : Items.FindIndex(x => x.Label == conv.Label);
        if (idx >= 0) Items.RemoveAt(idx);
        else if (single) Items = new List<SelBoxItem> { conv };
        else Items.Add(conv);
        _ = additive;
        Draw();
        onChange(new List<SelBoxItem>(Items));
        return true;
    }

    private static string? Named(SelItem? x) =>
        x != null && (x.Kind == SelKinds.Face || x.Kind == SelKinds.Edge) ? x.Kind + ":" + x.Name : null;

    internal void RemoveAt(int i)
    {
        if (i < 0 || i >= Items.Count) return;
        Items.RemoveAt(i);
        Draw();
        onChange(new List<SelBoxItem>(Items));
    }

    internal bool PopLast()
    {
        if (Items.Count == 0) return false;
        RemoveAt(Items.Count - 1);
        return true;
    }
}
