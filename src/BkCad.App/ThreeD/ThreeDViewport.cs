// The 3D view of the 3D workspace: hosts the software renderer and
// ports the camera, picking and overlay drawing that viewport.ts does over
// WebGL (orbit, pan, zoom, standard views, hover and selection).

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Render;

namespace BkCad.App.ThreeD;

/// <summary>A pointer event in viewport pixels, with the view ray (viewport.ts VPEvent).</summary>
internal sealed class VPEvent
{
    public double X, Y;
    public int Button;
    public bool Shift, Ctrl, Alt;
    public Vec3 RayO, RayD;
    public string PointerType = "mouse";
    /// <summary>"pointerdown" | "pointermove" | "pointerup" | "pointercancel".</summary>
    public string NativeType = "pointermove";
}

internal sealed class ThreeDViewport : Control
{
    private enum GestureKind { None, Pending, Orbit, Pan, Zoom }

    private sealed class PlaneVis
    {
        public string Key = "";
        public SelItem Item = null!;
        public Frame Frame;
        public double Half;
    }

    private const int DRAG_PX = 4;
    private static readonly PickFilter AllPick = new() { Face = true, Edge = true, Vertex = true, Plane = true };
    private static readonly List<SelItem> NoItems = new();

    private ThreeDSession session;
    private Action? selectionOff;
    private readonly Renderer renderer;
    private readonly System.Windows.Forms.Timer loop = new() { Interval = 16 };
    private readonly System.Windows.Forms.Timer rehover = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer settle = new() { Interval = 150 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<PlaneVis> planes = new();
    private readonly List<CameraState> history = new();
    private System.Windows.Media.Imaging.WriteableBitmap? buffer;
    private int bufW, bufH;
    private bool renderLogDirty, renderLogWatchState;
    private string renderLogKey = "";

    private GestureKind kind = GestureKind.None;
    private double gx, gy, gox, goy;
    private int gbutton;
    private Vec3 pivot;
    private Point pointer = new(-1, -1);
    private bool pointerIn;
    private long wheelT = -100000;
    private double wheelX = -1000, wheelY = -1000;
    private double originPx;
    private VPEvent? pendingEv;
    private double[] selectionColor = { 0.184, 0.486, 0.965 };
    // Set from the paint path, read by the pump's camera callback when it redraws the marker at a new
    // zoom, which is the only reason it is not a local of DrawOrigin.
    private volatile bool originSel;
    private readonly Action repaint;
    private readonly Action cameraWork;

    public bool ShowPlanes;
    public bool ShowOrigin = true;
    public bool ShowPmi = true;
    public bool InvertZoom;
    private PmiModel? pmiSource;
    private PmiModel? pmiWorldModel;
    private Quat pmiRotation = Quat.Identity;
    private Vec3 pmiOffset;
    private double pmiScale = 1;
    private int pmiColorKey;
    private bool pmiValid;
    private bool pmiBatchesApplied;
    private LineBatch? pmiLineBatch;
    private TriBatch? pmiTriBatch;
    /// <summary>The point last picked in the view.</summary>
    public Vec3? LastPoint { get; private set; }

    // Workspace hooks (app.pickFilter, extraHighlights, basePlaneVisible).
    public Func<PickFilter>? FilterOf;
    public Func<List<SelItem>?>? ExtraHighlightsOf;
    public Func<bool>? DimOthersOf;
    public Func<BasePlane, bool>? BasePlaneVisibleOf;

    /// <summary>Paints the HUD, triad and start card over the 3D view, in CSS pixels.</summary>
    public Action<UiGraphics, float, float>? PaintOverlay;
    /// <summary>Pointer events over the overlay (CSS pixels); true when the overlay consumed them.</summary>
    public Func<float, float, bool>? OverlayDown;
    public Func<float, float, bool>? OverlayMove;
    public Action<float, float>? OverlayUp;
    public Action? OverlayLeave;

    public Renderer Renderer => renderer;
    public Camera Camera => renderer.Camera;

    /// <summary>A view gesture (orbit, pan, zoom) changed the camera.</summary>
    public event Action? CameraMoved;
    /// <summary>Right click on the view: the item under the cursor (if any), the screen point and the event.</summary>
    public event Action<SelItem?, Point, VPEvent>? ContextRequested;
    /// <summary>Left click on a picked item.</summary>
    public event Action<SelItem?, VPEvent>? Clicked;

    public ThreeDViewport(ThreeDSession session)
    {
        this.session = session;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.Opaque | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = Loc.T("3D view");

        renderer = new Renderer(ThreeDTheme.Build());
        selectionColor = renderer.Theme.Selection;
        renderer.Now = NowMs;
        renderer.Camera.Now = NowMs;
        renderer.OnCamera = OnCameraMoved;
        renderer.OnFrame = FrameDone;
        renderer.RenderRequested = () => { if (!renderer.PumpActive && IsHandleCreated) ArmLoop(); };
        repaint = Invalidate;
        cameraWork = HostCameraWork;
        renderer.SuperSample = 2;
        renderer.FxaaInteractive = true;
        // Frames cost 2 to 13 ms and this control's input is what they used to delay: the engine draws
        // on its own thread and this paints the published buffer. BKCAD_THREAD=0 puts them back here.
        renderer.StartPump();

        loop.Tick += (_, _) => Tick();
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (kind == GestureKind.None && !renderer.Camera.Animating)
            {
                renderer.SetInteractive(false);
                LogInteraction();
            }
        };
        rehover.Tick += (_, _) =>
        {
            rehover.Stop();
            if (pointerIn && kind == GestureKind.None && !renderer.Camera.Animating)
            {
                var s = ChromeStyle.Scale(this);
                QueueHover(pointer.X / s, pointer.Y / s);
            }
        };

        selectionOff = session.Selection.On(hoverOnly =>
        {
            RefreshStates(hoverOnly);
            if (!hoverOnly) ContextChanged?.Invoke();
        });
    }

    /// <summary>Points the view at another window's session; the selection subscription follows it.</summary>
    public void SetSession(ThreeDSession next)
    {
        if (ReferenceEquals(session, next)) return;
        this.session = next;
        selectionOff?.Invoke();
        selectionOff = session.Selection.On(hoverOnly =>
        {
            RefreshStates(hoverOnly);
            if (!hoverOnly) ContextChanged?.Invoke();
        });
        LastPoint = null;
        rehover.Stop();
    }

    /// <summary>Notifies the workspace that selection (not only hover) changed.</summary>
    public event Action? ContextChanged;

    private double NowMs() => clock.Elapsed.TotalMilliseconds;

