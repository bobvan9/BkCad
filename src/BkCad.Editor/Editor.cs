// Ported from reference/everything/src/cad/src/editor/editor.js (AGPL-3.0-only).
//
// Interactive editor: turns pointer, touch and keyboard input into precise
// points, selections and command prompts.
//
// Commands are async functions that ask for input:
//
//   var p = await ed.GetPoint("Start point");
//   var q = await ed.GetPoint("End point", new AskOpts { Base = p.Point, Preview = ... });
//
// A request answers with a point / number / keyword / text, null when the
// user presses Enter with nothing typed, or an option when a keyword is
// chosen. Escape rejects with CancelError, which the command runner swallows.

using System.Globalization;
using BkCad.Core;
using BkCad.Geometry;
using BkCad.Rendering;

namespace BkCad.Editor;

/// <summary>Thrown when a prompt is cancelled (Escape); commands let it unwind.</summary>
public sealed class CancelError : Exception
{
    public CancelError() : base("Cancelled")
    {
    }
}

/// <summary>One running command.</summary>
public sealed class ActiveCommand
{
    public required CommandDef Def;
    public object Token = new();
    public TaskCompletionSource? Done;
}

public sealed class Editor
{
    private const double DragPx = 5;
    // Two presses this close in time (and within DragPx) are a double click.
    private const long DoubleClickMs = 500;
    private const double TouchHitPx = 14;
    private const int AcquireMs = 450;
    /// <summary>One mouse wheel step in Chrome and Firefox on macOS, in px (see Wheel).</summary>
    private const double MacWheelStep = 4.000244140625;

    /// <summary>Typed snap override keywords.</summary>
    private static readonly Dictionary<string, string> SnapKeywords = new()
    {
        ["END"] = "end", ["MID"] = "mid", ["CEN"] = "cen", ["GCE"] = "gcen", ["NOD"] = "node",
        ["QUA"] = "quad", ["INT"] = "int", ["EXT"] = "ext", ["INS"] = "ins", ["PER"] = "per",
        ["TAN"] = "tan", ["NEA"] = "nea",
    };

    private sealed class Request
    {
        public required string Kind;
        public required string Prompt;
        public required AskOpts Opts;
        public required List<PromptOption> Options;
        public TaskCompletionSource<Answer?> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class TransparentSlot
    {
        public Request? Request;
        public string? SnapOverride;
        public double? AngleLock;
    }

    private sealed class TrackingLine
    {
        public Pt P;
        public double Ux, Uy, Off;
        public bool Ext, Polar;
    }

    private sealed class PolarBest
    {
        public double X, Y;
        public Pt P;
        public double Ux, Uy, Angle, Dist;
    }

    public EditorRenderer Renderer;
    public Camera Camera;
    public IOverlayPainter Overlay;
    public EditorUi Ui;
    public Dictionary<string, CommandDef> Commands;
    public EditorSettings Settings;
    /// <summary>Values commands remember between runs (ed.plineWidth, ed.lastRadius, ...).</summary>
    public EditorCommandState CmdState = new();
    public bool PanTool;

    public EditorDoc? Doc;
    public EditorApp? App;
    private Request? _request;
    public ActiveCommand? Active;
    public string? LastCommand;
    public Pt? LastPoint;
    public Pt? LastLineEnd;
    public CursorState Cursor = new();
    public SnapHit? Snap;
    public List<TrackSeg> Tracks = new();
    public List<AcquiredPoint> Acquired = new();
    private string? _acqKey;
    private CancellationTokenSource? _acqTimer;
    public double? AngleLock;
    public WindowBox? Window;
    public int? HoverId;
    public int HoverGrip = -1;
    public Dictionary<int, PointerState> Pointers = new();
    public GestureState? Gesture;
    public PanState? Panning;
    public List<Grip> Grips = new();
    public string? TrackLabel;
    public bool ShiftDown;
    public string? LastPointerType;
    public Grip? HotGrip;
    public string SelMode = "add";
    public string? SnapOverride;
    private GripPress? _gripPress;
    private bool _overlayScheduled;
    private bool _hoverScheduled;
    private double _hoverX, _hoverY;
    private readonly List<TransparentSlot> _parked = new();
    private bool _disposed;
    private static readonly HashSet<int> EmptyIds = new();

    public Editor(EditorRenderer renderer, Camera camera, IOverlayPainter overlay, EditorUi ui,
        Dictionary<string, CommandDef>? commands = null, EditorSettings? settings = null)
    {
        Renderer = renderer;
        Camera = camera;
        Overlay = overlay;
        Ui = ui;
        Commands = commands ?? new Dictionary<string, CommandDef>();
        Settings = settings ?? new EditorSettings();
    }

    private static long Now() => Environment.TickCount64;

    /// <summary>JavaScript Math.round: halves go toward +infinity.</summary>
    private static double JsRound(double v) => Math.Floor(v + 0.5);

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    // Document ------------------------------------------------------------

    public Drawing? Drawing => Doc?.Drawing;
    public Header Header => Doc!.Drawing.Header;

    public IReadOnlySet<int> Selection => Doc?.Selection ?? EmptyIds;

    /// <summary>The last selection made in a command ("Previous"); ids belong to its drawing.</summary>
    public HashSet<int> PreviousSelection
    {
        get => Doc?.PreviousSelection ?? new HashSet<int>();
        set { if (Doc != null) Doc.PreviousSelection = value; }
    }

    /// <summary>The last linear or aligned dimension drawn (DIMCONTINUE, DIMBASELINE) in this drawing.</summary>
    public DimensionEntity? LastDim
    {
        get => Doc?.LastDim;
        set { if (Doc != null) Doc.LastDim = value; }
    }

    public bool Busy => Active != null;

    public void Attach(EditorDoc doc)
    {
        if (Active != null) CancelAll();
        StashLastPoints();
        // The last point (for @ input and continuing a line) belongs to its drawing.
        LastPoint = doc.LastPoint;
        LastLineEnd = doc.LastLineEnd;
        Doc = doc;
        Acquired.Clear();
        _acqKey = null;
        Renderer.SetSelection(doc.Selection);
        RefreshGrips();
        DrawOverlay();
    }

    private void StashLastPoints()
    {
        if (Doc == null) return;
        Doc.LastPoint = LastPoint;
        Doc.LastLineEnd = LastLineEnd;
    }

    /// <summary>New entity with the current layer/color/linetype/lineweight.</summary>
    public T Make<T>() where T : Entity, new() => (T)Header.ApplyCurrentProps(new T());

    /// <summary>Give e the current layer/color/linetype/lineweight (the reference ed.make(type, fields)).</summary>
    public T Make<T>(T e) where T : Entity => (T)Header.ApplyCurrentProps(e);

    /// <summary>Run fn as one undoable step (tagged with the running command for grouping).</summary>
    public void Commit(string label, Action fn)
    {
        Commit<object?>(label, () =>
        {
            fn();
            return null;
        });
    }

    public T Commit<T>(string label, Func<T> fn)
    {
        var d = Drawing;
        if (d == null) return fn();
        var prev = d.StepTag;
        d.StepTag = Active?.Token;
        try
        {
            return d.Transaction(label, fn);
        }
        finally
        {
            d.StepTag = prev;
        }
    }

    // Commands ------------------------------------------------------------

    private static bool IsNamePrefix(char ch) => ch is '_' or '.' or '\'' or '-';

    /// <summary>Look a command up by name or alias.</summary>
    public CommandDef? Find(string name)
    {
        var s = (name ?? "").Trim().ToUpperInvariant();
        var start = 0;
        while (start < s.Length && IsNamePrefix(s[start])) start++;
        s = s[start..];
        return Commands.GetValueOrDefault(s);
    }

    /// <summary>Start a command by name (cancels any running command).</summary>
    public async Task RunAsync(string name, object? args = null)
    {
        var def = Find(name);
        if (def == null)
        {
            Ui.Log(Loc.F("Unknown command \"{0}\". Type a command name or press F1 for help.", name), "error");
            return;
        }
        await RunAsync(def, args);
    }

