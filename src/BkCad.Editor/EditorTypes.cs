// Supporting types for the editor (see editor.js in the reference).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Editor;

/// <summary>A prompt result: a point, a number, a keyword value or text.</summary>
public sealed class Answer
{
    public Pt? Point;
    public double? Num;
    public string? Option;
    public string? Text;
    public EntityRef? Entity;

    public static Answer FromPoint(double x, double y) => new() { Point = new Pt(x, y) };
    public static Answer FromPoint(Pt p) => new() { Point = p };
    public static Answer FromNumber(double d) => new() { Num = d };
    public static Answer FromOption(string value) => new() { Option = value };
    public static Answer FromText(string text) => new() { Text = text };
}

/// <summary>A picked object (getEntity result).</summary>
public sealed record EntityRef(int Id, Entity Ent, double X, double Y);

/// <summary>Options of one prompt.</summary>
public sealed class AskOpts
{
    public List<PromptOption>? Options;
    public string? DefaultLabel;
    public Pt? Base;
    public bool Drag;
    public bool Factor;
    public bool NoSnap;
    public bool Rubber = true;
    public Func<Pt, IReadOnlyList<Entity>?>? Preview;
    public MovedPreview? Moved;
    public Action<Pt>? OnMove;
    public Func<Entity, bool>? Filter;
    public double? Default;
    public string? DefaultText;
    public double? Min, Max;
    public bool? Spaces;
    public bool Fresh;
    public bool Single;

    public AskOpts Clone() => (AskOpts)MemberwiseClone();
}

/// <summary>A rigid preview: the same objects drawn through a matrix.</summary>
public sealed class MovedPreview
{
    public IReadOnlyList<Entity> Entities = [];
    public Func<Pt, Matrix2D> Matrix = _ => Matrix2D.Identity;
}

/// <summary>One registered command.</summary>
public sealed class CommandDef
{
    public required string Name;
    public string[] Aliases = [];
    public string? Label;
    public string? Icon;
    public required Func<Editor, object?, Task> Run;
    public bool Immediate;
    public bool Transparent;
    public bool NoRepeat;
    public bool NeedsDoc = true;
}

/// <summary>One item of a context menu (or a separator).</summary>
public sealed class MenuEntry
{
    public string? Label;
    public string? Shortcut;
    public string? Icon;
    public Action? Action;
    public bool Separator;
    public List<MenuEntry>? Submenu;

    public static MenuEntry Sep() => new() { Separator = true };
}

/// <summary>Editor settings (DEFAULT_SETTINGS in the reference).</summary>
public sealed class EditorSettings
{
    public bool Osnap = true;
    public List<string> OsnapModes = [.. ObjectSnap.DefaultSnaps];
    public bool Ortho;
    public bool Polar = true;
    public double PolarInc = 90;
    public bool Otrack = true;
    public bool Grid = true;
    public bool Snap;
    public double SnapSpacing = 10;
    public double GridSpacing = 10;
    public bool Dyn = true;
    public bool LwDisplay;
    public double Pickbox = 5;
    public double Aperture = 10;
    public double GripSize = 5;
    public double CrossSize = 5;
    public bool SelPreview = true;
    public bool ShowUcs = true;
    public bool ShowCmdLine = true;
    public bool TrackpadPan = true;
}

/// <summary>Values commands remember between runs (the reference's ad-hoc ed fields).</summary>
public sealed class EditorCommandState
{
    public double? PlineWidth;
    public double? RectFillet;
    public double? RectW, RectH;
    public int? PolySides;
    public string? PolyMode;
    public double? LastRadius;
    public double? DonutIn, DonutOut;
    public double? CloudArc;
    public double? LastRotation;
    public double? LastScale;
    public double? OffsetDist;
    public bool OffsetThrough;
    public double? FilletR;
    public double[]? ChamferD;
    public string? LenMode;
    public Dictionary<string, double>? LenValues;
    public int? ArrCols, ArrRows;
    public double? ArrDx, ArrDy;
    public int? PolarItems;
    public string? TextJustify;
    public double? TextRot;
    public HatchSettings? Hatch;
}

/// <summary>HATCH command settings (pattern name, scale and angle).</summary>
public sealed class HatchSettings
{
    public string Pattern = "SOLID";
    public double Scale = 1;
    public double Angle;
}

/// <summary>In-place text editing request (the reference ed.editText).</summary>
public sealed class TextEditOptions
{
    public Pt Anchor;
    public double Height = 2.5;
    public double Rot;
    public bool Multiline;
    /// <summary>Box width for multiline text (0 when not set).</summary>
    public double Width;
    public Action<string>? OnChange;
    public string Initial = "";
}

/// <summary>Per-drawing editor state (the reference app's Doc).</summary>
public sealed class EditorDoc
{
    public required Drawing Drawing;
    public required SpatialIndex Index;
    public string Name = "";
    public string? Id;
    public string? File;
    public object? View;
    public bool FitPending;
    public List<object?> ViewStack = new();
    public HashSet<int> Selection = new();
    public HashSet<int> PreviousSelection = new();
    public Pt? LastPoint;
    public Pt? LastLineEnd;
    public DimensionEntity? LastDim;
}