    /// <summary>Runs on this control's thread, from either the paint path or the render pump. Posting
    /// rather than invoking keeps the pump from waiting on the UI thread it is about to wake anyway,
    /// and the catch is the window being torn down while a frame was in flight.</summary>
    private void Post(Action a)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(a);
            else a();
        }
        catch (Exception e) { if (e is not ObjectDisposedException and not InvalidOperationException) throw; }
    }

    /// <summary>The pump finished a frame: repaint from the buffer it published, and write the
    /// render diagnostics once the final model is on screen and again when the GPU state settles.</summary>
    private void FrameDone() => Post(LogRender);

    private void LogRender()
    {
        repaint();
        if (!renderLogDirty && !renderLogWatchState) return;
        var d = renderer.DiagnosticsSnapshot();
        if (d.Partial) return;
        if (d.Triangles <= 0)
        {
            renderLogDirty = false;
            renderLogWatchState = false;
            return;
        }
        renderLogDirty = false;
        var key = d.ModelGeneration + ":" + d.BackendState;
        if (key == renderLogKey) return;
        renderLogKey = key;
        renderLogWatchState = d.BackendState == "pending";
        AppLog.Info(d.ToLogLine());
    }

    private void LogInteraction()
    {
        if (renderer.TakeInteractionDiagnostics() is { } stats) AppLog.Info(stats.ToLogLine());
    }

    private void ArmLoop()
    {
        if (!loop.Enabled) loop.Enabled = true;
    }

    private void BeginInteraction()
    {
        // Once the user moves the camera, a later build result keeps their view instead of refitting.
        session.FitPending = false;
        renderer.SetInteractive(true);
        settle.Stop();
        settle.Start();
    }

    private void ScheduleSettle()
    {
        if (!renderer.Interactive) return;
        settle.Stop();
        settle.Start();
    }

    private void Tick()
    {
        if (!IsHandleCreated || IsDisposed) { loop.Enabled = false; return; }
        // The pump ticks the camera and draws; this timer only owns the interactive downscale while an
        // animation runs, and asks for the frames.
        if (renderer.Camera.Animating) BeginInteraction();
        if (renderer.PumpActive) renderer.RequestRender();
        else renderer.Frame(NowMs());
        if (!renderer.Camera.Animating && !renderer.Dirty && kind == GestureKind.None) loop.Enabled = false;
    }

    public void ApplyTheme()
    {
        var t = ThreeDTheme.Build();
        selectionColor = t.Selection;
        renderer.Theme = t;
        renderer.RequestRender();
        RefreshOverlays();
    }

    // ---- model and overlay synchronisation ----

    internal bool ShowingCache { get; private set; }

    internal void ShowCache(AssemblyModel.DisplayPreview preview, bool keepView = false)
    {
        ShowingCache = true;
        SetLoading(true);
        var cam = renderer.Camera;
        cam.StopAnimation();
        renderer.SetModel(preview.Mesh, preview.Colors.Length / 4, preview.EdgeCount, isPartial: true);
        renderer.SetFaceColors(preview.Colors);
        cam.SceneRadius = Math.Max(100, ModelRadius() * 2);
        if (!keepView || (session.FitPending && session.Bbox == null))
            cam.SetState(cam.FitState(ModelCenter(), ModelRadius(), Camera.Views[ViewNames.Trimetric]));
        if (keepView && cam.Width > 1 && cam.Height > 1) session.FitPending = false;
        renderer.RequestRender();
    }

    /// <summary>Drops the displayed model without touching the pending fit (the document is rebuilding).</summary>
    public void ClearModel()
    {
        ShowingCache = false;
        renderer.SetModel(null, 0, 0);
        renderer.Camera.SceneRadius = 100;
        RefreshStates();
        renderer.RequestRender();
    }

    public void SyncModel() => SyncModel(settleFit: true);

    /// <summary>Syncs the model; with settleFit false (a build still in progress) the view fits the parts
    /// finished so far but the pending fit stays pending for the final result.</summary>
    public void SyncModel(bool settleFit, bool isPartial = false)
    {
        ShowingCache = false;
        renderer.SetModel(session.Mesh, session.Faces.Count, session.Edges.Count, isPartial);
        if (!isPartial)
        {
            renderLogDirty = true;
            renderLogWatchState = false;
        }
        var b = session.Bbox;
        var diag = b != null
            ? Math.Sqrt((b.Max.X - b.Min.X) * (b.Max.X - b.Min.X) + (b.Max.Y - b.Min.Y) * (b.Max.Y - b.Min.Y) + (b.Max.Z - b.Min.Z) * (b.Max.Z - b.Min.Z))
            : 100;
        renderer.Camera.SceneRadius = Math.Max(diag, 100);
        ApplyModelColor();
        if (session.FitPending && renderer.Camera.Width > 1 && renderer.Camera.Height > 1)
        {
            if (settleFit) session.FitPending = false;
            if (session.Bbox != null || renderer.Camera.SceneBounds != null) ZoomToFit(false, false);
        }
        RefreshStates();
        renderer.RequestRender();
    }

    public void ApplyModelColor()
    {
        var c = session.Store.Doc.Color;
        renderer.ModelColor = string.IsNullOrEmpty(c) ? null : BkCad.ThreeD.Platform.Theme.ParseColor(c);
        ApplyFaceColors();
        renderer.RequestRender();
    }

    /// <summary>Feeds each face's colour: the file's own, the Appearance colour of the whole part, or
    /// the Appearance colour of its assembly component or sub-assembly (see FaceColors).</summary>
    private void ApplyFaceColors()
    {
        renderer.SetFaceColors(FaceColors.Resolve(session.Store.Doc, session.Assembly, session.Faces));
    }

    public void RefreshStates(bool hoverOnly = false)
    {
        var faces = new byte[session.Faces.Count];
        var edges = new byte[session.Edges.Count];
        void Mark(SelItem? it, byte bit)
        {
            if (it == null) return;
            if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < faces.Length) faces[it.Index] |= bit;
            if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < edges.Length) edges[it.Index] |= bit;
        }
        foreach (var it in session.Selection.Items) Mark(it, Renderer.STATE_SELECTED);
        Mark(session.Selection.Hover, Renderer.STATE_HOVER);
        foreach (var it in ExtraHighlights()) Mark(it, Renderer.STATE_SELECTED);
        if (DimOthersOf?.Invoke() == true)
        {
            for (var i = 0; i < faces.Length; i++)
                if ((faces[i] & Renderer.STATE_SELECTED) == 0) faces[i] |= Renderer.STATE_DIMMED;
            for (var i = 0; i < edges.Length; i++)
                if ((edges[i] & Renderer.STATE_SELECTED) == 0) edges[i] |= Renderer.STATE_DIMMED;
        }
        renderer.SetStates(faces, edges);
        DrawVertices();
        DrawReferenceGeometry(hoverOnly);
    }

    private List<SelItem> ExtraHighlights() => ExtraHighlightsOf?.Invoke() ?? NoItems;

    // Selection boxes list faces and edges by object reference; the view keeps
    // them apart the way the reference does, by their full serialized content.
    private static bool SameItemJson(SelItem? a, SelItem? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return JsonSerializer.Serialize(a, ThreeDJson.Options) == JsonSerializer.Serialize(b, ThreeDJson.Options);
    }

    private static bool SameRef(PlaneRef? a, PlaneRef? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return JsonSerializer.Serialize(a, ThreeDJson.Options) == JsonSerializer.Serialize(b, ThreeDJson.Options);
    }

    public void RehoverSoon()
    {
        if (!pointerIn) return;
        rehover.Stop();
        rehover.Start();
    }

    public void RefreshOverlays() => DrawReferenceGeometry(false);

    /// <summary>
    /// A rebuild takes seconds, and an idle frame at full supersampling costs the
    /// UI thread a quarter of its time repainting the body that is about to be
    /// replaced, on the same cores the kernel is meshing on.
    /// </summary>
    public void SetLoading(bool loading)
    {
        if (IsDisposed) return;
        var ss = loading ? 1 : 2;
        if (renderer.SuperSample == ss) return;
        renderer.SuperSample = ss;
        Invalidate();
    }

    /// <summary>Planes and origin.</summary>
    private void DrawReferenceGeometry(bool hoverOnly)
    {
        DrawPlanes();
        originSel = session.Selection.Has(SelItem.Origin()) || session.Selection.Hover?.Kind == SelKinds.Origin;
        DrawOrigin();
        DrawPmi();
        DrawMeasureAnnotations();
        renderer.RequestRender();
    }

    private void DrawMeasureAnnotations()
    {
        var annotations = session.Store.Doc.MeasureAnnotations;
        if (annotations is not { Count: > 0 })
        {
            renderer.SetLines("measureAnnotations", null);
            renderer.SetPoints("measureAnnotations", null);
            return;
        }
        var linePos = new List<float>();
        var lineCol = new List<byte>();
        var pointPos = new List<float>();
        var pointCol = new List<byte>();
        static void AddPoint(List<float> pos, List<byte> col, Vec3 p)
        {
            pos.Add((float)p.X); pos.Add((float)p.Y); pos.Add((float)p.Z);
            col.Add(240); col.Add(130); col.Add(30); col.Add(255);
        }
        static void AddColor(List<byte> col)
        {
            col.Add(240); col.Add(130); col.Add(30); col.Add(255);
        }
        foreach (var annotation in annotations)
        {
            if (annotation is null || !annotation.IsValid) continue;
            AddPoint(pointPos, pointCol, annotation.A);
            if (Vec.Dist(annotation.A, annotation.B) <= 1e-9) continue;
            AddPoint(pointPos, pointCol, annotation.B);
            linePos.Add((float)annotation.A.X); linePos.Add((float)annotation.A.Y); linePos.Add((float)annotation.A.Z);
            linePos.Add((float)annotation.B.X); linePos.Add((float)annotation.B.Y); linePos.Add((float)annotation.B.Z);
            AddColor(lineCol);
        }
        renderer.SetLines("measureAnnotations", linePos.Count > 0
            ? new LineBatch
            {
                Positions = linePos.ToArray(),
                Colors = lineCol.ToArray(),
                Width = 2,
                Depth = "always",
                Order = 19,
            }
            : null);
        var pointCount = pointPos.Count / 3;
        var style = new float[pointCount * 2];
        for (var i = 0; i < pointCount; i++)
        {
            style[i * 2] = 6;
            style[i * 2 + 1] = 1;
        }
        renderer.SetPoints("measureAnnotations", pointCount > 0
            ? new PointBatch
            {
                Positions = pointPos.ToArray(),
                Colors = pointCol.ToArray(),
                SizeStyle = style,
                Depth = "always",
                Order = 19,
            }
            : null);
    }

    private void DrawPmi()
    {
        var source = ShowPmi ? session.Pmi : null;
        if (source == null || source.IsEmpty)
        {
            pmiSource = null;
            pmiWorldModel = null;
            pmiValid = false;
            pmiLineBatch = null;
            pmiTriBatch = null;
            if (pmiBatchesApplied)
            {
                renderer.SetLines("pmi", null);
                renderer.SetTris("pmi", null);
                pmiBatchesApplied = false;
            }
            return;
        }
        var import = session.PmiImport();
        var rotation = import?.Rotation is { } q ? Vec.QNormalize(q) : Quat.Identity;
        var offset = import?.Offset ?? Vec3.Zero;
        var scale = PartTransform.ScaleOf(import);
        var warning = ThreeDTheme.Color("--warning");
        var colorKey = (warning.ToArgb() & 0x00FFFFFF) | unchecked((int)0xFF000000);
        var same = pmiValid && ReferenceEquals(pmiSource, source)
            && pmiRotation == rotation && pmiOffset == offset && pmiScale == scale && pmiColorKey == colorKey;
        if (!same)
        {
            pmiSource = source;
            pmiRotation = rotation;
            pmiOffset = offset;
            pmiScale = scale;
            pmiColorKey = colorKey;
            pmiValid = true;
            pmiWorldModel = source.Transformed(rotation, offset, scale);
            var lineColors = new byte[pmiWorldModel.Lines.Length / 6 * 4];
            var triColors = new byte[pmiWorldModel.Tris.Length / 3 * 4];
            var lr = warning.R;
            var lg = warning.G;
            var lb = warning.B;
            for (var i = 0; i < lineColors.Length; i += 4)
            {
                lineColors[i] = lr;
                lineColors[i + 1] = lg;
                lineColors[i + 2] = lb;
                lineColors[i + 3] = 255;
            }
            for (var i = 0; i < triColors.Length; i += 4)
            {
                triColors[i] = lr;
                triColors[i + 1] = lg;
                triColors[i + 2] = lb;
                triColors[i + 3] = 190;
            }
            pmiLineBatch = pmiWorldModel.Lines.Length > 0
                ? new LineBatch
                {
                    Positions = pmiWorldModel.Lines, Colors = lineColors, Width = 1.6, Depth = "test",
                    Order = 1, Clip = false, Bias = 1e-4,
                }
                : null;
            pmiTriBatch = pmiWorldModel.Tris.Length > 0
                ? new TriBatch { Positions = pmiWorldModel.Tris, Colors = triColors, Depth = "test", Order = 1 }
                : null;
            pmiBatchesApplied = false;
        }
        if (!pmiBatchesApplied)
        {
            renderer.SetLines("pmi", pmiLineBatch);
            renderer.SetTris("pmi", pmiTriBatch);
            pmiBatchesApplied = true;
        }
    }

    private void PaintPmiLabels(UiGraphics g, float width, float height)
    {
        var model = ShowPmi ? pmiWorldModel : null;
        if (model == null || model.Texts.Count == 0) return;
        var vp = renderer.Camera.ViewProj();
        var font = ChromeStyle.Ui(12f, true);
        var fg = ThreeDTheme.Color("--warning");
        var bg = ThreeDTheme.Color("--panel", 225);
        var border = ThreeDTheme.Color("--border-strong", 210);
        const float padX = 4f;
        const float padY = 2f;
        foreach (var text in model.Texts)
        {
            if (string.IsNullOrWhiteSpace(text.Text)) continue;
            var p = text.Position;
            var clipW = vp[3] * p.X + vp[7] * p.Y + vp[11] * p.Z + vp[15];
            if (clipW <= 1e-6) continue;
            var (sx, sy, depth) = renderer.Camera.Project(p, vp);
            if (!double.IsFinite(sx) || !double.IsFinite(sy) || depth < -1 || depth > 1) continue;
            if (sx < -200 || sx > width + 200 || sy < -80 || sy > height + 80) continue;
            var label = text.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (label.Length == 0) continue;
            var ft = WpfText.Make(label, font, fg, g.PixelsPerDip, false, false, 0);
            var boxW = (float)ft.WidthIncludingTrailingWhitespace + padX * 2;
            var boxH = (float)ft.Height + padY * 2;
            var x = text.Align switch
            {
                "center" => (float)sx - boxW / 2,
                "right" => (float)sx - boxW,
                _ => (float)sx,
            };
            var y = (float)sy - boxH / 2;
            if (x > width || y > height || x + boxW < 0 || y + boxH < 0) continue;
            var rect = new RectangleF(x, y, boxW, boxH);
            ChromeStyle.Box(g, rect, 3f, bg, border, 1f);
            g.DrawText(ft, x + padX, y + padY);
        }
    }

    private void PaintMeasureAnnotations(UiGraphics g, float width, float height)
    {
        var doc = session.Store.Doc;
        var annotations = doc.MeasureAnnotations;
        if (annotations is not { Count: > 0 }) return;
        var vp = renderer.Camera.ViewProj();
        var camera = renderer.Camera;
        bool Project(Vec3 p, out float sx, out float sy)
        {
            sx = sy = 0;
            var clipW = vp[3] * p.X + vp[7] * p.Y + vp[11] * p.Z + vp[15];
            if (clipW <= 1e-6) return false;
            var (px, py, depth) = camera.Project(p, vp);
            if (!double.IsFinite(px) || !double.IsFinite(py) || depth < -1 || depth > 1) return false;
            sx = (float)px;
            sy = (float)py;
            return true;
        }
        var font = ChromeStyle.Ui(12f, true);
        var fg = ThreeDTheme.Color("--warning");
        var bg = ThreeDTheme.Color("--panel", 225);
        var border = ThreeDTheme.Color("--border-strong", 210);
        const float padX = 4f;
        const float padY = 2f;
        foreach (var annotation in annotations)
        {
            if (annotation is null || !annotation.IsValid) continue;
            var label = MeasureAnnotation.FormatLabel(annotation, doc);
            if (string.IsNullOrWhiteSpace(label)) continue;
            if (!Project(annotation.A, out var ax, out var ay) || !Project(annotation.B, out var bx, out var by)) continue;
            var ft = WpfText.Make(label, font, fg, g.PixelsPerDip, false, false, 0);
            var boxW = (float)ft.WidthIncludingTrailingWhitespace + padX * 2;
            var boxH = (float)ft.Height + padY * 2;
            var dx = bx - ax;
            var dy = by - ay;
            var length = MathF.Sqrt(dx * dx + dy * dy);
            float x, y;
            if (length >= 8f)
            {
                var nx = -dy / length;
                var ny = dx / length;
                // Keep the label on the upper (or right) side of its dimension line.
                if (ny > 0.001f || (MathF.Abs(ny) <= 0.001f && nx < 0))
                {
                    nx = -nx;
                    ny = -ny;
                }
                var offset = boxH / 2 + 5;
                x = (ax + bx) / 2 + nx * offset - boxW / 2;
                y = (ay + by) / 2 + ny * offset - boxH / 2;
            }
            else
            {
                var anchorX = (ax + bx) / 2;
                var anchorY = (ay + by) / 2;
                if (anchorX < -20 || anchorX > width + 20 || anchorY < -20 || anchorY > height + 20) continue;
                x = anchorX + 12;
                y = anchorY - boxH - 12;
                if (x + boxW > width - 2) x = anchorX - boxW - 12;
                if (y < 2) y = anchorY + 12;
                if (x < 2) x = 2;
                if (y < 2) y = 2;
                if (x + boxW > width - 2) x = Math.Max(2, width - boxW - 2);
                if (y + boxH > height - 2) y = Math.Max(2, height - boxH - 2);
                var endX = Math.Clamp(anchorX, x, x + boxW);
                var endY = Math.Clamp(anchorY, y, y + boxH);
                if (MathF.Abs(endX - anchorX) + MathF.Abs(endY - anchorY) > 0.5f)
                {
                    using var pen = new Pen(ThreeDTheme.Color("--warning", 190), 1.25f);
                    g.DrawLine(pen, anchorX, anchorY, endX, endY);
                }
            }
            if (x > width || y > height || x + boxW < 0 || y + boxH < 0) continue;
            var rect = new RectangleF(x, y, boxW, boxH);
            ChromeStyle.Box(g, rect, 3f, bg, border, 1f);
            g.DrawText(ft, x + padX, y + padY);
        }
    }

    private void DrawVertices()
    {
        var t = renderer.Theme;
        var pos = new List<float>();
        var col = new List<byte>();
        void Add(SelItem? it, double[] c)
        {
            if (it?.Kind != SelKinds.Vertex) return;
            pos.Add((float)it.P.X); pos.Add((float)it.P.Y); pos.Add((float)it.P.Z);
            col.Add((byte)Math.Round(c[0] * 255)); col.Add((byte)Math.Round(c[1] * 255)); col.Add((byte)Math.Round(c[2] * 255)); col.Add(255);
        }
        Add(session.Selection.Hover, t.Hover);
        foreach (var it in session.Selection.Items) Add(it, t.Selection);
        foreach (var it in ExtraHighlights()) Add(it, t.Selection);
        var n = pos.Count / 3;
        if (n == 0)
        {
            renderer.SetPoints("vertices", null);
            return;
        }
        var sizeStyle = new float[n * 2];
        for (var i = 0; i < n; i++) { sizeStyle[i * 2] = 9; sizeStyle[i * 2 + 1] = 1; }
        renderer.SetPoints("vertices", new PointBatch
        {
            Positions = pos.ToArray(), Colors = col.ToArray(), SizeStyle = sizeStyle, Depth = "always", Order = 6,
        });
    }

    private void DrawOrigin()
    {
        originPx = renderer.Camera.PixelSize;
        if (ShowOrigin)
        {
            var L = renderer.Camera.PixelSize * 34;
            var pos = new float[] { 0, 0, 0, (float)L, 0, 0, 0, 0, 0, 0, (float)L, 0, 0, 0, 0, 0, 0, (float)L };
            var cols = new byte[] { 211, 58, 44, 255, 44, 155, 69, 255, 47, 99, 214, 255 };
            renderer.SetLines("origin", new LineBatch { Positions = pos, Colors = cols, Width = 1.6, Depth = "always", Order = 5 });
            var sel = originSel;
            var c = sel
                ? new byte[] { (byte)Math.Round(selectionColor[0] * 255), (byte)Math.Round(selectionColor[1] * 255), (byte)Math.Round(selectionColor[2] * 255), 255 }
                : new byte[] { 200, 50, 40, 255 };
            renderer.SetPoints("origin", new PointBatch
            {
                Positions = new float[] { 0, 0, 0 }, Colors = c, SizeStyle = new float[] { 8, 2 }, Depth = "always", Order = 5,
            });
        }
        else
        {
            renderer.SetLines("origin", null);
            renderer.SetPoints("origin", null);
        }
    }

    private void DrawPlanes()
    {
        planes.Clear();
        var b = session.Bbox;
        var diag = b != null
            ? Math.Sqrt((b.Max.X - b.Min.X) * (b.Max.X - b.Min.X) + (b.Max.Y - b.Min.Y) * (b.Max.Y - b.Min.Y) + (b.Max.Z - b.Min.Z) * (b.Max.Z - b.Min.Z))
            : 0;
        var radius = b != null ? Math.Max(20, diag * 0.6) : 40;
        var center = b != null ? new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2) : Vec3.Zero;
        static Frame OnPlane(Frame fr, Vec3 c)
        {
            var d = Vec.Dot(Vec.Sub(c, fr.O), fr.N);
            return fr with { O = Vec.Sub(c, Vec.Scale(fr.N, d)) };
        }
        var hover = session.Selection.Hover;
        var extra = ExtraHighlights();
        bool IsShown(SelItem it) => session.Selection.Has(it) || (hover != null && SameItemJson(hover, it)) || extra.Any(x => SameItemJson(x, it));
        double[] PlaneColor(SelItem item)
        {
            if (session.Selection.Has(item) || extra.Any(x => x.Kind == SelKinds.Plane && item.Kind == SelKinds.Plane && SameRef(x.Ref, item.Ref)))
                return selectionColor;
            if (hover != null && SameItemJson(hover, item)) return renderer.Theme.Hover;
            return new double[] { 0.44, 0.6, 0.88 };
        }
        foreach (var k in new[] { BasePlane.front, BasePlane.top, BasePlane.right })
        {
            var item = SelItem.Plane(PlaneRef.OfBase(k));
            var wanted = ShowPlanes || IsShown(item) || (BasePlaneVisibleOf?.Invoke(k) ?? false);
            if (wanted)
                planes.Add(new PlaneVis { Key = k.ToString(), Item = item, Frame = OnPlane(Planes.BASE_FRAMES[k], center), Half = radius });
        }

        var triPos = new List<float>();
        var triCol = new List<byte>();
        var linePos = new List<float>();
        var lineCol = new List<byte>();
        foreach (var p in planes)
        {
            var f = p.Frame;
            var s = p.Half;
            var c = new[]
            {
                Vec.ToWorld(f, new Vec2(-s, -s)), Vec.ToWorld(f, new Vec2(s, -s)),
                Vec.ToWorld(f, new Vec2(s, s)), Vec.ToWorld(f, new Vec2(-s, s)),
            };
            var col = PlaneColor(p.Item);
            var selected = col[0] != 0.44;
            foreach (var i in new[] { 0, 1, 2, 0, 2, 3 })
            {
                triPos.Add((float)c[i].X); triPos.Add((float)c[i].Y); triPos.Add((float)c[i].Z);
                triCol.Add((byte)Math.Round(col[0] * 255)); triCol.Add((byte)Math.Round(col[1] * 255)); triCol.Add((byte)Math.Round(col[2] * 255));
                triCol.Add(selected ? (byte)46 : (byte)26);
            }
            for (var i = 0; i < 4; i++)
            {
                var a = c[i];
                var bb = c[(i + 1) % 4];
                linePos.Add((float)a.X); linePos.Add((float)a.Y); linePos.Add((float)a.Z);
                linePos.Add((float)bb.X); linePos.Add((float)bb.Y); linePos.Add((float)bb.Z);
                lineCol.Add((byte)Math.Round(col[0] * 255)); lineCol.Add((byte)Math.Round(col[1] * 255)); lineCol.Add((byte)Math.Round(col[2] * 255)); lineCol.Add(255);
            }
        }
        renderer.SetTris("planes", triPos.Count > 0 ? new TriBatch { Positions = triPos.ToArray(), Colors = triCol.ToArray(), Depth = "test", Order = 0 } : null);
        renderer.SetLines("planes", linePos.Count > 0 ? new LineBatch
        {
            Positions = linePos.ToArray(), Colors = lineCol.ToArray(), Width = 1.2, Depth = "test", Order = 0, Clip = false,
        } : null);
    }

    /// <summary>What zoom to fit and the standard views frame: the solid and visible PMI, or what the view shows without them.</summary>
    private SceneBoundingSphere? FitSphere()
    {
        var b = session.Bbox;
        if (PmiWorldBox() is { } pmi)
        {
            b = b == null
                ? new BBox { Min = pmi.Min, Max = pmi.Max }
                : new BBox
                {
                    Min = new Vec3(Math.Min(b.Min.X, pmi.Min.X), Math.Min(b.Min.Y, pmi.Min.Y), Math.Min(b.Min.Z, pmi.Min.Z)),
                    Max = new Vec3(Math.Max(b.Max.X, pmi.Max.X), Math.Max(b.Max.Y, pmi.Max.Y), Math.Max(b.Max.Z, pmi.Max.Z)),
                };
        }
        if (b == null) return renderer.Camera.SceneBounds;
        var center = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        var radius = Math.Sqrt((b.Max.X - b.Min.X) * (b.Max.X - b.Min.X) + (b.Max.Y - b.Min.Y) * (b.Max.Y - b.Min.Y) + (b.Max.Z - b.Min.Z) * (b.Max.Z - b.Min.Z)) / 2;
        return new SceneBoundingSphere(center, radius);
    }

    private BBox? PmiWorldBox()
    {
        var source = ShowPmi ? session.Pmi : null;
        if (source == null || source.IsEmpty) return null;
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        var any = false;
        void Add(double x, double y, double z)
        {
            any = true;
            minX = Math.Min(minX, x); minY = Math.Min(minY, y); minZ = Math.Min(minZ, z);
            maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); maxZ = Math.Max(maxZ, z);
        }
        var lines = source.Lines;
        for (var i = 0; i + 2 < lines.Length; i += 3) Add(lines[i], lines[i + 1], lines[i + 2]);
        var tris = source.Tris;
        for (var i = 0; i + 2 < tris.Length; i += 3) Add(tris[i], tris[i + 1], tris[i + 2]);
        foreach (var t in source.Texts) Add(t.Position.X, t.Position.Y, t.Position.Z);
        if (!any) return null;
        var import = session.PmiImport();
        var rotation = import?.Rotation is { } q ? Vec.QNormalize(q) : Quat.Identity;
        var offset = import?.Offset ?? Vec3.Zero;
        var scale = PartTransform.ScaleOf(import);
        if (PartTransform.IsIdentity(rotation) && offset == Vec3.Zero && PartTransform.IsUnitScale(scale))
            return new BBox { Min = new Vec3(minX, minY, minZ), Max = new Vec3(maxX, maxY, maxZ) };
        double wxMin = double.MaxValue, wyMin = double.MaxValue, wzMin = double.MaxValue;
        double wxMax = double.MinValue, wyMax = double.MinValue, wzMax = double.MinValue;
        for (var k = 0; k < 8; k++)
        {
            var p = new Vec3((k & 1) == 0 ? minX : maxX, (k & 2) == 0 ? minY : maxY, (k & 4) == 0 ? minZ : maxZ);
            var moved = Vec.Add(Vec.QRotate(rotation, p * scale), offset);
            wxMin = Math.Min(wxMin, moved.X); wyMin = Math.Min(wyMin, moved.Y); wzMin = Math.Min(wzMin, moved.Z);
            wxMax = Math.Max(wxMax, moved.X); wyMax = Math.Max(wyMax, moved.Y); wzMax = Math.Max(wzMax, moved.Z);
        }
        return new BBox { Min = new Vec3(wxMin, wyMin, wzMin), Max = new Vec3(wxMax, wyMax, wzMax) };
    }

    public Vec3 ModelCenter() => FitSphere()?.Center ?? renderer.Camera.Target;

    public double ModelRadius()
    {
        var r = FitSphere()?.Radius ?? 0;
        return r > 0 ? Math.Max(r, 1e-3) : 50;
    }

    private static bool SameView(CameraState a, CameraState b) =>
        a.Ortho == b.Ortho && a.Distance == b.Distance && Vec.Dist(a.Target, b.Target) < 1e-9
        && Math.Abs(a.Rot.X * b.Rot.X + a.Rot.Y * b.Rot.Y + a.Rot.Z * b.Rot.Z + a.Rot.W * b.Rot.W) > 1 - 1e-9;

    public void PushHistory()
    {
        // Mid-animation, the view being left is the one the camera was heading to.
        var now = renderer.Camera.Goal();
        if (history.Count > 0 && SameView(history[^1], now)) return;
        history.Add(now);
        if (history.Count > 30) history.RemoveAt(0);
    }

    public void ClearHistory() => history.Clear();

    /// <summary>The view history of the window being left, to be put back on return.</summary>
    public List<CameraState> SaveHistory() => new(history);

    public void RestoreHistory(List<CameraState> saved)
    {
        history.Clear();
        history.AddRange(saved);
        if (history.Count > 30) history.RemoveRange(0, history.Count - 30);
    }

    public void PreviousView()
    {
        var cam = renderer.Camera;
        var now = cam.Goal();
        CameraState? s = null;
        while (history.Count > 0)
        {
            var c = history[^1];
            history.RemoveAt(history.Count - 1);
            if (!SameView(c, now)) { s = c; break; }
        }
        if (s == null) return;
        // A view left in orthographic, seen now in perspective: framed at the surface
        // in the middle as when switching projection.
        if (s.Ortho && !cam.Ortho)
        {
            cam.SetState(s);
            TogglePerspective();
            return;
        }
        // Orientation, position and zoom go back; the projection is a display setting and stays.
        cam.AnimateTo(s with { Ortho = cam.Ortho });
    }

    public void SetView(string name, bool animate = true, bool remember = true)
    {
        if (!Camera.Views.TryGetValue(name, out var rot)) return;
        if (remember) PushHistory();
        var st = renderer.Camera.FitState(ModelCenter(), ModelRadius(), rot);
        if (animate) renderer.Camera.AnimateTo(st);
        else renderer.Camera.SetState(st);
    }

    public void ZoomToFit(bool animate = true, bool remember = true)
    {
        if (remember) PushHistory();
        var st = renderer.Camera.FitState(ModelCenter(), ModelRadius());
        if (animate) renderer.Camera.AnimateTo(st);
        else renderer.Camera.SetState(st);
    }

    public void NormalTo(Frame fr, bool animate = true)
    {
        PushHistory();
        var rot = Camera.NormalTo(fr.N, fr.X);
        var center = session.Bbox != null ? ModelCenter() : fr.O;
        var proj = Vec.Sub(center, Vec.Scale(fr.N, Vec.Dot(Vec.Sub(center, fr.O), fr.N)));
        var st = renderer.Camera.FitState(proj, ModelRadius(), rot);
        if (animate) renderer.Camera.AnimateTo(st);
        else renderer.Camera.SetState(st);
    }

    public void TogglePerspective()
    {
        var cam = renderer.Camera;
        if (cam.Ortho && !cam.Animating)
        {
            var p = renderer.Pick(cam.Width / 2, cam.Height / 2, new PickWant(Face: true, Edge: false, Vertex: false), 0)?.Point;
            if (p is Vec3 pt) cam.Target = Vec.Add(cam.Target, Vec.Scale(cam.Back, Vec.Dot(Vec.Sub(pt, cam.Target), cam.Back)));
        }
        cam.Ortho = !cam.Ortho;
        cam.OnChange();
    }

    public void ZoomBy(double f)
    {
        var cam = renderer.Camera;
        FocusZoomAt(cam.Width / 2, cam.Height / 2);
        cam.ZoomAt(f, cam.Width / 2, cam.Height / 2);
    }

    public void RotateView(string axis, double angle)
    {
        var cam = renderer.Camera;
        var st = cam.Goal();
        var tmp = new Camera();
        tmp.SetState(st);
        var a = axis == "right" ? tmp.Right : axis == "up" ? tmp.Up : tmp.Back;
        tmp.RotateAbout(Vec.QAxisAngle(a, angle), ModelCenter());
        cam.AnimateTo(tmp.State() with { Ortho = st.Ortho }, 180);
    }

    // ---- picking ----

    /// <summary>Picks model geometry and visible reference geometry under the cursor.</summary>
    public SelItem? PickItem(double x, double y, PickFilter? f = null)
    {
        if (ShowingCache) return null;
        f ??= FilterOf?.Invoke() ?? AllPick;
        var want = new PickWant(f.Face, f.Edge, f.Vertex);
        var hit = want.Face || want.Edge || want.Vertex ? renderer.Pick(x, y, want) : null;
        var item = ItemFromHit(x, y, f, hit);
        LastPoint = hit?.Point;
        return item;
    }

    /// <summary>Combines a renderer pick with tests for planes and the origin.</summary>
    private SelItem? ItemFromHit(double x, double y, PickFilter f, PickHit? hit)
    {
        var cam = renderer.Camera;
        var ray = cam.Ray(x, y);
        // A face that may not be picked still hides the planes behind it.
        var hitDist = hit?.Point is Vec3 hp ? Vec.Dot(Vec.Sub(hp, ray.O), ray.D) : double.PositiveInfinity;
        if (hit != null && hit.Kind == "face" && f.PlanarOnly
            && (hit.Index < 0 || hit.Index >= session.Faces.Count || session.Faces[hit.Index].Normal == null)) hit = null;
        if (hit != null && f.RadiusOnly)
        {
            if (hit.Kind == "face" && (hit.Index < 0 || hit.Index >= session.Faces.Count
                || session.Faces[hit.Index].Radius is not double fr || fr == 0)) hit = null;
            else if (hit.Kind == "edge" && (hit.Index < 0 || hit.Index >= session.Edges.Count
                || session.Edges[hit.Index].Radius is not double er || er == 0)) hit = null;
        }
        if (hit != null && hit.Kind == "edge" && f.LinearOnly
            && (hit.Index < 0 || hit.Index >= session.Edges.Count || session.Edges[hit.Index].Dir == null)) hit = null;
        // Origin and axes first: tiny targets.
        if (f.Plane && ShowOrigin)
        {
            var o = cam.Project(Vec3.Zero);
            if (Math.Sqrt((o.X - x) * (o.X - x) + (o.Y - y) * (o.Y - y)) < 9) return SelItem.Origin();
        }
        if (f.Plane && planes.Count > 0)
        {
            double bestT = double.PositiveInfinity;
            SelItem? best = null;
            foreach (var p in planes)
            {
                var t = Vec.RayPlaneT(p.Frame, ray.O, ray.D);
                if (t == null || t < 0) continue;
                var w = Vec.Add(ray.O, Vec.Scale(ray.D, t.Value));
                var d = Vec.Sub(w, p.Frame.O);
                if (Math.Abs(Vec.Dot(d, p.Frame.X)) > p.Half || Math.Abs(Vec.Dot(d, p.Frame.Y)) > p.Half) continue;
                // Prefer planes seen edge-on less; only take them when in front of the model.
                if (t < bestT && t < hitDist + 1e-6) { best = p.Item; bestT = t.Value; }
            }
            if (best != null) return best;
        }
        if (hit == null) return null;
        if (hit.Kind == "face") return SelItem.Face(hit.Index, hit.Index >= 0 && hit.Index < session.Faces.Count ? session.Faces[hit.Index].Name : "");
        if (hit.Kind == "edge") return SelItem.Edge(hit.Index, hit.Index >= 0 && hit.Index < session.Edges.Count ? session.Edges[hit.Index].Name : "");
        if (hit.Kind == "vertex")
        {
            var v = session.Mesh?.Vertices;
            if (v == null || hit.Index < 0 || hit.Index * 3 + 2 >= v.Length) return null;
            return SelItem.Vertex(new Vec3(v[hit.Index * 3], v[hit.Index * 3 + 1], v[hit.Index * 3 + 2]));
        }
        return null;
    }

    private void UpdateHover(double x, double y)
    {
        session.Selection.SetHover(PickItem(x, y));
    }

    private void QueueHover(double x, double y)
    {
        UpdateHover(x, y);
    }

    /// <summary>Projects a world point to view pixels.</summary>

    private Vec3 OrbitPivot(double x, double y)
    {
        var hit = renderer.Pick(x, y, new PickWant(Face: true, Edge: false, Vertex: false), 2);
        return hit?.Point ?? ModelCenter();
    }

    // ---- input ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        if (OverlayDown?.Invoke((float)x, (float)y) == true)
        {
            // Capture so the overlay (a HUD click, a splitter drag) sees the move and up anywhere.
            Capture = true;
            return;
        }
        BeginGesture(e.Button, x, y);
        Capture = true;
    }

    private VPEvent MakeEvent(double x, double y, int button, string nativeType)
    {
        var ray = renderer.Camera.Ray(x, y);
        return new VPEvent
        {
            X = x, Y = y, Button = button,
            Shift = (ModifierKeys & Keys.Shift) != 0,
            Ctrl = (ModifierKeys & Keys.Control) != 0,
            Alt = (ModifierKeys & Keys.Alt) != 0,
            RayO = ray.O, RayD = ray.D,
            PointerType = "mouse",
            NativeType = nativeType,
        };
    }

    private void BeginGesture(MouseButtons button, double x, double y)
    {
        var b = button == MouseButtons.Left ? 0 : button == MouseButtons.Middle ? 1 : button == MouseButtons.Right ? 2 : -1;
        if (b < 0) { kind = GestureKind.None; return; }
        var ev = MakeEvent(x, y, b, "pointerdown");
        if (b == 1 || b == 2)
        {
            if (b == 1 && ev.Ctrl)
            {
                kind = GestureKind.Pan;
                gx = x; gy = y;
                BeginInteraction();
            }
            else if (b == 1 && ev.Shift)
            {
                kind = GestureKind.Zoom;
                gx = x; gy = y; gox = x; goy = y;
                FocusZoomAt(x, y);
                BeginInteraction();
            }
            else if (b == 2 && (ev.Ctrl || ev.Shift))
            {
                kind = GestureKind.Pan;
                gx = x; gy = y;
                BeginInteraction();
            }
            else
            {
                kind = GestureKind.Pending;
                gx = x; gy = y; gbutton = b; pendingEv = ev;
            }
            return;
        }
        kind = GestureKind.Pending;
        gx = x; gy = y; gbutton = 0; pendingEv = ev;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        pointer = new Point(e.X, e.Y);
        pointerIn = true;
        if (kind == GestureKind.None)
        {
            if (OverlayMove?.Invoke((float)x, (float)y) == true)
            {
                session.Selection.SetHover(null);
                return;
            }
            UpdateHover(x, y);
            return;
        }
        if (kind == GestureKind.Pending)
        {
            if (Math.Sqrt((x - gx) * (x - gx) + (y - gy) * (y - gy)) < DRAG_PX) return;
            kind = GestureKind.Orbit;
            pivot = OrbitPivot(gx, gy);
        }
        var cam = renderer.Camera;
        switch (kind)
        {
            case GestureKind.Orbit:
                cam.Orbit(x - gx, y - gy, pivot);
                gx = x; gy = y;
                break;
            case GestureKind.Pan:
                cam.Pan(x - gx, y - gy);
                gx = x; gy = y;
                break;
            case GestureKind.Zoom:
                cam.ZoomAt(Math.Exp((y - gy) * 0.01), gox, goy);
                gy = y;
                break;
        }
        if (kind != GestureKind.Pending) renderer.SetInteractive(true);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        var button = e.Button == MouseButtons.Left ? 0 : e.Button == MouseButtons.Middle ? 1 : e.Button == MouseButtons.Right ? 2 : -1;
        EndGesture(x, y, button, e.Location, cancelled: false);
    }

    private void EndGesture(double x, double y, int button, Point clientLocation, bool cancelled)
    {
        var g = kind;
        kind = GestureKind.None;
        Capture = false;
        ScheduleSettle();
        if (g == GestureKind.None)
        {
            OverlayUp?.Invoke((float)x, (float)y);
            return;
        }
        if (g == GestureKind.Orbit || g == GestureKind.Pan || g == GestureKind.Zoom)
        {
            QueueHover(x, y);
            return;
        }
        if (ShowingCache) return;
        var ev = MakeEvent(x, y, button, cancelled ? "pointercancel" : "pointerup");
        if (cancelled) return;
        if (g == GestureKind.Pending)
        {
            if (gbutton == 2)
            {
                var item = PickItem(x, y);
                ContextRequested?.Invoke(item, PointToScreen(clientLocation), ev);
                return;
            }
            if (gbutton != 0) return;
            DefaultClick(PickItem(x, y), ev);
        }
    }

    private void DefaultClick(SelItem? hit, VPEvent ev)
    {
        if (Clicked != null)
        {
            Clicked(hit, ev);
            return;
        }
        if (hit == null) { if (!ev.Shift && !ev.Ctrl) session.Selection.Clear(); return; }
        if (ev.Shift || ev.Ctrl) session.Selection.Toggle(hit);
        else session.Selection.Set(new List<SelItem> { hit });
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // Capture lost without a mouse up (window switch, OS gesture): end the gesture.
        if (!Capture && kind != GestureKind.None)
        {
            var s = ChromeStyle.Scale(this);
            EndGesture(pointer.X / s, pointer.Y / s, gbutton, pointer, cancelled: true);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        pointerIn = false;
        OverlayLeave?.Invoke();
        if (kind == GestureKind.None)
            session.Selection.SetHover(null);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        BeginInteraction();
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        if ((ModifierKeys & Keys.Shift) != 0 && (ModifierKeys & Keys.Control) == 0)
        {
            renderer.Camera.Pan(0, -(-e.Delta));
            return;
        }
        var now = Environment.TickCount64;
        if (now - wheelT > 250 || Math.Abs(x - wheelX) > DRAG_PX || Math.Abs(y - wheelY) > DRAG_PX)
        {
            FocusZoomAt(x, y);
            wheelX = x; wheelY = y;
        }
        wheelT = now;
        var dy = -(double)e.Delta;
        if (InvertZoom && (ModifierKeys & Keys.Control) == 0) dy = -dy;
        var k = (ModifierKeys & Keys.Control) != 0 ? 0.01 : 0.0018;
        renderer.Camera.ZoomAt(Math.Exp(Math.Max(-0.5, Math.Min(0.5, dy * k))), x, y);
    }

    private void FocusZoomAt(double x, double y)
    {
        var cam = renderer.Camera;
        if (cam.Ortho || cam.Animating) return;
        var p = renderer.Pick(x, y, new PickWant(Face: true, Edge: false, Vertex: false), 0)?.Point;
        if (p is Vec3 pt) cam.FocusDepth(pt);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var cam = renderer.Camera;
        var step = e.Shift ? Math.PI / 2 : Math.PI / 12;
        var ctrl = e.Control;
        var handled = true;
        if (ctrl && e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            const double d = 40;
            if (e.KeyCode == Keys.Left) cam.Pan(d, 0);
            else if (e.KeyCode == Keys.Right) cam.Pan(-d, 0);
            else if (e.KeyCode == Keys.Up) cam.Pan(0, d);
            else cam.Pan(0, -d);
        }
        else if (e.Alt && e.KeyCode == Keys.Left) RotateView("back", step);
        else if (e.Alt && e.KeyCode == Keys.Right) RotateView("back", -step);
        else if (e.KeyCode == Keys.Left) RotateView("up", -step);
        else if (e.KeyCode == Keys.Right) RotateView("up", step);
        else if (e.KeyCode == Keys.Up) RotateView("right", -step);
        else if (e.KeyCode == Keys.Down) RotateView("right", step);
        else if (!ctrl && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add)) ZoomBy(0.8);
        else if (!ctrl && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract)) ZoomBy(1.25);
        else if (!ctrl && !e.Alt && e.KeyCode == Keys.F) ZoomToFit();
        else handled = false;
        if (!handled) return;
        BeginInteraction();
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    // With a pump this runs on the render thread, before the frame the new camera belongs to is drawn:
    // the origin marker has to be resized in that same frame or it visibly lags the zoom. It therefore
    // reads only the camera and originSel, never the selection set the UI thread is mutating. What the
    // workspace listens for (adaptive meshing) and the view's own timers stay on the UI thread.
    private void OnCameraMoved()
    {
        var px = renderer.Camera.PixelSize;
        if (Math.Abs(px - originPx) > 1e-12) DrawOrigin();
        Post(cameraWork);
    }

    private void HostCameraWork()
    {
        CameraMoved?.Invoke();
        if (pointerIn)
        {
            rehover.Stop();
            rehover.Start();
        }
    }

    // ---- painting ----

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SyncSize();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        SyncSize();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) SyncSize();
    }

    private void SyncSize()
    {
        if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
        var s = ChromeStyle.Scale(this);
        var dpr = s * DeviceDpi / 96.0;
        renderer.Resize(ClientSize.Width / s, ClientSize.Height / s, dpr);
        if (session.FitPending && renderer.Camera.Width > 1 && renderer.Camera.Height > 1)
        {
            session.FitPending = false;
            if (session.Bbox != null || renderer.Camera.SceneBounds != null) ZoomToFit(false, false);
        }
        CameraMoved?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // The pump's buffer, not the live one: the raster arrays belong to the render thread while it
        // is drawing, and this has to return before the next input message.
        var pumped = renderer.PumpActive;
        if (!pumped && renderer.Dirty) renderer.Frame(NowMs());
        var w = pumped ? renderer.PublishedWidth : renderer.Width;
        var h = pumped ? renderer.PublishedHeight : renderer.Height;
        if (w < 1 || h < 1)
        {
            e.Graphics.Clear(BackColor);
            renderer.RequestRender();
            return;
        }
        if (buffer == null || bufW != w || bufH != h)
        {
            buffer = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32, null);
            bufW = w;
            bufH = h;
        }
        var bmp = buffer;
        bmp.Lock();
        try
        {
            var stride = bmp.BackBufferStride / 4;
            var ok = false;
            unsafe
            {
                var dst = new Span<uint>((uint*)bmp.BackBuffer, (bufH - 1) * stride + bufW);
                ok = renderer.CopyPublished(dst, stride);
            }
            if (!ok)
            {
                renderer.RequestRender();
            }
            else
            {
                bmp.AddDirtyRect(new System.Windows.Int32Rect(0, 0, w, h));
            }
        }
        finally
        {
            bmp.Unlock();
        }
        // The renderer's frame is in device pixels; stretch it over the whole client area
        // (CSS/DIP rect), which maps 1:1 at full resolution and upscales the reduced
        // interactive frames.
        var cssW = ClientSize.Width;
        var cssH = ClientSize.Height;
        e.Graphics.DrawImage(bmp, new RectangleF(0, 0, cssW, cssH));
        var hasPmi = ShowPmi && pmiWorldModel is { Texts.Count: > 0 };
        var hasAnnotations = session.Store.Doc.MeasureAnnotations is { Count: > 0 };
        if (PaintOverlay != null || hasPmi || hasAnnotations)
        {
            var s = ChromeStyle.Scale(this);
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.ScaleTransform(s, s);
            var overlayW = (float)(cssW / s);
            var overlayH = (float)(cssH / s);
            if (hasPmi) PaintPmiLabels(e.Graphics, overlayW, overlayH);
            if (hasAnnotations) PaintMeasureAnnotations(e.Graphics, overlayW, overlayH);
            PaintOverlay?.Invoke(e.Graphics, overlayW, overlayH);
            e.Graphics.Restore(state);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            loop.Stop();
            rehover.Stop();
            settle.Stop();
            LogInteraction();
            selectionOff?.Invoke();
            selectionOff = null;
            loop.Dispose();
            rehover.Dispose();
            settle.Dispose();
            buffer = null;
            renderer.Dispose();
        }
        base.Dispose(disposing);
    }
}