    public async Task RunAsync(CommandDef def, object? args = null)
    {
        if (def.NeedsDoc && Doc == null)
        {
            Ui.Log(Loc.F("{0}: open or create a drawing first.", Loc.T(def.Label ?? def.Name)), "muted");
            return;
        }
        // File and panel commands never hold the command slot (a file picker
        // may never settle) or group undo steps, and they leave a running
        // command alone (switching drawings cancels it separately).
        if (def.Immediate)
        {
            try
            {
                await def.Run(this, args);
            }
            catch (CancelError)
            {
                // Swallowed like the command runner.
            }
            catch (Exception err)
            {
                Diagnostics.Report($"Command {def.Name} failed", err);
                Ui.Log(Loc.F("{0}: {1}", Loc.T(def.Label ?? def.Name), err.Message), "error");
            }
            return;
        }
        if (def.Transparent && Active != null)
        {
            await TransparentAsync(def, args);
            return;
        }
        if (Active != null) await StopActiveAsync();
        // A selection window begun while idle is not part of the command.
        Window = null;
        var token = new object();
        var active = new ActiveCommand { Def = def, Token = token };
        Active = active;
        if (!def.NoRepeat) LastCommand = def.Name;
        var drawing = Doc?.Drawing;
        var mark = drawing?.UndoCount ?? 0;
        var shifted = drawing?.Shifted ?? 0;
        Ui.Log(def.Label ?? def.Name, "command");
        Ui.CommandChanged(def);
        active.Done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await def.Run(this, args);
        }
        catch (CancelError)
        {
            Ui.Log("Cancelled", "muted");
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Command {def.Name} failed", err);
            Ui.Log(Loc.F("{0}: {1}", Loc.T(def.Label ?? def.Name), err.Message), "error");
        }
        finally
        {
            if (Active == active)
            {
                drawing?.GroupSince(Math.Max(0, mark - ((drawing?.Shifted ?? 0) - shifted)), token, def.Label ?? def.Name);
                Active = null;
                ResetCommandState();
                Ui.Prompt(null);
                Ui.CommandChanged(null);
                RefreshGrips();
                DrawOverlay();
            }
            active.Done.TrySetResult();
        }
    }

    /// <summary>Cancel the running command and wait (briefly) for it to unwind.</summary>
    private async Task StopActiveAsync()
    {
        var prev = Active;
        CancelAll();
        if (prev?.Done != null) await Task.WhenAny(prev.Done.Task, Task.Delay(100));
        // A command that did not unwind in time is abandoned; clean up after it.
        if (Active == prev)
        {
            Active = null;
            ResetCommandState();
        }
    }

    /// <summary>Clear everything a command may have left on screen.</summary>
    private void ResetCommandState()
    {
        EndRequest();
        Window = null;
        HotGrip = null;
        Renderer.SetPreview(null);
        Renderer.SetDragMatrix(null);
        Renderer.SetHidden(null);
        AngleLock = null;
        SelMode = "add";
        ClearAcquireTimer();
        Acquired.Clear();
        _acqKey = null;
    }

    /// <summary>
    /// Run a view command (zoom, pan) in the middle of another command: the
    /// outer prompt is parked and restored afterwards instead of cancelled.
    /// </summary>
    private async Task TransparentAsync(CommandDef def, object? args)
    {
        // A typed snap override or <angle lock waits for the outer prompt's point.
        var slot = new TransparentSlot { Request = _request, SnapOverride = SnapOverride, AngleLock = AngleLock };
        _parked.Add(slot);
        _request = null;
        SnapOverride = null;
        AngleLock = null;
        try
        {
            await def.Run(this, args);
        }
        catch (CancelError)
        {
            // Cancelled; nothing else to unwind.
        }
        catch (Exception err)
        {
            Diagnostics.Report($"Command {def.Name} failed", err);
        }
        finally
        {
            Window = null;
            var i = _parked.IndexOf(slot);
            // Still parked: the outer command resumes. Otherwise CancelAll() has
            // already rejected it and the inner prompt.
            if (i >= 0)
            {
                _parked.RemoveAt(i);
                if (_request != null && _request != slot.Request)
                {
                    var r = _request;
                    _request = null;
                    r.Tcs.TrySetException(new CancelError());
                }
                _request = slot.Request;
                if (_request != null)
                {
                    SnapOverride = slot.SnapOverride;
                    AngleLock = slot.AngleLock;
                    Ui.Prompt(_request.Prompt, _request.Options, _request.Opts.DefaultLabel);
                }
            }
            UpdateCursor(Cursor.Sx, Cursor.Sy);
        }
    }

    /// <summary>Cancel the current prompt and any prompts parked by transparent commands.</summary>
    public bool CancelAll()
    {
        var parked = _parked.ToList();
        _parked.Clear();
        var r = Cancel();
        foreach (var p in parked) p.Request?.Tcs.TrySetException(new CancelError());
        return r || parked.Count > 0;
    }

    /// <summary>Stop using the current document (for example when every drawing is closed).</summary>
    public void Detach()
    {
        if (_request != null || _parked.Count > 0) CancelAll();
        var wasActive = Active != null;
        Active = null;
        ResetCommandState();
        Ui.Prompt(null);
        if (wasActive) Ui.CommandChanged(null);
        StashLastPoints();
        LastPoint = LastLineEnd = null;
        Doc = null;
        Grips = new List<Grip>();
        Acquired.Clear();
    }

    /// <summary>Cancel the running command (or clear the selection when idle).</summary>
    public bool Cancel()
    {
        if (_request != null)
        {
            var r = _request;
            _request = null;
            Window = null;
            r.Tcs.TrySetException(new CancelError());
            return true;
        }
        if (Active != null)
        {
            // The command is busy with something other than a prompt (a dialog,
            // the clipboard); it finishes on its own.
            return true;
        }
        if (Window != null)
        {
            Window = null;
            DrawOverlay();
            return true;
        }
        if (Doc != null && Selection.Count > 0)
        {
            ClearSelection();
            return true;
        }
        return false;
    }

    // Requests ------------------------------------------------------------

    private Task<Answer?> Ask(string kind, string prompt, AskOpts? opts = null)
    {
        opts ??= new AskOpts();
        if (_request != null)
        {
            var prev = _request;
            _request = null;
            prev.Tcs.TrySetException(new CancelError());
        }
        var req = new Request { Kind = kind, Prompt = prompt, Opts = opts, Options = opts.Options ?? new List<PromptOption>() };
        _request = req;
        AngleLock = null;
        Ui.Prompt(prompt, req.Options, opts.DefaultLabel);
        UpdateCursor(Cursor.Sx, Cursor.Sy, true);
        return req.Tcs.Task;
    }

    private void EndRequest()
    {
        _request = null;
        SnapOverride = null;
        Snap = null;
        Tracks = new List<TrackSeg>();
        Renderer.SetPreview(null);
    }

    private void Resolve(Answer? value)
    {
        var r = _request;
        if (r == null) return;
        EndRequest();
        r.Tcs.TrySetResult(value);
    }

    // Test hooks: the reference tests read ed.request and call ed._pick and
    // ed._resolve directly (tests/commands*.test.js).

    internal string? PendingKind => _request?.Kind;

    internal string? PendingPrompt => _request?.Prompt;

    internal PickResult? PickAt(double x, double y) => HitPick(x, y);

    internal void ResolvePoint(double x, double y) => Resolve(Answer.FromPoint(x, y));

    internal void ResolveEntity(int id, double x, double y) =>
        Resolve(new Answer { Entity = new EntityRef(id, Drawing!.Get(id)!, x, y) });

    internal void StartGripEditAt(int index) => StartGripEdit(index, null);

    internal void PressAt(bool shift = false) => Press(new PointerInfo { ShiftKey = shift }, null!);

    internal void SelectPressAt(double sx, double sy, bool shift = false) =>
        SelectPress(sx, sy, shift, null);

    internal Task StopActiveForTest() => StopActiveAsync();

    internal IReadOnlyList<Entity>? PreviewAt(double x, double y) =>
        _request?.Opts.Preview?.Invoke(new Pt(x, y));

    /// <summary>Ask for a point. Returns a Point / Option, or null (Enter).</summary>
    public Task<Answer?> GetPoint(string prompt, AskOpts? opts = null) => Ask("point", prompt, opts);

    /// <summary>
    /// Ask for a distance: typed value, or a pick from base (or two picks).
    /// opts.Factor shows the default as a plain number (a scale factor, not a length).
    /// </summary>
    public async Task<Answer?> GetDistance(string prompt, AskOpts? opts = null)
    {
        opts ??= new AskOpts();
        var def = opts.Default;
        var plain = opts.Factor && def is { } dv && double.IsFinite(dv);
        var shown = def is { } d0
            ? plain ? d0.ToString("G10", CultureInfo.InvariantCulture) : Units.FormatLinear(d0, Header)
            : null;
        var label = def != null ? Loc.F("{0} <{1}>", Loc.T(prompt), shown) : Loc.T(prompt);
        var r = await Ask("distance", label, opts);
        if (r == null) return def is { } d ? Answer.FromNumber(d) : null;
        if (r.Num != null || r.Option != null) return r;
        if (opts.Base is { } b) return Answer.FromNumber(Hypot(r.Point!.Value.X - b.X, r.Point!.Value.Y - b.Y));
        var second = opts.Clone();
        second.Base = r.Point;
        var q = await Ask("distance", "Second point", second);
        if (q == null) return def is { } d2 ? Answer.FromNumber(d2) : null;
        if (q.Num != null || q.Option != null) return q;
        return Answer.FromNumber(Hypot(q.Point!.Value.X - r.Point!.Value.X, q.Point!.Value.Y - r.Point!.Value.Y));
    }

