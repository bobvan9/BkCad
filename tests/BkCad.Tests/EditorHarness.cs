// Headless editor driver for the command tests, ported from the reference
// tests/commands*.test.js setup: a drawing with a spatial index, a 1000x800
// camera at scale 4, recording renderer/ui/overlay stubs, and helpers that
// type at the command line and answer prompts by picking world points.

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using BkCad.Rendering;

namespace BkCad.Tests;

public class EditorHarness
{
    public Drawing Drawing { get; } = new();
    public SpatialIndex Index { get; }
    public Camera Camera { get; } = new();
    public HarnessUi Ui { get; } = new();
    public HarnessRenderer Renderer { get; } = new();
    public HarnessOverlay Overlay { get; } = new();
    public HarnessApp App { get; }
    public BkCad.Editor.Editor Editor { get; }
    public List<(string Kind, string Text)> Logs => Ui.Logs;

    public EditorHarness()
    {
        Index = new SpatialIndex(Drawing);
        Drawing.On(Index.ApplyChange);
        Camera.SetSize(1000, 800);
        Camera.SetState(0, 0, 4);
        Editor = new BkCad.Editor.Editor(Renderer, Camera, Overlay, Ui, CommandRegistry.BuildRegistry());
        App = new HarnessApp { Drawing = Drawing };
        Editor.App = App;
        Editor.Attach(new EditorDoc { Drawing = Drawing, Index = Index });
        // The text editor answers once, then an empty entry ends the command.
        Ui.Texts.Enqueue("Note");
    }

    /// <summary>Submit command-line inputs one by one, waiting after each (the reference type()).</summary>
    public async Task Type(params string[] inputs)
    {
        foreach (var s in inputs)
        {
            Editor.Submit(s);
            await Flush();
        }
    }

    /// <summary>Wait until the editor waits for the next request or finishes.</summary>
    public async Task Flush()
    {
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            if (!Editor.Busy || Editor.PendingKind != null) return;
            await Task.Delay(1);
        }
        throw new TimeoutException("The editor did not settle");
    }

    /// <summary>
    /// Wait until the named command holds the command slot, for a command started without
    /// awaiting it. Flush cannot serve here: it returns while the previous command still waits
    /// for input, and an unrequested takeover leaves the slot empty until the new command claims
    /// it, so the assertions would read whichever half of the handoff happened to land first.
    /// </summary>
    public async Task WaitActive(string name)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            if (string.Equals(Editor.Active?.Def.Name, name, StringComparison.OrdinalIgnoreCase)) return;
            await Task.Delay(1);
        }
        throw new TimeoutException($"The editor never entered {name} (still {Editor.Active?.Def.Name ?? "idle"})");
    }

    /// <summary>Answer the pending request at a world point (the reference pick()).</summary>
    public async Task Pick(double x, double y)
    {
        var kind = Editor.PendingKind ?? throw new InvalidOperationException("No request to answer");
        if (kind == "select")
        {
            var hit = Editor.PickAt(x, y) ?? throw new InvalidOperationException($"Nothing at {x},{y}");
            Editor.AddToSelection([hit.Id]);
            return;
        }
        if (kind == "entity")
        {
            var hit = Editor.PickAt(x, y) ?? throw new InvalidOperationException($"Nothing at {x},{y}");
            Editor.ResolveEntity(hit.Id, x, y);
        }
        else Editor.ResolvePoint(x, y);
        await Flush();
    }

    /// <summary>Entities in draw order, optionally of one exact type (the reference all()).</summary>
    public List<Entity> All(System.Type? type = null) =>
        Drawing.Entities.Where(e => type == null || e.GetType() == type).ToList();

    /// <summary>Add an object the way the reference add() helper does (default properties).</summary>
    public Entity Add(Entity e) => Drawing.Transaction("Add", () => Drawing.Add(e));

    /// <summary>Change header fields in one undo step (the reference setHeader).</summary>
    public void SetHeader(Action<Header> mutate) => Drawing.Transaction("Units", () => Drawing.UpdateHeader(mutate));

    /// <summary>Set or update one layer in one undo step.</summary>
    public void SetLayer(string name, Action<Layer>? mutate = null) =>
        Drawing.Transaction("Layer", () =>
        {
            var l = Drawing.Layers.TryGetValue(name, out var existing) ? existing.Clone() : Layer.Default(name);
            l.Name = name;
            mutate?.Invoke(l);
            Drawing.SetTable(TableKind.Layers, name, l);
        });
}