/// <summary>Shell hooks commands reach through ed.app (the reference app object).</summary>
public class EditorApp
{
    public ClipboardData? Clipboard;
    /// <summary>Also offer the copied objects to the OS clipboard, so another window
    /// (or the browser app) can paste them (the reference navigator.clipboard.writeText).</summary>
    public virtual void CopyToSystemClipboard(ClipboardData data) { }
    /// <summary>The OS clipboard's drawing payload, if it holds one (the reference navigator.clipboard.readText).</summary>
    public virtual ClipboardData? ReadSystemClipboard() => null;
    public virtual void PushView() { }
    public virtual void ZoomPrevious() { }
    public virtual void Undo() { }
    public virtual void Redo() { }
    /// <summary>Run an application-shell command by its registry method name (newDrawing, save, ...).</summary>
    public virtual Task RunAppCommand(string method, object? args) => Task.CompletedTask;
}

/// <summary>Canvas-side renderer hooks (the reference Renderer).</summary>
public class EditorRenderer
{
    public virtual void SetSelection(IReadOnlySet<int> ids) { }
    public virtual void SetPreview(IReadOnlyList<Entity>? entities, Matrix2D? matrix = null) { }
    public virtual void SetDragMatrix(Matrix2D? matrix) { }
    public virtual void SetHidden(IReadOnlySet<int>? ids) { }
    public virtual void SetHover(int? id) { }
    public virtual void RebuildAll() { }
    public virtual void Invalidate() { }
}

/// <summary>Command-line / chrome hooks (the reference ui object).</summary>
public class EditorUi
{
    public virtual void Prompt(string? text, IReadOnlyList<PromptOption>? options = null, string? defaultLabel = null) { }
    public virtual void Log(string text, string kind = "info") { }
    public virtual void Coords(double x, double y, Pt? basePoint = null) { }
    public virtual string Input() => "";
    public virtual void SetInput(string text) { }
    public virtual void Status() { }
    public virtual void ContextMenu(double x, double y, IReadOnlyList<MenuEntry>? items) { }
    public virtual void Toast(string message) { }
    public virtual void ViewChanged() { }
    public virtual void CommandChanged(CommandDef? def) { }
    public virtual void SelectionChanged() { }
    public virtual void EditEntity(int id) { }
    public virtual bool FinishTextEditor() => false;
    public virtual Task<string?> EditText(TextEditOptions opts) => Task.FromResult<string?>(null);
    public virtual void ShowHatchPanel(HatchSettings? settings, Action? refreshPreview) { }
    public virtual (double Left, double Top, double Right, double Bottom)? ViewInsets() => null;
    public virtual double UcsLift() => 0;
    public virtual void Panning(bool on) { }
    /// <summary>Block chooser panel; null when the shell has none (the command asks for a name instead).</summary>
    public virtual Task<string?>? ChooseBlock() => null;

    /// <summary>Marshal to the next frame / UI thread (requestAnimationFrame).</summary>
    public virtual void Post(Action action) => action();
}

/// <summary>Overlay state built each frame for the overlay painter (see overlay.js).</summary>
public sealed class OverlayState
{
    public (double Sx, double Sy)? Cursor;
    public string CursorStyle = "both";
    public double CrossSize;
    public double Pickbox;
    public OverlaySnap? Snap;
    public List<TrackSeg> Tracks = new();
    public List<(double Sx, double Sy)> TrackPoints = new();
    public OverlayWindow? Window;
    public List<OverlayGrip> Grips = new();
    public double GripSize;
    public List<RubberSeg> Rubber = new();
    public List<OverlayReadout> Readouts = new();
    public OverlayTooltip? Tooltip;
    public (double Sx, double Sy)? Ucs;
}

public sealed class OverlaySnap
{
    public double Sx, Sy;
    public string Mode = "";
    public string? Label;
}

public sealed class OverlayWindow
{
    public double X1, Y1, X2, Y2;
    public bool Crossing;
}

public sealed class OverlayGrip
{
    public double Sx, Sy;
    public string State = "cold";
}

public sealed class RubberSeg
{
    public double X1, Y1, X2, Y2;
}

public sealed class OverlayReadout
{
    public double Sx, Sy;
    public string Text = "";
    public string? Align;
}

public sealed class OverlayTooltip
{
    public double Sx, Sy;
    public List<string> Lines = new();
}

public sealed class TrackSeg
{
    public double X1, Y1, X2, Y2;
}

public interface IOverlayPainter
{
    void Draw(OverlayState state);
}

/// <summary>Pointer / wheel input in canvas CSS pixels (the DOM events of the reference).</summary>
public sealed class PointerInfo
{
    public int PointerId;
    public string PointerType = "mouse";
    public int Button;
    public bool ShiftKey, CtrlKey;
    public double Sx, Sy;
    public double DeltaX, DeltaY;
    public int DeltaMode;
}

/// <summary>One pointer being tracked between down and up.</summary>
public sealed class PointerState
{
    public double Sx, Sy;
    public double Sx0, Sy0;
    public long T;
    public int Button;
    public string Type = "mouse";
    public bool MaybePan, Panned;
    public double Lx, Ly;
    public bool WindowStart, WindowDrag;
    public bool DragResolve, GripDrag;
}

public sealed class CursorState
{
    public double Sx = -1, Sy = -1;
    public double X, Y;
    public double Fx, Fy;
    public bool Inside;
}

public sealed class AcquiredPoint
{
    public double X, Y;
    public string Key = "";
    public List<(double X, double Y)> Dirs = new();
}

public sealed class WindowBox
{
    public double X1, Y1, X2, Y2;
    public bool Shift;
    public bool Crossing;
    public PointerState? Pointer;
}

public sealed class PanState
{
    public double Sx, Sy;
    public bool Moved;
    public int Id;
    public bool Mid;
}

public sealed class GestureState
{
    public double MidX, MidY;
    public double Dist;
}

public sealed class GripPress
{
    public double Sx, Sy;
    public long T;
}