    /// <summary>Ask for an angle in radians: typed (degrees by default) or picked from base.</summary>
    public async Task<Answer?> GetAngle(string prompt, AskOpts? opts = null)
    {
        opts ??= new AskOpts();
        var def = opts.Default;
        var label = def != null ? Loc.F("{0} <{1}>", Loc.T(prompt), Units.FormatAngle(def.Value, Header)) : Loc.T(prompt);
        var r = await Ask("angle", label, opts);
        if (r == null) return def is { } d ? Answer.FromNumber(d) : null;
        if (r.Num != null || r.Option != null) return r;
        if (opts.Base is { } b) return Answer.FromNumber(Math.Atan2(r.Point!.Value.Y - b.Y, r.Point!.Value.X - b.X));
        var second = opts.Clone();
        second.Base = r.Point;
        var q = await Ask("angle", "Second point", second);
        if (q == null) return def is { } d2 ? Answer.FromNumber(d2) : null;
        if (q.Num != null || q.Option != null) return q;
        return Answer.FromNumber(Math.Atan2(q.Point!.Value.Y - r.Point!.Value.Y, q.Point!.Value.X - r.Point!.Value.X));
    }

    /// <summary>Ask for a keyword; returns its value or the default on Enter.</summary>
    public async Task<string?> GetKeyword(string prompt, List<PromptOption> options, string? def = null)
    {
        var r = await Ask("keyword", prompt, new AskOpts { Options = options, DefaultLabel = def });
        if (r == null) return def;
        return r.Option;
    }

    /// <summary>Ask for a number.</summary>
    public async Task<Answer?> GetNumber(string prompt, AskOpts? opts = null)
    {
        opts ??= new AskOpts();
        var def = opts.Default;
        var label = def != null ? Loc.F("{0} <{1}>", Loc.T(prompt), def.Value.ToString("G15", CultureInfo.InvariantCulture)) : Loc.T(prompt);
        for (;;)
        {
            var r = await Ask("number", label, opts);
            if (r == null) return def is { } d ? Answer.FromNumber(d) : null;
            if (r.Option != null) return r;
            if (r.Num is { } v && double.IsFinite(v) && (opts.Min == null || v >= opts.Min) && (opts.Max == null || v <= opts.Max))
                return r;
            var range = "";
            if (opts.Min != null && opts.Max != null) range = Loc.F(" from {0} to {1}", opts.Min, opts.Max);
            else if (opts.Min != null) range = Loc.F(" of at least {0}", opts.Min);
            else if (opts.Max != null) range = Loc.F(" of at most {0}", opts.Max);
            Ui.Log(Loc.F("Enter a number{0}.", range), "error");
        }
    }

    /// <summary>Ask for a line of text.</summary>
    public async Task<string> GetString(string prompt, AskOpts? opts = null)
    {
        var r = await Ask("string", prompt, opts);
        if (r == null) return opts?.DefaultText ?? "";
        return r.Text ?? r.Option ?? "";
    }