public class HarnessRenderer : EditorRenderer
{
    /// <summary>Preview length per SetPreview call (the reference's setPreview stub).</summary>
    public List<int> Previews { get; } = new();
    /// <summary>Every SetPreview call with its entities and matrix.</summary>
    public List<(IReadOnlyList<Entity>? Entities, Matrix2D? Matrix)> PreviewCalls { get; } = new();

    public override void SetPreview(IReadOnlyList<Entity>? entities, Matrix2D? matrix = null)
    {
        Previews.Add(entities?.Count ?? 0);
        PreviewCalls.Add((entities, matrix));
    }
}

public sealed class HarnessOverlay : IOverlayPainter
{
    public OverlayState? State;
    public Action<OverlayState>? OnDraw;

    public void Draw(OverlayState state)
    {
        State = state;
        OnDraw?.Invoke(state);
    }
}

public sealed class HarnessUi : EditorUi
{
    public List<(string Kind, string Text)> Logs { get; } = new();
    public List<string?> Prompts { get; } = new();
    public Queue<string> Texts { get; } = new();
    /// <summary>Hatch panel snapshots (pattern, scale, angle), null when hidden.</summary>
    public List<(string Pattern, double Scale, double Angle)?> HatchPanels { get; } = new();
    /// <summary>Command names reported to the chrome, null when a command ends.</summary>
    public List<string?> CommandChanges { get; } = new();
    /// <summary>Ids the shell was asked to open the object editor for.</summary>
    public List<int> Edited { get; } = new();
    /// <summary>Context menu requests: canvas x/y and the items (null when the app builds its own).</summary>
    public List<(double X, double Y, IReadOnlyList<MenuEntry>? Items)> Menus { get; } = new();
    /// <summary>Drives the in-place text box; unset, the Texts queue answers at once.</summary>
    public Func<TextEditOptions, Task<string?>>? OnEditText { get; set; }
    /// <summary>Whether the open text box can be finished from outside (its Done button).</summary>
    public bool CanFinishText { get; set; }
    public int FinishCalls { get; private set; }
    /// <summary>Floating UI insets reported to the extents fit.</summary>
    public (double Left, double Top, double Right, double Bottom)? Insets { get; set; }

    public override void Prompt(string? text, IReadOnlyList<PromptOption>? options = null, string? defaultLabel = null) =>
        Prompts.Add(text);

    public override void Log(string text, string kind = "info") => Logs.Add((kind, text));

    public override string Input() => "";

    public override Task<string?> EditText(TextEditOptions opts) =>
        OnEditText != null
            ? OnEditText(opts)
            : Task.FromResult<string?>(Texts.Count > 0 ? Texts.Dequeue() : null);

    public override void ShowHatchPanel(HatchSettings? settings, Action? refreshPreview) =>
        HatchPanels.Add(settings == null ? null : (settings.Pattern, settings.Scale, settings.Angle));

    public override void CommandChanged(CommandDef? def) => CommandChanges.Add(def?.Name);

    public override void EditEntity(int id) => Edited.Add(id);

    public override void ContextMenu(double x, double y, IReadOnlyList<MenuEntry>? items) =>
        Menus.Add((x, y, items));

    public override bool FinishTextEditor()
    {
        if (!CanFinishText) return false;
        FinishCalls++;
        return true;
    }

    public override (double Left, double Top, double Right, double Bottom)? ViewInsets() => Insets;
}

public sealed class HarnessApp : EditorApp
{
    public required Drawing Drawing;

    public override void Undo() => Drawing.Undo();
    public override void Redo() => Drawing.Redo();
}