    /// <summary>
    /// Edit text in place on the canvas (the reference ed.editText). While the
    /// box is open its request is of kind "text": Enter from the command line
    /// is ignored and Cancel (Escape) aborts the command. Null when cancelled.
    /// </summary>
    public async Task<string?> EditText(TextEditOptions opts)
    {
        var req = new Request
        {
            Kind = "text",
            Prompt = opts.Multiline ? "Type the text. Press Ctrl+Enter to finish." : "Type the text. Press Enter to finish.",
            Opts = new AskOpts(),
            Options = new List<PromptOption>(),
        };
        _request = req;
        Ui.Prompt(req.Prompt, req.Options, null);
        var box = Ui.EditText(opts);
        // A shell whose box settles at once must not hold the command up for a frame.
        if (box.IsCompleted)
        {
            _request = null;
            return box.Status == TaskStatus.RanToCompletion ? box.Result : null;
        }
        _ = box.ContinueWith(t =>
        {
            var value = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
            if (value == null) req.Tcs.TrySetException(new CancelError());
            else req.Tcs.TrySetResult(Answer.FromText(value));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            var ans = await req.Tcs.Task;
            return ans?.Text;
        }
        finally
        {
            if (_request == req) _request = null;
        }
    }

    /// <summary>Pick one object.</summary>
    public Task<Answer?> GetEntity(string prompt, AskOpts? opts = null) => Ask("entity", prompt, opts);

    /// <summary>Raw request (the reference ed._ask): no default or second-point handling.</summary>
    public Task<Answer?> AskValue(string kind, string prompt, AskOpts? opts = null) => Ask(kind, prompt, opts);

    /// <summary>
    /// Select objects. Uses the current selection when there is one (unless
    /// opts.Fresh), otherwise lets the user build a selection and press Enter.
    /// Returns an array of ids (possibly empty).
    /// </summary>
    public async Task<List<int>> GetSelection(string prompt = "Select objects", AskOpts? opts = null)
    {
        opts ??= new AskOpts();
        if (!opts.Fresh && Selection.Count > 0)
        {
            var drawing = Drawing;
            var ids = Selection.Where(id => Editable(id) && (opts.Filter == null || (drawing!.Get(id) is { } e && opts.Filter(e)))).ToList();
            if (ids.Count > 0)
            {
                PreviousSelection = new HashSet<int>(ids);
                return ids;
            }
            // Nothing usable was preselected (for example a locked layer): ask.
        }
        ClearSelection();
        SelMode = "add";
        var options = new List<PromptOption>
        {
            new("ALL", "All", "all"),
            new("L", "Last", "last"),
            new("P", "Previous", "previous"),
            new("R", "Remove", "remove"),
            new("A", "Add", "add"),
        };
        for (;;)
        {
            var askOpts = opts.Clone();
            askOpts.Options = options;
            var r = await Ask("select", Selection.Count > 0 ? Loc.F("{0} ({1} found)", Loc.T(prompt), Selection.Count) : Loc.T(prompt), askOpts);
            if (r == null) break;
            if (r.Option == "all") AddToSelection(AllEditable(opts.Filter));
            else if (r.Option == "last")
            {
                // The newest object (ids only increase), not the topmost in draw order.
                var last = 0;
                foreach (var e in Drawing!.Entities)
                    if (e.Id > last && Editable(e.Id))
                        last = e.Id;
                if (last != 0) AddToSelection([last]);
            }
            else if (r.Option == "previous")
                AddToSelection(PreviousSelection.Where(id => Drawing!.Entities.Contains(id)).ToList());
            else if (r.Option == "remove") SelMode = "remove";
            else if (r.Option == "add") SelMode = "add";
            if (opts.Single && Selection.Count > 0) break;
        }
        SelMode = "add";
        var result = Selection.ToList();
        if (opts.Filter != null)
        {
            var drawing = Drawing;
            result = result.Where(id => drawing!.Get(id) is { } e && opts.Filter(e)).ToList();
        }
        PreviousSelection = new HashSet<int>(result);
        return result;
    }

    /// <summary>Clear the visible selection without touching previousSelection.</summary>
    public void ClearSelection()
    {
        if (Doc == null) return;
        Doc.Selection = new HashSet<int>();
        Renderer.SetSelection(Doc.Selection);
        RefreshGrips();
        Ui.SelectionChanged();
        DrawOverlay();
    }

    public void SetSelection(IEnumerable<int> ids)
    {
        if (Doc == null) return;
        Doc.Selection = new HashSet<int>(ids);
        Renderer.SetSelection(Doc.Selection);
        RefreshGrips();
        Ui.SelectionChanged();
        DrawOverlay();
    }

    public void AddToSelection(IEnumerable<int> ids)
    {
        var s = new HashSet<int>(Selection);
        foreach (var id in ids)
        {
            if (SelMode == "remove") s.Remove(id);
            else if (Editable(id)) s.Add(id);
        }
        SetSelection(s);
    }

    /// <summary>
    /// The ids in draw order (bottom first) instead of the order they were
    /// picked or found in, so that copies stack like their originals.
    /// </summary>
    public List<int> InDrawOrder(List<int> ids)
    {
        if (ids.Count < 2) return ids;
        var set = new HashSet<int>(ids);
        var output = new List<int>();
        foreach (var e in Drawing!.Entities)
            if (set.Contains(e.Id))
                output.Add(e.Id);
        return output;
    }

    public bool Editable(int id)
    {
        var e = Drawing?.Get(id);
        return e != null && Drawing!.LayerEditable(e.Layer);
    }

    public List<int> AllEditable(Func<Entity, bool>? filter = null)
    {
        var output = new List<int>();
        var drawing = Drawing;
        if (drawing == null) return output;
        foreach (var e in drawing.Entities)
            if (drawing.LayerEditable(e.Layer) && (filter == null || filter(e)))
                output.Add(e.Id);
        return output;
    }

    // Typed input ---------------------------------------------------------

    /// <summary>Handle text submitted from the command line (Enter or Space).</summary>
    public void Submit(string text)
    {
        var t = text.Trim();
        var r = _request;
        // In-place text editing (app.editText) finishes in its own box: Enter
        // from the command line would end the command and drop the text typed.
        if (r?.Kind == "text") return;
        if (r == null)
        {
            if (t.Length == 0)
            {
                if (LastCommand != null) _ = RunAsync(LastCommand);
                return;
            }
            _ = RunAsync(t);
            return;
        }
        if (t.Length == 0)
        {
            // Enter with nothing typed.
            // With a typed <angle lock, Enter releases the lock first.
            if (r.Kind == "point" && AngleLock != null)
            {
                AngleLock = null;
                Ui.Log("Angle lock released", "muted");
                UpdateCursor(Cursor.Sx, Cursor.Sy, true);
                return;
            }
            Resolve(null);
            return;
        }
        // 'ZOOM, 'PAN, ...: a view command in the middle of this one.
        if (t[0] == '\'' && r.Kind != "string")
        {
            var def = Find(t);
            if (def?.Transparent == true) _ = RunAsync(def);
            else Ui.Log(Loc.F("{0} cannot be used inside another command.", t[1..]), "error");
            return;
        }
        // Snap overrides typed at a point prompt (END, MID, CEN, ...).
        if (SnapKeywords.TryGetValue(t.ToUpperInvariant(), out var ov)
            && r.Kind is "point" or "distance" or "angle"
            && BkCad.Editor.Input.MatchOption(t, r.Options) == null)
        {
            SetSnapOverride(ov);
            return;
        }
        var opt = BkCad.Editor.Input.MatchOption(t, r.Options);
        if (opt != null)
        {
            Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
            Resolve(Answer.FromOption(opt));
            return;
        }
        var header = Header;
        switch (r.Kind)
        {
            case "point":
            case "distance":
            case "angle":
            {
                if (r.Kind == "angle")
                {
                    var a = Units.ParseAngle(t, header);
                    if (double.IsFinite(a))
                    {
                        Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
                        Resolve(Answer.FromNumber(a));
                        return;
                    }
                }
                var last = r.Opts.Base ?? LastPoint;
                var p = BkCad.Editor.Input.ParsePointInput(t, last is { } lp ? (lp.X, lp.Y) : null, header);
                if (p is PointInput.Point pt)
                {
                    Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
                    LastPoint = new Pt(pt.X, pt.Y);
                    Resolve(Answer.FromPoint(pt.X, pt.Y));
                    return;
                }
                if (p is PointInput.Distance pd)
                {
                    if (r.Kind == "distance")
                    {
                        Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
                        Resolve(Answer.FromNumber(pd.D));
                        return;
                    }
                    if (r.Kind == "point" && r.Opts.Base is { } b)
                    {
                        // Direct distance entry along the current (tracked) direction.
                        var dir = Direction(b);
                        if (dir is { } v)
                        {
                            var q = new Pt(b.X + v.X * pd.D, b.Y + v.Y * pd.D);
                            Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
                            LastPoint = q;
                            Resolve(Answer.FromPoint(q));
                            return;
                        }
                    }
                }
                if (p is PointInput.Angle pa && r.Kind == "point" && r.Opts.Base != null)
                {
                    AngleLock = pa.A;
                    Ui.Log(Loc.F("Angle locked at {0}", Units.FormatAngle(pa.A, header)), "muted");
                    UpdateCursor(Cursor.Sx, Cursor.Sy, true);
                    return;
                }
                Ui.Log("Invalid point. Use x,y or @dx,dy or @distance<angle.", "error");
                return;
            }
            case "number":
            {
                var v = BkCad.Editor.Input.ParseNumber(t, header);
                Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
                Resolve(Answer.FromNumber(double.IsFinite(v) ? v : double.NaN));
                return;
            }
            case "string":
                Ui.Log(Loc.F("{0}: {1}", Loc.T(r.Prompt), t), "input");
                Resolve(Answer.FromText(text));
                return;
            case "keyword":
                Ui.Log(Loc.F("Choose one of: {0}", string.Join(", ", r.Options.Select(o => Loc.T(o.Label)))), "error");
                return;
            case "select":
            case "entity":
                Ui.Log("Select objects in the drawing, or press Enter to finish.", "error");
                return;
        }
    }

    /// <summary>Whether Space should act like Enter right now (not while typing text).</summary>
    public bool SpaceSubmits => !(_request != null && _request.Kind == "string" && _request.Opts.Spaces != false);

    /// <summary>Unit vector from base toward the cursor (respecting locks), or null.</summary>
    private (double X, double Y)? Direction(Pt basePoint)
    {
        if (AngleLock is { } a) return (Math.Cos(a), Math.Sin(a));
        var dx = Cursor.Fx - basePoint.X;
        var dy = Cursor.Fy - basePoint.Y;
        var l = Hypot(dx, dy);
        return l > 1e-12 ? (dx / l, dy / l) : null;
    }

    // Pointer handling -------------------------------------------------------

    public void PointerDown(PointerInfo e)
    {
        LastPointerType = e.PointerType;
        ShiftDown = e.ShiftKey;
        var sx = e.Sx;
        var sy = e.Sy;
        var p = new PointerState
        {
            Sx = sx, Sy = sy, Type = e.PointerType, Sx0 = sx, Sy0 = sy, T = Now(), Button = e.Button,
        };
        Pointers[e.PointerId] = p;
        if (e.PointerType == "touch" && Pointers.Count == 2)
        {
            StartGesture();
            return;
        }
        if (Gesture != null) return;
        if (e.Button == 1 || (e.Button == 0 && PanTool))
        {
            Panning = new PanState { Sx = sx, Sy = sy, Id = e.PointerId, Mid = e.Button == 1 };
            Ui.Panning(true);
            return;
        }
        if (e.Button == 2)
        {
            Pointers.Remove(e.PointerId);
            ContextMenuAt(sx, sy);
            return;
        }
        if (e.Button != 0) return;
        UpdateCursor(sx, sy);
        var p2 = Pointers[e.PointerId];
        if (e.PointerType == "touch")
        {
            // Touch acts on lift so the finger can fine-tune the position first.
            if (_request == null) p2.MaybePan = true;
            return;
        }
        Press(e, p2);
    }

    /// <summary>Primary press at the current cursor (mouse down or touch lift).</summary>
    private void Press(PointerInfo e, PointerState p)
    {
        var r = _request;
        var shift = e.ShiftKey;
        if (r != null)
        {
            if (r.Kind is "point" or "distance" or "angle")
            {
                if (r.Opts.Drag && p != null)
                {
                    p.DragResolve = true;
                    return;
                }
                // The second press of a double click on a grip does not place it (see DoubleClick).
                if (GripDoubleClick(Cursor.Sx, Cursor.Sy)) return;
                var pt = new Pt(Cursor.Fx, Cursor.Fy);
                LastPoint = pt;
                Resolve(Answer.FromPoint(pt));
                return;
            }
            if (r.Kind == "entity")
            {
                var hit = HitPick(Cursor.X, Cursor.Y, r.Opts.Filter);
                if (hit != null && Drawing?.Get(hit.Id) is { } ent)
                    Resolve(new Answer { Entity = new EntityRef(hit.Id, ent, Cursor.X, Cursor.Y) });
                return;
            }
            if (r.Kind == "select")
            {
                SelectPress(Cursor.Sx, Cursor.Sy, shift, p);
                return;
            }
            return;
        }
        // Idle: grips first, then objects, then a selection window. Shift
        // removes from the selection, also when the click lands on a grip.
        if (HoverGrip >= 0 && !shift)
        {
            StartGripEdit(HoverGrip, p);
            return;
        }
        SelectPress(Cursor.Sx, Cursor.Sy, shift, p);
    }

    private void SelectPress(double sx, double sy, bool shift, PointerState? p)
    {
        if (Window != null)
        {
            FinishWindow(sx, sy, shift);
            return;
        }
        var hit = HitPick(Cursor.X, Cursor.Y);
        if (hit != null)
        {
            if (shift || SelMode == "remove")
            {
                var s = new HashSet<int>(Selection);
                s.Remove(hit.Id);
                SetSelection(s);
            }
            else AddToSelection([hit.Id]);
            return;
        }
        Window = new WindowBox { X1 = sx, Y1 = sy, X2 = sx, Y2 = sy, Shift = shift, Pointer = p };
        if (p != null) p.WindowStart = true;
        DrawOverlay();
    }

    private void FinishWindow(double sx, double sy, bool shift)
    {
        var w = Window!;
        Window = null;
        var a = Camera.ToWorld(Math.Min(w.X1, sx), Math.Max(w.Y1, sy));
        var b = Camera.ToWorld(Math.Max(w.X1, sx), Math.Min(w.Y1, sy));
        var crossing = sx < w.X1;
        var ids = WindowSelect(a.X, a.Y, b.X, b.Y, crossing);
        if (shift || w.Shift || SelMode == "remove")
        {
            var s = new HashSet<int>(Selection);
            foreach (var id in ids) s.Remove(id);
            SetSelection(s);
        }
        else AddToSelection(ids);
        DrawOverlay();
    }

    /// <summary>Ids inside (window) or touching (crossing) the world rectangle.</summary>
    public List<int> WindowSelect(double x0, double y0, double x1, double y1, bool crossing)
    {
        var idx = Doc!.Index;
        var d = Drawing!;
        if (!crossing)
            return idx.SearchInside(x0, y0, x1, y1).Where(Editable).ToList();
        var tol = 0.5 / Camera.Scale;
        var output = new List<int>();
        foreach (var id in idx.Search(x0, y0, x1, y1, true))
        {
            if (!Editable(id)) continue;
            var ent = d.Get(id);
            if (ent == null) continue;
            var b = idx.Bounds(id);
            if (b != null && b[0] >= x0 && b[2] <= x1 && b[1] >= y0 && b[3] <= y1) output.Add(id);
            else if (Pick.EntityCrossesRect(d, ent, [x0, y0, x1, y1], tol)) output.Add(id);
        }
        return output;
    }

    /// <summary>Hit radius in screen pixels: a fingertip needs more room than a mouse pointer.</summary>
    private double HitPx(double px) => LastPointerType == "touch" ? Math.Max(px, TouchHitPx) : px;

    private PickResult? HitPick(double x, double y, Func<Entity, bool>? filter = null)
    {
        var r = HitPx(Settings.Pickbox) / Camera.Scale;
        var ids = Doc!.Index.Search(x - r, y - r, x + r, y + r, true).Where(Editable).ToList();
        return Pick.PickEntity(Drawing!, ids, x, y, r, filter);
    }

    public void PointerMove(PointerInfo e)
    {
        var sx = e.Sx;
        var sy = e.Sy;
        if (Pointers.TryGetValue(e.PointerId, out var p))
        {
            p.Sx = sx;
            p.Sy = sy;
        }
        if (Gesture != null)
        {
            UpdateGesture();
            return;
        }
        if (Panning != null)
        {
            Camera.PanBy(sx - Panning.Sx, sy - Panning.Sy);
            Panning.Sx = sx;
            Panning.Sy = sy;
            Panning.Moved = true;
            ViewChanged();
            return;
        }
        if (p != null && p.MaybePan && e.PointerType == "touch")
        {
            // One finger drag pans while idle.
            if (Hypot(sx - p.Sx0, sy - p.Sy0) > DragPx * 2 || p.Panned)
            {
                if (!p.Panned)
                {
                    p.Panned = true;
                    p.Lx = p.Sx0;
                    p.Ly = p.Sy0;
                }
                Camera.PanBy(sx - p.Lx, sy - p.Ly);
                p.Lx = sx;
                p.Ly = sy;
                ViewChanged();
                return;
            }
        }
        Cursor.Inside = true;
        if (Window != null)
        {
            Window.X2 = sx;
            Window.Y2 = sy;
            if (p != null && p.WindowStart && Hypot(sx - p.Sx0, sy - p.Sy0) > DragPx) p.WindowDrag = true;
        }
        UpdateCursor(sx, sy);
    }

    public void PointerUp(PointerInfo e)
    {
        var p = Pointers.GetValueOrDefault(e.PointerId);
        Pointers.Remove(e.PointerId);
        if (Gesture != null)
        {
            if (Pointers.Count < 2) EndGesture();
            return;
        }
        if (Panning != null && Panning.Id == e.PointerId)
        {
            EndPan();
            return;
        }
        if (p == null) return;
        var sx = e.Sx;
        var sy = e.Sy;
        if (e.PointerType == "touch")
        {
            if (p.Panned) return;
            UpdateCursor(sx, sy);
            Press(e, p);
            // A touch window needs a second tap; drags pan instead.
            return;
        }
        if ((p.DragResolve || p.GripDrag) && _request != null)
        {
            var moved = Hypot(sx - p.Sx0, sy - p.Sy0) > DragPx;
            if (moved)
            {
                var pt = new Pt(Cursor.Fx, Cursor.Fy);
                Resolve(Answer.FromPoint(pt));
            }
            else if (_request != null) _request.Opts.Drag = false;
            return;
        }
        if (Window != null && p.WindowDrag) FinishWindow(sx, sy, e.ShiftKey);
    }

    public void PointerCancel(PointerInfo e)
    {
        Pointers.Remove(e.PointerId);
        if (Gesture != null && Pointers.Count < 2) EndGesture();
        else if (Panning != null && Panning.Id == e.PointerId) EndPan();
    }

    public void PointerLeave(string pointerType)
    {
        if (pointerType == "mouse")
        {
            Cursor.Inside = false;
            DrawOverlay();
        }
    }

    private void EndPan()
    {
        Panning = null;
        Ui.Panning(false);
    }

    /// <summary>
    /// A pinch ended: the remaining finger keeps panning from where it is now
    /// (with the Pan tool too, whose drag began before the pinch).
    /// </summary>
    private void EndGesture()
    {
        Gesture = null;
        foreach (var (id, q) in Pointers)
        {
            q.Panned = true;
            q.Lx = q.Sx;
            q.Ly = q.Sy;
            if (Panning != null)
            {
                Panning.Id = id;
                Panning.Sx = q.Sx;
                Panning.Sy = q.Sy;
            }
        }
        if (Panning != null && Pointers.Count == 0) EndPan();
    }

    private static (double X, double Y) MidOf(List<PointerState> pts) =>
        ((pts[0].Sx + pts[1].Sx) / 2, (pts[0].Sy + pts[1].Sy) / 2);

    private static double DistOf(List<PointerState> pts) =>
        Hypot(pts[0].Sx - pts[1].Sx, pts[0].Sy - pts[1].Sy);

    private void StartGesture()
    {
        var pts = Pointers.Values.ToList();
        // A pending window from the first finger is abandoned.
        Window = null;
        foreach (var p in pts)
        {
            p.Panned = true;
            p.Lx = p.Sx;
            p.Ly = p.Sy;
        }
        var mid = MidOf(pts);
        Gesture = new GestureState { MidX = mid.X, MidY = mid.Y, Dist = DistOf(pts) };
    }

    private void UpdateGesture()
    {
        var pts = Pointers.Values.ToList();
        if (pts.Count < 2) return;
        var m = MidOf(pts);
        var d = DistOf(pts);
        var g = Gesture!;
        Camera.PanBy(m.X - g.MidX, m.Y - g.MidY);
        if (g.Dist > 0 && d > 0) Camera.ZoomAt(m.X, m.Y, d / g.Dist);
        g.MidX = m.X;
        g.MidY = m.Y;
        g.Dist = d;
        ViewChanged();
    }

    public void Wheel(PointerInfo e)
    {
        var sx = e.Sx;
        var sy = e.Sy;
        double dy = e.DeltaY, dx = e.DeltaX;
        if (e.DeltaMode == 1)
        {
            dy *= 16;
            dx *= 16;
        }
        else if (e.DeltaMode == 2)
        {
            dy *= 400;
            dx *= 400;
        }
        // Trackpads scroll in small fractional steps (a pinch sets ctrlKey). Mouse wheels give
        // lines, large steps, or on macOS multiples of 4.000244140625 px.
        var macWheel = dx == 0 && dy != 0 && Math.Abs(dy) / MacWheelStep == Math.Floor(Math.Abs(dy) / MacWheelStep);
        var trackpadPan = !e.CtrlKey && !macWheel
            && (Math.Abs(dx) > 0.5 || (e.DeltaMode == 0 && Math.Abs(dy) < 40 && Math.Floor(dy) != dy));
        if (trackpadPan && Settings.TrackpadPan)
        {
            Camera.PanBy(-dx, -dy);
        }
        else
        {
            // A macOS step is tiny: zoom about as much as a line-mode notch, at most four per event.
            if (macWheel) dy = Math.Sign(dy) * Math.Min(Math.Abs(dy) / MacWheelStep, 4) * 48;
            var k = e.CtrlKey ? 0.01 : 0.0018;
            Camera.ZoomAt(sx, sy, Math.Exp(-dy * k));
        }
        ViewChanged();
        UpdateCursor(sx, sy);
    }

    public void DoubleClick(PointerInfo e)
    {
        if (e.Button == 1)
        {
            if (Panning != null) EndPan();
            ZoomExtents();
            return;
        }
        if (e.Button != 0) return;
        var sx = e.Sx;
        var sy = e.Sy;
        // A double click on a grip opens the object like one anywhere else on
        // it: the grip edit its first or second press began is dropped.
        if (GripDoubleClick(sx, sy)) CancelAll();
        else if (_request != null || Active != null) return;
        var w = Camera.ToWorld(sx, sy);
        var hit = HitPick(w.X, w.Y);
        if (hit != null) Ui.EditEntity(hit.Id);
    }

    /// <summary>The context menu requested by the UI at canvas coordinates.</summary>
    public void ContextMenuAt(double x, double y)
    {
        var r = _request;
        if (r == null)
        {
            Ui.ContextMenu(x, y, null);
            return;
        }
        var items = new List<MenuEntry>
        {
            new()
            {
                Label = "Enter", Shortcut = "Enter", Action = () =>
                {
                    // While text is typed in place the text box holds the value: Enter
                    // finishes it as its Done button does (when the box offers that).
                    if (_request?.Kind == "text" && Ui.FinishTextEditor()) return;
                    Submit("");
                },
            },
            new() { Label = "Cancel", Shortcut = "Esc", Action = () => Cancel() },
        };
        if (r.Options.Count > 0)
        {
            items.Add(MenuEntry.Sep());
            foreach (var o in r.Options)
                items.Add(new MenuEntry { Label = o.Label, Action = () => Resolve(Answer.FromOption(o.Value)) });
        }
        items.Add(MenuEntry.Sep());
        if (r.Kind is "point" or "distance" or "angle")
        {
            items.Add(new MenuEntry
            {
                Label = "Snap overrides",
                Icon = "osnap",
                Submenu = ObjectSnap.Modes.Select(m => new MenuEntry
                {
                    Label = m.Label, Icon = $"snap-{m.Id}", Action = () => SetSnapOverride(m.Id),
                }).ToList(),
            });
        }
        items.Add(new MenuEntry { Label = "Zoom extents", Icon = "zoom-extents", Action = () => ZoomExtents() });
        Ui.ContextMenu(x, y, items);
    }

    // Cursor, snaps and tracking --------------------------------------------

    public void UpdateCursor(double sx, double sy, bool force = false)
    {
        if (sx < 0 || Doc == null) return;
        var cam = Camera;
        var c = Cursor;
        c.Sx = sx;
        c.Sy = sy;
        var w = cam.ToWorld(sx, sy);
        c.X = w.X;
        c.Y = w.Y;
        var r = _request;
        var wantsPoint = r != null && r.Kind is "point" or "distance" or "angle";
        Snap = null;
        Tracks = new List<TrackSeg>();
        // Set again by Track when the point is on a tracking line.
        TrackLabel = null;
        var fx = w.X;
        var fy = w.Y;
        if (wantsPoint)
        {
            var basePoint = r!.Opts.Base;
            var st = Settings;
            var snapped = false;
            // A one-shot override snaps to that mode only, even with object snap off.
            var modes = SnapOverride != null ? new HashSet<string> { SnapOverride } : new HashSet<string>(st.OsnapModes);
            if ((st.Osnap || SnapOverride != null) && !r.Opts.NoSnap)
            {
                var ap = st.Aperture / cam.Scale;
                var ids = Doc.Index.Search(w.X - ap, w.Y - ap, w.X + ap, w.Y + ap, true);
                // Extension has no point of its own: hovering an end acquires it and
                // the cursor then tracks along the extension (see Track).
                var extOnly = SnapOverride == "ext";
                var s = extOnly ? null : ObjectSnap.FindSnap(Drawing!, ids, w.X, w.Y, ap, modes, basePoint);
                if (s != null)
                {
                    fx = s.X;
                    fy = s.Y;
                    snapped = true;
                    Snap = s;
                    Acquire(s);
                }
                else if (extOnly) Acquire(ObjectSnap.FindSnap(Drawing!, ids, w.X, w.Y, ap, new HashSet<string> { "end" }, basePoint));
                else Acquire(null);
            }
            if (!snapped)
            {
                if (st.Snap)
                {
                    var g = st.SnapSpacing != 0 ? st.SnapSpacing : 10;
                    fx = JsRound(fx / g) * g;
                    fy = JsRound(fy / g) * g;
                }
                var t = Track(basePoint, fx, fy);
                fx = t.X;
                fy = t.Y;
            }
            else if (basePoint != null && AngleLock != null)
            {
                // A typed <angle lock wins: the snap only sets the distance along it.
                var t = Track(basePoint, fx, fy);
                fx = t.X;
                fy = t.Y;
            }
        }
        else IdleHover(w.X, w.Y, sx, sy);
        c.Fx = fx;
        c.Fy = fy;
        if (wantsPoint)
        {
            if (r!.Opts.Preview != null)
            {
                try
                {
                    var ents = r.Opts.Preview(new Pt(fx, fy));
                    Renderer.SetPreview(ents ?? []);
                }
                catch (Exception err)
                {
                    Diagnostics.Report("Preview generation failed", err);
                }
            }
            // A rigid preview: the same objects drawn through a matrix (see Renderer.SetPreview).
            if (r.Opts.Moved is { } moved) Renderer.SetPreview(moved.Entities, moved.Matrix(new Pt(fx, fy)));
            r.Opts.OnMove?.Invoke(new Pt(fx, fy));
        }
        Ui.Coords(fx, fy, r?.Opts.Base);
        DrawOverlay();
        _ = force;
    }

    /// <summary>Polar, ortho, angle lock and object snap tracking.</summary>
    private Pt Track(Pt? basePoint, double x, double y)
    {
        var st = Settings;
        var cam = Camera;
        const double tolPx = 8;
        PolarBest? best = null;
        if (basePoint is { } b)
        {
            var dx = x - b.X;
            var dy = y - b.Y;
            var len = Hypot(dx, dy);
            if (AngleLock is { } al)
            {
                var ux = Math.Cos(al);
                var uy = Math.Sin(al);
                var t = dx * ux + dy * uy;
                TrackLineDraw(b, ux, uy);
                return new Pt(b.X + ux * t, b.Y + uy * t);
            }
            if (st.Ortho)
            {
                if (Math.Abs(dx) >= Math.Abs(dy)) return new Pt(x, b.Y);
                return new Pt(b.X, y);
            }
            if (st.Polar && len * cam.Scale > 4)
            {
                var inc = (st.PolarInc != 0 ? st.PolarInc : 90) * Math.PI / 180;
                var ang = Math.Atan2(dy, dx);
                var k = JsRound(ang / inc);
                var a = k * inc;
                var ux = Math.Cos(a);
                var uy = Math.Sin(a);
                var t = dx * ux + dy * uy;
                var off = Math.Abs(-uy * dx + ux * dy) * cam.Scale;
                if (t > 0 && off < tolPx)
                    best = new PolarBest { X = b.X + ux * t, Y = b.Y + uy * t, P = b, Ux = ux, Uy = uy, Angle = a, Dist = t };
            }
        }
        // Object snap tracking: align with acquired points horizontally or vertically.
        var extOnly = SnapOverride == "ext";
        if ((st.Otrack || extOnly) && Acquired.Count > 0)
        {
            var lines = new List<TrackingLine>();
            var ext = extOnly || st.OsnapModes.Contains("ext");
            foreach (var p in Acquired)
            {
                var pt = new Pt(p.X, p.Y);
                if (!extOnly)
                {
                    lines.Add(new TrackingLine { P = pt, Ux = 1, Uy = 0 });
                    lines.Add(new TrackingLine { P = pt, Ux = 0, Uy = 1 });
                }
                // Extension: continue straight objects that end at the acquired point.
                if (ext)
                    foreach (var dir in p.Dirs)
                        lines.Add(new TrackingLine { P = pt, Ux = dir.X, Uy = dir.Y, Ext = true });
            }
            if (basePoint != null && st.Polar && !extOnly)
            {
                var inc = (st.PolarInc != 0 ? st.PolarInc : 90) * Math.PI / 180;
                if (Math.Abs(inc - Math.PI / 2) > 1e-9)
                {
                    foreach (var p in Acquired)
                        for (var a = inc; a < Math.PI - 1e-9; a += inc)
                            if (Math.Abs(a - Math.PI / 2) > 1e-9)
                                lines.Add(new TrackingLine { P = new Pt(p.X, p.Y), Ux = Math.Cos(a), Uy = Math.Sin(a) });
                }
            }
            var near = new List<TrackingLine>();
            foreach (var l in lines)
            {
                var dx = x - l.P.X;
                var dy = y - l.P.Y;
                var off = Math.Abs(-l.Uy * dx + l.Ux * dy) * cam.Scale;
                if (off < tolPx) near.Add(new TrackingLine { P = l.P, Ux = l.Ux, Uy = l.Uy, Ext = l.Ext, Off = off });
            }
            if (best is { } pb) near.Add(new TrackingLine { P = pb.P, Ux = pb.Ux, Uy = pb.Uy, Off = 0, Polar = true });
            if (near.Count >= 2)
            {
                near.Sort((p, q) => p.Off.CompareTo(q.Off));
                for (var i = 0; i < near.Count; i++)
                {
                    for (var j = i + 1; j < near.Count; j++)
                    {
                        var ip = LineInt(near[i], near[j]);
                        if (ip is { } q && Hypot(q.X - x, q.Y - y) * cam.Scale < tolPx * 1.5)
                        {
                            TrackLineDraw(near[i].P, near[i].Ux, near[i].Uy);
                            TrackLineDraw(near[j].P, near[j].Ux, near[j].Uy);
                            Snap = new SnapHit { X = q.X, Y = q.Y, Mode = "int", Tracked = true };
                            TrackLabel = null;
                            return q;
                        }
                    }
                }
            }
            if (near.Count > 0 && best == null)
            {
                var l = near.OrderBy(n => n.Off).First();
                var t = (x - l.P.X) * l.Ux + (y - l.P.Y) * l.Uy;
                var q = new Pt(l.P.X + l.Ux * t, l.P.Y + l.Uy * t);
                TrackLineDraw(l.P, l.Ux, l.Uy);
                TrackLabel = Loc.F("Tracking: {0}", Units.FormatLinear(Math.Abs(t), Header));
                return q;
            }
        }
        if (best is { } bb)
        {
            TrackLineDraw(bb.P, bb.Ux, bb.Uy);
            TrackLabel = Loc.F("Polar: {0} < {1}", Units.FormatLinear(bb.Dist, Header), Units.FormatDirection(bb.Angle, Header));
            return new Pt(bb.X, bb.Y);
        }
        TrackLabel = null;
        return new Pt(x, y);
    }

    private static Pt? LineInt(TrackingLine a, TrackingLine b)
    {
        var den = a.Ux * b.Uy - a.Uy * b.Ux;
        if (Math.Abs(den) < 1e-9) return null;
        var t = ((b.P.X - a.P.X) * b.Uy - (b.P.Y - a.P.Y) * b.Ux) / den;
        return new Pt(a.P.X + a.Ux * t, a.P.Y + a.Uy * t);
    }

    private void TrackLineDraw(Pt p, double ux, double uy)
    {
        var s = Camera.ToScreen(p.X, p.Y);
        const double L = 5000;
        Tracks.Add(new TrackSeg { X1 = s.X - ux * L, Y1 = s.Y + uy * L, X2 = s.X + ux * L, Y2 = s.Y - uy * L });
    }

    /// <summary>Snap to one mode for the next point only.</summary>
    public void SetSnapOverride(string mode)
    {
        SnapOverride = mode;
        Ui.Log(Loc.F("Snap to {0} for the next point", Loc.T(ObjectSnap.LabelOf(mode) ?? mode)), "muted");
        UpdateCursor(Cursor.Sx, Cursor.Sy);
    }

    /// <summary>Directions of lines and straight polyline segments ending at (x, y), pointing away from them.</summary>
    private List<(double X, double Y)> ExtensionDirs(double x, double y)
    {
        var tol = 1e-6 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
        var output = new List<(double X, double Y)>();
        void Add(double ax, double ay, double bx, double by)
        {
            // (bx, by) is the end at the point; extend beyond it.
            if (Math.Abs(bx - x) > tol || Math.Abs(by - y) > tol) return;
            var l = Hypot(bx - ax, by - ay);
            if (l > tol) output.Add(((bx - ax) / l, (by - ay) / l));
        }
        foreach (var id in Doc!.Index.Search(x - tol, y - tol, x + tol, y + tol, false))
        {
            var e = Drawing!.Get(id);
            switch (e)
            {
                case LineEntity line:
                    Add(line.X1, line.Y1, line.X2, line.Y2);
                    Add(line.X2, line.Y2, line.X1, line.Y1);
                    break;
                case PolylineEntity { Closed: false } pl:
                {
                    var p = pl.Pts;
                    var n = p.Count / 3;
                    if (n >= 2 && p[2] == 0) Add(p[3], p[4], p[0], p[1]);
                    if (n >= 2 && p[(n - 2) * 3 + 2] == 0) Add(p[(n - 2) * 3], p[(n - 2) * 3 + 1], p[(n - 1) * 3], p[(n - 1) * 3 + 1]);
                    break;
                }
            }
        }
        return output.Take(4).ToList();
    }

    /// <summary>Hovering an object snap point for a moment acquires it for tracking.</summary>
    private void Acquire(SnapHit? s)
    {
        if (!Settings.Otrack && SnapOverride != "ext") return;
        var key = s == null ? null : string.Create(CultureInfo.InvariantCulture, $"{s.X:F9},{s.Y:F9}");
        // One visit toggles a point once: resting on it (a hand is never quite
        // still) must not start over and toggle it back.
        if (key == _acqKey) return;
        _acqKey = key;
        ClearAcquireTimer();
        if (s == null) return;
        var cts = new CancellationTokenSource();
        _acqTimer = cts;
        _ = AcquireLaterAsync(key!, s.X, s.Y, cts);
    }

    private async Task AcquireLaterAsync(string key, double x, double y, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(AcquireMs, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_disposed || _acqTimer != cts) return;
        Ui.Post(() =>
        {
            if (_disposed) return;
            var i = Acquired.FindIndex(p => p.Key == key);
            if (i >= 0) Acquired.RemoveAt(i);
            else
            {
                Acquired.Add(new AcquiredPoint { X = x, Y = y, Key = key, Dirs = ExtensionDirs(x, y) });
                if (Acquired.Count > 7) Acquired.RemoveAt(0);
            }
            DrawOverlay();
        });
    }

    private void ClearAcquireTimer()
    {
        _acqTimer?.Cancel();
        _acqTimer = null;
    }

    private void IdleHover(double x, double y, double sx, double sy)
    {
        // Grips under the cursor.
        HoverGrip = -1;
        if (_request == null && Grips.Count > 0)
        {
            var g = HitPx(Settings.GripSize + 2);
            var best = double.PositiveInfinity;
            for (var i = 0; i < Grips.Count; i++)
            {
                var s = Camera.ToScreen(Grips[i].X, Grips[i].Y);
                var d = Math.Max(Math.Abs(s.X - sx), Math.Abs(s.Y - sy));
                if (d <= g && d < best)
                {
                    best = d;
                    HoverGrip = i;
                }
            }
        }
        // Rollover highlight, throttled to the next frame.
        if (!Settings.SelPreview || Window != null || Pointers.Count > 0)
        {
            Renderer.SetHover(null);
            return;
        }
        _hoverX = x;
        _hoverY = y;
        if (_hoverScheduled) return;
        _hoverScheduled = true;
        Ui.Post(() =>
        {
            _hoverScheduled = false;
            var r = _request;
            if (r != null && r.Kind != "select" && r.Kind != "entity")
            {
                Renderer.SetHover(null);
                return;
            }
            PickResult? hit = HoverGrip < 0 ? HitPick(_hoverX, _hoverY, r?.Opts.Filter) : null;
            Renderer.SetHover(hit?.Id);
            HoverId = hit?.Id;
        });
    }

    // Grips -----------------------------------------------------------------

    public void RefreshGrips()
    {
        Grips = new List<Grip>();
        if (Doc == null) return;
        var sel = Selection;
        if (sel.Count == 0 || sel.Count > 200 || Active != null) return;
        foreach (var id in sel)
        {
            var e = Drawing!.Get(id);
            if (e == null || !Drawing.LayerEditable(e.Layer)) continue;
            var gs = GripOps.GripsOf(e);
            for (var i = 0; i < gs.Count; i++)
            {
                var g = gs[i];
                g.Id = id;
                g.I = i;
                Grips.Add(g);
            }
        }
    }

    private void StartGripEdit(int index, PointerState? p)
    {
        if (index < 0 || index >= Grips.Count) return;
        var g = Grips[index];
        // Releasing after a mouse drag places the grip; a click (or a tap) waits for a second one.
        var drag = p != null && p.Type != "touch";
        if (drag) p!.GripDrag = true;
        _gripPress = p != null ? new GripPress { Sx = p.Sx0, Sy = p.Sy0, T = Now() } : null;
        var def = new CommandDef
        {
            Name = "GRIPEDIT",
            Label = "Grip edit",
            NoRepeat = true,
            Run = (ed, _) => GripEdit.RunAsync(ed, g, drag),
        };
        _ = RunAsync(def);
    }

    /// <summary>True at (sx, sy) right after the press there that began a grip edit still waiting for its point.</summary>
    private bool GripDoubleClick(double sx, double sy)
    {
        var g = _gripPress;
        if (g == null || Active?.Def.Name != "GRIPEDIT" || _request == null) return false;
        return Now() - g.T < DoubleClickMs && Hypot(sx - g.Sx, sy - g.Sy) <= DragPx;
    }

    // View ------------------------------------------------------------------

    public void ViewChanged()
    {
        Renderer.Invalidate();
        Ui.ViewChanged();
        UpdateCursor(Cursor.Sx, Cursor.Sy);
    }

    public void ZoomExtents()
    {
        var drawing = Drawing;
        if (drawing == null) return;
        var b = Doc!.Index.Extents(id =>
        {
            var e = drawing.Get(id);
            return e == null || drawing.LayerVisible(e.Layer);
        });
        if (b == null)
        {
            Camera.Fit(-10, -10, 290, 200);
        }
        else if (b[2] - b[0] <= 0 && b[3] - b[1] <= 0)
        {
            // A single point has no size to fit (it would zoom in as far as the
            // view goes): centre it at the current zoom.
            var c = Camera;
            var ins = Ui.ViewInsets();
            c.Cx = b[0] - (ins != null ? (ins.Value.Left - ins.Value.Right) / (2 * c.Scale) : 0);
            c.Cy = b[1] + (ins != null ? (ins.Value.Top - ins.Value.Bottom) / (2 * c.Scale) : 0);
        }
        else
        {
            var pad = Math.Max(b[2] - b[0], b[3] - b[1]) * 0.02;
            FitView(b[0] - pad, b[1] - pad, b[2] + pad, b[3] + pad, 24);
        }
        ViewChanged();
    }

    /// <summary>Fit a box into the view, clear of the floating command line and navigation bar (ui.viewInsets).</summary>
    public void FitView(double x0, double y0, double x1, double y1, double margin)
    {
        var c = Camera;
        c.Fit(x0, y0, x1, y1, margin);
        var ins = Ui.ViewInsets();
        if (ins == null) return;
        var (left, top, right, bottom) = ins.Value;
        var s = Math.Min(
            (c.Width - left - right - 2 * margin) / Math.Max(x1 - x0, 1e-9),
            (c.Height - top - bottom - 2 * margin) / Math.Max(y1 - y0, 1e-9));
        if (s > 0 && s < c.Scale) c.ZoomAt(c.Width / 2, c.Height / 2, s / c.Scale);
        c.Cx = (x0 + x1) / 2 - (left - right) / (2 * c.Scale);
        c.Cy = (y0 + y1) / 2 + (top - bottom) / (2 * c.Scale);
    }

    public void ZoomBy(double factor)
    {
        Camera.ZoomAt(Camera.Width / 2, Camera.Height / 2, factor);
        ViewChanged();
    }

    // Overlay ---------------------------------------------------------------

    /// <summary>Repaint the overlay on the next frame, or now (after a resize cleared it).</summary>
    public void DrawOverlay(bool now = false)
    {
        if (now)
        {
            _overlayScheduled = false;
            PaintOverlay();
            return;
        }
        if (_overlayScheduled) return;
        _overlayScheduled = true;
        Ui.Post(() =>
        {
            _overlayScheduled = false;
            PaintOverlay();
        });
    }

    private void PaintOverlay()
    {
        if (Doc == null) return;
        var cam = Camera;
        var c = Cursor;
        var r = _request;
        var st = Settings;
        var wantsPoint = r != null && r.Kind is "point" or "distance" or "angle";
        var fs = cam.ToScreen(c.Fx, c.Fy);
        var touch = LastPointerType == "touch";
        var state = new OverlayState
        {
            CursorStyle = wantsPoint ? "cross" : r != null && r.Kind is "select" or "entity" ? "pick" : "both",
            CrossSize = wantsPoint ? 40 : 18,
            Pickbox = st.Pickbox,
            GripSize = st.GripSize,
            Tracks = Tracks,
            TrackPoints = Acquired.Select(p => cam.ToScreen(p.X, p.Y)).ToList(),
        };
        if (c.Inside || touch) state.Cursor = wantsPoint ? fs : (c.Sx, c.Sy);
        if (Snap is { } sn)
        {
            var s = cam.ToScreen(sn.X, sn.Y);
            state.Snap = new OverlaySnap
            {
                Sx = s.X, Sy = s.Y, Mode = sn.Mode,
                Label = sn.Tracked ? "Intersection" : ObjectSnap.LabelOf(sn.Mode),
            };
        }
        if (Window is { } w)
            state.Window = new OverlayWindow { X1 = w.X1, Y1 = w.Y1, X2 = w.X2, Y2 = w.Y2, Crossing = w.Crossing || w.X2 < w.X1 };
        if (Active == null)
        {
            // Grips closer than 2 px look the same: draw one, so a selected polyline
            // with 100k vertices does not paint 200k squares on every move.
            var seen = new HashSet<long>();
            for (var i = 0; i < Grips.Count; i++)
            {
                var g = Grips[i];
                var s = cam.ToScreen(g.X, g.Y);
                if (s.X < -10 || s.Y < -10 || s.X > cam.Width + 10 || s.Y > cam.Height + 10) continue;
                var key = (long)(JsRound(s.X / 2) * 8192 + JsRound(s.Y / 2));
                if (seen.Contains(key) && i != HoverGrip) continue;
                seen.Add(key);
                state.Grips.Add(new OverlayGrip { Sx = s.X, Sy = s.Y, State = i == HoverGrip ? "hover" : "cold" });
            }
        }
        if (HotGrip is { } hot)
        {
            var s = cam.ToScreen(hot.X, hot.Y);
            state.Grips.Add(new OverlayGrip { Sx = s.X, Sy = s.Y, State = "hot" });
        }
        if (wantsPoint && r!.Opts.Base is { } basePt && r.Opts.Rubber)
        {
            var b = cam.ToScreen(basePt.X, basePt.Y);
            state.Rubber.Add(new RubberSeg { X1 = b.X, Y1 = b.Y, X2 = fs.X, Y2 = fs.Y });
            if (st.Dyn && c.Inside)
            {
                var d = Hypot(c.Fx - basePt.X, c.Fy - basePt.Y);
                var a = Math.Atan2(c.Fy - basePt.Y, c.Fx - basePt.X);
                if (d * cam.Scale > 20)
                {
                    // A scale factor reads as a plain number, not a length.
                    var text = r.Opts.Factor ? d.ToString("G4", CultureInfo.InvariantCulture) : Units.FormatLinear(d, Header);
                    state.Readouts.Add(new OverlayReadout { Sx = (b.X + fs.X) / 2, Sy = (b.Y + fs.Y) / 2 - 14, Text = text });
                    state.Readouts.Add(new OverlayReadout
                    {
                        Sx = fs.X + 18, Sy = fs.Y - 18, Text = Units.FormatDirection(a, Header), Align = "left",
                    });
                }
            }
        }
        if (st.Dyn && c.Inside && r != null && !touch)
        {
            var lines = new List<string>();
            var typed = Ui.Input();
            lines.Add(typed.Length > 0 ? Loc.F("{0}: {1}", Loc.T(r.Prompt), typed) : Loc.T(r.Prompt));
            if (TrackLabel != null && wantsPoint) lines.Add(TrackLabel);
            else if (wantsPoint && r.Opts.Base == null)
                lines.Add($"{Units.FormatLinear(c.Fx, Header)}, {Units.FormatLinear(c.Fy, Header)}");
            state.Tooltip = new OverlayTooltip { Sx = fs.X + 22, Sy = fs.Y + 30, Lines = lines };
        }
        else if (st.Dyn && c.Inside && r == null && !touch)
        {
            var typed = Ui.Input();
            if (typed.Length > 0) state.Tooltip = new OverlayTooltip { Sx = c.Sx + 22, Sy = c.Sy + 30, Lines = [typed] };
        }
        state.Ucs = st.ShowUcs ? (28, cam.Height - 28 - Ui.UcsLift()) : null;
        Overlay.Draw(state);
    }

    public void Dispose()
    {
        _disposed = true;
        ClearAcquireTimer();
    }
}
