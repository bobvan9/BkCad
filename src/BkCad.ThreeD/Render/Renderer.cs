// Ported from reference/everything/src/parametric/src/render/renderer.ts (AGPL-3.0-only).
// WebGL2 renderer specialised for CAD: shaded B-rep meshes with per-face
// state (hover/selection/colour), screen-space thick edges and overlay lines
// (quads), points, translucent planes, section clipping, five display styles
// and picking that returns both the entity id and the depth under the cursor.
// Frames are rendered on demand.
//
// The WebGL shaders are kept as software passes over a BGRA pixel buffer with
// a float depth buffer and a stencil buffer; the host paints the buffer.

using System.Runtime.InteropServices;
using BkCad.ThreeD.Kernel;
using SkiaSharp;

namespace BkCad.ThreeD.Render;

public static class DisplayStyles
{
    public const string ShadedEdges = "shadedEdges";
    public const string Shaded = "shaded";
    public const string HiddenRemoved = "hiddenRemoved";
    public const string HiddenVisible = "hiddenVisible";
    public const string Wireframe = "wireframe";

    public static bool IsValid(string? s) => s is ShadedEdges or Shaded or HiddenRemoved or HiddenVisible or Wireframe;
}

public sealed record SectionPlane(Vec3 Normal, double Offset);

public readonly record struct PickWant(bool Face, bool Edge, bool Vertex)
{
    public static PickWant All => new(true, true, true);
}

public sealed record PickHit(string Kind, int Index, Vec3? Point);

public sealed class LineBatch
{
    /// <summary>Pairs of points (6 floats per segment).</summary>
    public float[] Positions { get; set; } = Array.Empty<float>();
    /// <summary>RGBA per segment (normalised 0..255).</summary>
    public byte[] Colors { get; set; } = Array.Empty<byte>();
    public double Width { get; set; } = 1;
    /// <summary>"test" or "always".</summary>
    public string Depth { get; set; } = "test";
    public double? Dash { get; set; }
    public double? Bias { get; set; }
    /// <summary>Overlay ids per segment for picking (optional).</summary>
    public float[]? Ids { get; set; }
    public double? Order { get; set; }
    /// <summary>False: not cut by the section view (reference geometry, like plane fills).</summary>
    public bool? Clip { get; set; }
}

public sealed class PointBatch
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public byte[] Colors { get; set; } = Array.Empty<byte>();
    /// <summary>size (px) and style (0 square, 1 disc, 2 ring) per point.</summary>
    public float[] SizeStyle { get; set; } = Array.Empty<float>();
    public string Depth { get; set; } = "test";
    public double? Order { get; set; }
}

/// <summary>An opaque, shaded mesh with a colour per vertex.</summary>
public sealed class SolidBatch
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public float[] Normals { get; set; } = Array.Empty<float>();
    /// <summary>RGBA per vertex (0..255).</summary>
    public byte[] Colors { get; set; } = Array.Empty<byte>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
}

public sealed class TriBatch
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public byte[] Colors { get; set; } = Array.Empty<byte>();
    public string Depth { get; set; } = "test";
    public double? Order { get; set; }
}

/// <summary>Viewport colours (sRGB 0..1 RGB), read from the theme tokens.</summary>
public sealed class RenderTheme
{
    public double[] Background { get; set; } = { 0.906, 0.918, 0.933 };
    /// <summary>Vertical viewport gradient (sRGB 0..1): the first and last raster rows. Both null draws the flat <see cref="Background"/>.</summary>
    public double[]? BackgroundTop { get; set; }
    public double[]? BackgroundBottom { get; set; }
    public double[] Model { get; set; } = { 0.725, 0.765, 0.812 };
    public double[] Edge { get; set; } = { 0.106, 0.122, 0.141 };
    public double[] Wire { get; set; } = { 0.106, 0.122, 0.141 };
    public double[] HiddenEdge { get; set; } = { 0.545, 0.576, 0.616 };
    public double[] Selection { get; set; } = { 0.184, 0.486, 0.965 };
    public double[] Hover { get; set; } = { 0.949, 0.616, 0.220 };
    public double[] Preview { get; set; } = { 0.949, 0.788, 0.298 };
    public double[] PreviewCut { get; set; } = { 0.910, 0.416, 0.361 };
    public double[] Cap { get; set; } = { 0.851, 0.486, 0.416 };
}

public sealed partial class Renderer
{
    public const byte STATE_NONE = 0;
    public const byte STATE_HOVER = 1;
    public const byte STATE_SELECTED = 2;
    public const byte STATE_HIDDEN = 4;
    /// <summary>Ghosted: drawn translucent over what is behind it when not selected or hovered.</summary>
    public const byte STATE_DIMMED = 8;

    /// <summary>Opacity of a ghosted face or edge: the rest of the pixel is whatever was already
    /// behind it, so a selected part hidden inside stays visible through the parts in front.</summary>
    internal const double DimAlpha = 0.28;

    // ---- public state ----

    public Camera Camera { get; private set; } = new();
    public string DisplayStyle { get; set; } = DisplayStyles.ShadedEdges;
    public double[]? ModelColor;
    public SectionPlane? Section;
    public bool ShowEdges = true;
    public RenderTheme Theme { get; set; }
    public bool PreviewCut;
    public bool HasPreviewBody => _previewMesh != null && _previewKind == "body";
    public double Dpr { get; private set; } = 1;
    /// <summary>Raster pixels per CSS pixel: Dpr times the active supersampling factor.</summary>
    private double RasterDpr => Dpr * _ss;
    /// <summary>Called after a frame was drawn (the host repaints its surface).</summary>
    public Action OnFrame { get; set; } = () => { };
    /// <summary>Called before drawing a frame in which the camera moved.</summary>
    public Action OnCamera { get; set; } = () => { };
    /// <summary>Called when a frame is due; the host schedules a call to Frame(now).</summary>
    public Action RenderRequested { get; set; } = () => { };
    public Func<double> Now { get; set; } = () => Environment.TickCount64;
    public bool Lost { get; private set; }

    public int Width => _outW;
    public int Height => _outH;
    public bool Dirty { get => _dirty; private set => _dirty = value; }
    private volatile bool _dirty = true;

    /// <summary>The BGRA frame buffer (0xAARRGGBB per pixel, Width × Height).</summary>
    public ReadOnlySpan<uint> Pixels => _outPixels;

    /// <summary>The rasteriser's normalised 0..1 depth at the raster resolution, which is what the
    /// GPU pass has to reproduce before the CPU overlay is drawn on top of it.</summary>
    internal float[] DepthBuffer => _depth;

    public int ModelFaceCount
    {
        get
        {
            var m = _modelMesh;
            if (m == null) return 0;
            var c = 0.0;
            foreach (var vf in m.VertexFace) if (vf + 1 > c) c = vf + 1;
            return (int)c;
        }
    }

    // ---- stored batches ----

    private MeshData? _modelMesh;
    private int _modelFaceCount, _modelEdgeCount, _modelGeneration;
    private MeshData? _previewMesh;
    private string _previewKind = "tool";
    private byte[] _faceStateData = Array.Empty<byte>();
    private byte[] _edgeStateData = Array.Empty<byte>();
    private byte[] _faceColorData = Array.Empty<byte>();
    // Read-only during a frame. Band workers are pointed at the owner's dictionaries.
    private Dictionary<string, LineBatch> _lines = new();
    private Dictionary<string, PointBatch> _points = new();
    private Dictionary<string, TriBatch> _tris = new();
    private Dictionary<string, SolidBatch> _solids = new();
    private Dictionary<string, Box?> _boxes = new();
    private bool _isWorker;

    private struct Box
    {
        public double X0, Y0, Z0, X1, Y1, Z1;
    }

    // ---- frame buffers ----

    // Raster target: one frame is drawn at this size (output size × active supersampling).
    private int _width = 1, _height = 1;
    private uint[] _pixels = new uint[1];
    private float[] _depth = new float[1];
    private byte[] _stencil = new byte[1];
    // Scratch for the ghost pass: the opaque depth it starts from, the nearest ghost surface the
    // depth pass leaves, and a per-pixel mark so that blend runs once.
    private float[] _ghostDepth = new float[1];
    private byte[] _ghostMask = new byte[1];
    private bool _framePending;
    private readonly double[] _camSig = new double[12];
    // Band [Y0, Y1) of the frame this renderer draws; set on workers and on the
    // owner for the duration of its band.
    private bool _bandActive;
    private int _bandY0, _bandY1;

    public Renderer(RenderTheme theme)
    {
        Theme = theme;
        Camera.OnChange = () => RequestRender();
    }

    // ---- resources ----

    // Every setter below takes the gate: the pump may be inside a frame that is reading the batch
    // dictionaries and the (mesh, states, colors) tuple these swap, and a frame must never see a
    // half-updated one. Re-entrant, because a host calls them from OnCamera while a frame is running.

    private void SetBox(string key, float[]? positions)
    {
        // The origin marker is pixel-sized: far from the model it would only cost depth precision.
        if (key.EndsWith(":origin", StringComparison.Ordinal)) return;
        _boxes[key] = positions != null ? BoxOf(positions) : null;
        Camera.SceneBounds = BoundsOf(_boxes.Keys);
    }

    private static Box? BoxOf(float[] positions)
    {
        if (positions.Length < 3) return null;
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, z0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity, z1 = double.NegativeInfinity;
        for (var i = 0; i + 2 < positions.Length; i += 3)
        {
            var x = positions[i];
            var y = positions[i + 1];
            var z = positions[i + 2];
            if (x < x0) x0 = x;
            if (x > x1) x1 = x;
            if (y < y0) y0 = y;
            if (y > y1) y1 = y;
            if (z < z0) z0 = z;
            if (z > z1) z1 = z;
        }
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(z0) ||
            !double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(z1)) return null;
        return new Box { X0 = x0, Y0 = y0, Z0 = z0, X1 = x1, Y1 = y1, Z1 = z1 };
    }

    /// <summary>
    /// Bounding sphere of what some sources draw ('model', 'preview', or an overlay as
    /// `lines:key`, `points:key`, `tris:key`, `solid:key`), or null when they draw nothing.
    /// </summary>
    public SceneBoundingSphere? BoundsOf(IEnumerable<string> keys)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, z0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity, z1 = double.NegativeInfinity;
        foreach (var key in keys)
        {
            if (!_boxes.TryGetValue(key, out var b) || b is not Box bb) continue;
            if (bb.X0 < x0) x0 = bb.X0;
            if (bb.Y0 < y0) y0 = bb.Y0;
            if (bb.Z0 < z0) z0 = bb.Z0;
            if (bb.X1 > x1) x1 = bb.X1;
            if (bb.Y1 > y1) y1 = bb.Y1;
            if (bb.Z1 > z1) z1 = bb.Z1;
        }
        if (!(x0 <= x1)) return null;
        var cx = (x0 + x1) / 2;
        var cy = (y0 + y1) / 2;
        var cz = (z0 + z1) / 2;
        var r = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0) + (z1 - z0) * (z1 - z0)) / 2;
        return new SceneBoundingSphere(new Vec3(cx, cy, cz), r);
    }

    public void SetModel(MeshData? m, int faceCount, int edgeCount, bool isPartial = false)
    {
        lock (_gate)
        {
            _partialModel = isPartial;
            _modelMesh = m != null && m.Indices.Length > 0 ? m : null;
            _modelFaceCount = Math.Max(0, faceCount);
            _modelEdgeCount = Math.Max(0, edgeCount);
            _modelGeneration++;
            ResetInteractionLocked();
            SetBox("model", _modelMesh?.Positions);
            _faceStateData = new byte[Math.Max(0, faceCount)];
            _edgeStateData = new byte[Math.Max(0, edgeCount)];
            _faceColorData = new byte[Math.Max(0, faceCount) * 4];
            RequestRender();
        }
    }

    public void SetPreview(MeshData? m, string kind = "tool", bool isCut = false)
    {
        lock (_gate)
        {
            _previewMesh = m != null && m.Indices.Length > 0 ? m : null;
            SetBox("preview", _previewMesh?.Positions);
            _previewKind = kind;
            PreviewCut = isCut;
            RequestRender();
        }
    }

    public void SetStates(byte[] face, byte[] edge)
    {
        lock (_gate)
        {
            _faceStateData = face;
            _edgeStateData = edge;
            RequestRender();
        }
    }

    public void SetFaceColors(byte[] rgba)
    {
        lock (_gate)
        {
            _faceColorData = rgba;
            RequestRender();
        }
    }

    public void SetLines(string key, LineBatch? batch)
    {
        lock (_gate)
        {
            SetBox($"lines:{key}", batch?.Positions);
            if (batch == null || batch.Positions.Length == 0) _lines.Remove(key);
            else _lines[key] = batch;
            RequestRender();
        }
    }

    public void SetPoints(string key, PointBatch? batch)
    {
        lock (_gate)
        {
            SetBox($"points:{key}", batch?.Positions);
            if (batch == null || batch.Positions.Length == 0) _points.Remove(key);
            else _points[key] = batch;
            RequestRender();
        }
    }

    public void SetTris(string key, TriBatch? batch)
    {
        lock (_gate)
        {
            SetBox($"tris:{key}", batch?.Positions);
            if (batch == null || batch.Positions.Length == 0) _tris.Remove(key);
            else _tris[key] = batch;
            RequestRender();
        }
    }

    /// <summary>Shows (or with null removes) an opaque shaded mesh, drawn with the model.</summary>
    public void SetSolid(string key, SolidBatch? batch)
    {
        lock (_gate)
        {
            SetBox($"solid:{key}", batch?.Positions);
            if (batch == null || batch.Indices.Length == 0) _solids.Remove(key);
            else _solids[key] = batch;
            RequestRender();
        }
    }

    // ---- frame ----

    private double _cssW = 1, _cssH = 1, _baseDpr = 1, _renderScale = 1;
    private bool _interactive;

    public bool Interactive => _interactive;

    public void Resize(double cssW, double cssH, double dpr)
    {
        // A hidden view (a minimised window) measures 0 × 0: it keeps its last size,
        // or a zoom to fit meanwhile would put the camera infinitely far away.
        if (!(cssW >= 1 && cssH >= 1)) return;
        _cssW = cssW;
        _cssH = cssH;
        _baseDpr = Math.Min(dpr, 2);
        if (_interactive) _renderScale = InteractiveScale();
        ApplySize();
    }

    // While the user orbits or zooms, interactive frames skip supersampling and get a single-pass
    // FXAA instead (Renderer.Fxaa.cs). A frame the GPU pass draws keeps its full output size: it is
    // a few milliseconds there already. Only the software rasterizer draws fewer pixels and lets the
    // host scale the frame up, once the viewport exceeds this gesture budget.
    private const double InteractiveCpuPixels = 2_000_000;
    private const double InteractiveMinScale = 0.5;

    public void SetInteractive(bool interactive)
    {
        if (_interactive == interactive) return;
        _interactive = interactive;
        _renderScale = interactive ? InteractiveScale() : 1.0;
        ApplySize();
    }

    private double InteractiveScale()
    {
        if (GpuDrawsInteractive()) return 1.0;
        var fullPixels = _cssW * _baseDpr * _cssH * _baseDpr;
        if (fullPixels <= InteractiveCpuPixels) return 1.0;
        return Math.Max(InteractiveMinScale, Math.Sqrt(InteractiveCpuPixels / fullPixels));
    }

    private void ApplyRenderSize()
    {
        var dpr = _baseDpr * _renderScale;
        Dpr = dpr;
        var ow = Math.Max(1, (int)Math.Round(_cssW * dpr));
        var oh = Math.Max(1, (int)Math.Round(_cssH * dpr));
        var ss = EffectiveSuperSample((long)ow * oh);
        var w = ow * ss;
        var h = oh * ss;
        var changed = _outW != ow || _outH != oh || _ss != ss || _width != w || _height != h ||
            (_pump is null && (_pixels.Length != w * h || _outPixels.Length != ow * oh));
        if (changed)
        {
            _outW = ow;
            _outH = oh;
            _ss = ss;
            _width = w;
            _height = h;
            // Pumped GPU frames resolve directly into a publication slot without a software target.
            if (_pump is null)
            {
                EnsureRasterBuffers();
                _outPixels = ss == 1 ? _pixels : new uint[ow * oh];
            }
        }
        Camera.Width = _cssW;
        Camera.Height = _cssH;
        if (!changed)
        {
            RequestRender();
            return;
        }
        // Resizing clears the view: draw now so it does not flash on every frame of a splitter drag.
        // With a pump the frame is not this thread's to draw, so it is asked for and waited for.
        Dirty = true;
        if (_pump is not null)
        {
            _awaitPublish = true;
            return;
        }
        _framePending = false;
        Frame(Now());
    }

    public void RequestRender()
    {
        Dirty = true;
        WakePump();
        if (_framePending) return;
        _framePending = true;
        RenderRequested();
    }

    /// <summary>Advances animations and redraws when the view is dirty or moving.</summary>
    public void Frame(double now)
    {
        lock (_gate) FrameCore(now);
    }

    private void FrameCore(double now)
    {
        _framePending = false;
        var animating = Camera.Tick(now);
        if (CameraMoved())
        {
            OnCamera();
            Dirty = true;
        }
        if (Dirty || animating)
        {
            Dirty = false;
            Draw();
            OnFrame();
        }
        if (animating) RequestRender();
    }

    private bool CameraMoved()
    {
        var c = Camera;
        var s = _camSig;
        var v = new[]
        {
            c.Target.X, c.Target.Y, c.Target.Z, c.Distance, c.Rot.X, c.Rot.Y, c.Rot.Z, c.Rot.W,
            c.Ortho ? 1 : 0, c.Width, c.Height, c.Fov,
        };
        var changed = false;
        for (var i = 0; i < v.Length; i++)
        {
            if (s[i] != v[i])
            {
                s[i] = v[i];
                changed = true;
            }
        }
        return changed;
    }

    private double[]? ClipVec()
    {
        if (Section == null) return null;
        var n = Section.Normal;
        return new[] { n.X, n.Y, n.Z, -Section.Offset };
    }

    // ---- draw ----

    public void Draw()
    {
        lock (_gate) DrawCore();
    }

    private void EnsureRasterBuffers()
    {
        if (_pixels.Length != _width * _height)
        {
            _pixels = new uint[_width * _height];
            _depth = new float[_width * _height];
            _stencil = new byte[_width * _height];
            _ghostDepth = new float[_width * _height];
            _ghostMask = new byte[_width * _height];
        }
    }

    private void DrawCore()
    {
        if (Lost) return;
        PromoteFrame();
        if (_pump is not null) BeginSlot();
        else
        {
            EnsureRasterBuffers();
            if (_ss == 1) _outPixels = _pixels;
            else if (_outPixels.Length != _outW * _outH || ReferenceEquals(_outPixels, _pixels))
                _outPixels = new uint[_outW * _outH];
        }
        if (_isWorker)
        {
            DrawSoftware();
            return;
        }
        if (Interlocked.CompareExchange(ref _drawing, 1, 0) != 0)
        {
            // Re-entered while a frame is in flight (a host message pumped during it).
            Dirty = true;
            RequestRender();
            return;
        }
        // The backend trial times whole frames, so both sides pay for the overlay equally.
        var interactive = _interactive;
        var renderScale = _renderScale;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var timed = Backend == BackendMode.Auto && _gpuFaster is null && !SkipGpuTrial && GpuEligible();
        try
        {
            TryGpuFaces();
            // Either the device finished the frame in its own target, or the rasteriser composites the
            // overlays the GPU pass cannot and then filters and smooths the arrays it read back.
            if (!TryGpuComposite())
            {
                GpuComposited = false;
                EnsureRasterBuffers();
                if (_facesOnGpu) ReadbackGpuFaces();
                if (!TryDrawParallel()) DrawSoftware();
                Downsample();
                Fxaa();
            }
            else if (_lines.Count != 0 || _points.Count != 0)
            {
                // Always-on-top annotations need only the resolved colour, never the model depth.
                ResetGlState();
                _blend = true;
                _depthTest = _depthMask = false;
                var target = new Target { W = _width, H = _height, Color = _outPixels };
                var vp = _cam.ViewProj();
                foreach (var b in Ordered(_lines, "always")) DrawLineBatch(target, b, vp, null);
                foreach (var b in Ordered(_points, "always")) DrawPointBatch(target, b, vp, null);
                ResetGlState();
            }
        }
        finally
        {
            Volatile.Write(ref _drawing, 0);
            var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0
                / System.Diagnostics.Stopwatch.Frequency;
            if (timed) TrialFrame(ms);
            if (interactive) RecordInteractionLocked(ms, renderScale);
        }
        // A pumped host paints the published buffer, not these arrays, which it may not read while
        // the next frame is being written into them.
        if (_pump is not null) Publish();
    }

    /// <summary>Width of a topological edge and of the section outline, in CSS pixels.</summary>
    private const double EdgeWidth = 1.5;

    /// <summary>
    /// Flat face push-back in depth units. Only there to keep an exact mesh's edges (pull 0) off
    /// the face plane despite float rounding, so it is kept just above the depth resolution: every
    /// unit of it is margin a hidden edge loses, and at a grazing view the edge quad's outer half
    /// already gains millimetres from the face's depth slope across its width.
    /// </summary>
    internal const double FacePolyOffset = 2e-6;

    /// <summary>
    /// Fallback pull towards the viewer for a segment without a per-edge amount, in world units: the
    /// chord tolerance the mesh was tessellated with. A face's mesh sits up to that far behind the
    /// analytic surface, so an edge between two nearly tangent faces needs that much depth to stay
    /// visible along its whole length. Being a world distance, the pull does not grow with the clip
    /// range, so hidden edges behind thin faces stay hidden however far the view is zoomed out.
    /// </summary>
    private static double EdgePull(MeshData? mesh) => mesh?.ChordTolerance ?? 0;

    private void DrawSoftware()
    {
        var t = MainTarget();
        // Shading and blending run in linear light; theme colours arrive in sRGB.
        var bg = Srgb.ToLinear(Theme.Background);
        var modelCol = Srgb.ToLinear(ModelColor ?? Theme.Model);
        var capCol = Srgb.ToLinear(Theme.Cap);
        var wireCol = Srgb.ToLinear(Theme.Wire);
        var edgeCol = Srgb.ToLinear(Theme.Edge);
        var hiddenCol = Srgb.ToLinear(Theme.HiddenEdge);
        var clearFrom = 0;
        var clearLen = _width * _height;
        if (_bandActive)
        {
            clearFrom = _bandY0 * _width;
            clearLen = Math.Max(0, _bandY1 - _bandY0) * _width;
        }
        // The GPU pass already filled the colour and depth arrays, including the background.
        if (!_facesOnGpu)
        {
            FillBackground(clearFrom, clearLen);
            Array.Fill(_depth, 1f, clearFrom, clearLen);
        }
        Array.Fill(_stencil, (byte)0, clearFrom, clearLen);
        ResetGlState();

        var vp = _cam.ViewProj();
        var view = _cam.View();
        var clip = ClipVec();
        var style = DisplayStyle;
        var showBody = !HasPreviewBody;
        var body = showBody ? _modelMesh : _previewMesh;

        // Translucent and depth-tested overlays that should sit behind geometry edges.
        if (body != null)
        {
            var flat = style == DisplayStyles.HiddenRemoved || style == DisplayStyles.HiddenVisible;
            if (style != DisplayStyles.Wireframe)
            {
                if (!_facesOnGpu)
                {
                    EnablePolyOffset(FacePolyOffset);
                    DrawMesh(t, body, vp, view, clip, flat ? 1 : 0, 1, showBody, modelCol);
                    if (!flat && style != DisplayStyles.Wireframe && showBody && GhostFaceAny())
                        DrawGhostFaces(body, vp, view, clip, modelCol, clearFrom, clearLen);
                    DisablePolyOffset();
                }
                // Line styles fill the cut face like the faces, in the background colour. The parity
                // count is over the mesh rather than the frame, so it applies whatever drew the faces;
                // on a GPU frame the overlay it would have been drawn under is already in the buffer,
                // kept there by its own depth bias.
                if (clip != null) DrawCap(t, body, showBody ? "model" : "preview", vp, clip, flat ? bg : capCol);
            }
            else if (style == DisplayStyles.Wireframe && showBody && FaceStateAny())
            {
                // Wireframe draws no faces: tint just the selected and hovered ones.
                _depthTest = false;
                _blend = true;
                DrawMesh(t, body, vp, view, clip, 2, 1, true, modelCol);
                _blend = false;
                _depthTest = true;
            }
            // The edge overlay. Shaded shows no edges, and the shaded-with-edges
            // style can switch it off; the line styles are drawn from the edges.
            var edges = body.EdgePositions.Length >= 6 && (ShowEdges || style != DisplayStyles.ShadedEdges);
            if (!_edgesOnGpu && (style != DisplayStyles.Shaded || !showBody) && edges)
            {
                if (style == DisplayStyles.HiddenVisible)
                {
                    _depthFunc = DepthGreater;
                    _depthMask = false;
                    DrawSegs(t, body.EdgePositions, null, null, new[] { hiddenCol[0], hiddenCol[1], hiddenCol[2], 1.0 },
                        1, clip, false, false, true, 0, 0, 4, false);
                    _depthMask = true;
                    _depthFunc = DepthLequal;
                }
                var wire = style == DisplayStyles.Wireframe;
                var ec = flat || wire ? wireCol : edgeCol;
                if (wire) _depthTest = false;
                DrawSegs(t, body.EdgePositions, body.EdgeIds, null, new[] { ec[0], ec[1], ec[2], 1.0 },
                    EdgeWidth, clip, showBody, false, true, 0, EdgePull(body), 0, false, body.EdgePull);
                if (showBody && GhostEdgeAny())
                {
                    // Depth-tested against the ghost depth: only edges lying on the surface that won
                    // the blend show, not the edges of every ghosted shell stacked behind it.
                    var g = new Target
                    {
                        W = _width, H = _height, Ox = 0, Oy = 0, Color = _pixels, Depth = _ghostDepth,
                    };
                    _blendEncoded = true;
                    DrawSegs(g, body.EdgePositions, body.EdgeIds, null, new[] { ec[0], ec[1], ec[2], 1.0 },
                        EdgeWidth, clip, true, false, true, 0, EdgePull(body), 0, false, body.EdgePull, true);
                    _blendEncoded = false;
                }
                // Where the section plane cuts the body, like an edge (line styles show no cap colour).
                var cut = SectionOutline(showBody ? _modelMesh : _previewMesh);
                if (cut != null)
                {
                    DrawSegs(t, cut, null, null, new[] { ec[0], ec[1], ec[2], 1.0 },
                        EdgeWidth, null, false, false, true, 0, EdgePull(body), 0, false);
                }
                if (wire) _depthTest = true;
            }
            else if (!_edgesOnGpu && edges && EdgeStateAny())
            {
                // Shaded mode still shows hovered/selected edges.
                DrawSegs(t, body.EdgePositions, body.EdgeIds, null, new[] { 0.0, 0.0, 0.0, 0.0 },
                    EdgeWidth, clip, true, true, true, 0, EdgePull(body), 0, true, body.EdgePull);
            }
            if (!showBody && _modelMesh != null)
            {
                DrawModelStates(t, _modelMesh, vp, view, clip, style == DisplayStyles.Wireframe);
            }
        }

        if (_solids.Count > 0)
        {
            EnablePolyOffset(FacePolyOffset);
            foreach (var solid in _solids.Values) DrawSolid(t, solid, vp, view, clip);
            DisablePolyOffset();
        }

        foreach (var b in Ordered(_lines, "test")) DrawLineBatch(t, b, vp, clip);
        foreach (var b in Ordered(_points, "test")) DrawPointBatch(t, b, vp, clip);

        // Translucent geometry: tool preview and plane fills, without depth writes.
        _blend = true;
        _depthMask = false;
        if (_previewMesh != null && _previewKind == "tool")
        {
            var c = Srgb.ToLinear(PreviewCut ? Theme.PreviewCut : Theme.Preview);
            DrawMesh(t, _previewMesh, vp, view, null, 0, 0.5, false, modelCol);
            if (_previewMesh.EdgePositions.Length >= 6)
            {
                DrawSegs(t, _previewMesh.EdgePositions, null, null, new[] { c[0] * 0.6, c[1] * 0.6, c[2] * 0.6, 0.9 },
                    1, null, false, false, true, 2e-5, 0, 0, false);
            }
        }
        foreach (var b in Ordered(_tris, "test")) DrawTriBatch(t, b, vp);
        _depthTest = false;
        foreach (var b in Ordered(_tris, "always")) DrawTriBatch(t, b, vp);
        _depthMask = true;
        foreach (var b in Ordered(_lines, "always")) DrawLineBatch(t, b, vp, null);
        foreach (var b in Ordered(_points, "always")) DrawPointBatch(t, b, vp, null);
        _blend = false;
        _depthTest = true;
    }

    /// <summary>Clears the colour rows of [clearFrom, clearFrom + clearLen): the flat background, or the
    /// theme's vertical gradient (sRGB top row to bottom row across the whole frame), so a band worker
    /// clears its own rows with the same values the single-threaded path writes.</summary>
    private void FillBackground(int clearFrom, int clearLen)
    {
        if (clearLen <= 0) return;
        var w = _width;
        if (Theme.BackgroundTop is not { } top || Theme.BackgroundBottom is not { } bottom)
        {
            var bg = Srgb.ToLinear(Theme.Background);
            Array.Fill(_pixels, Pack(bg[0], bg[1], bg[2], 1), clearFrom, clearLen);
            return;
        }
        var firstRow = clearFrom / w;
        var rows = clearLen / w;
        var span = Math.Max(_height - 1, 1);
        for (var r = 0; r < rows; r++)
        {
            var t = (double)(firstRow + r) / span;
            uint Ch(double a, double b)
            {
                var v = a + (b - a) * t;
                return v <= 0 ? 0u : v >= 1 ? 255u : (uint)(v * 255 + 0.5);
            }
            var word = 0xFF000000u | (Ch(top[0], bottom[0]) << 16) | (Ch(top[1], bottom[1]) << 8) | Ch(top[2], bottom[2]);
            Array.Fill(_pixels, word, clearFrom + r * w, w);
        }
    }

    private bool FaceStateAny()
    {
        foreach (var s in _faceStateData) if ((s & 3) != 0) return true;
        return false;
    }

    private bool EdgeStateAny()
    {
        foreach (var s in _edgeStateData) if ((s & 3) != 0) return true;
        return false;
    }

    private bool GhostFaceAny()
    {
        foreach (var s in _faceStateData)
            if ((s & STATE_DIMMED) != 0 && (s & (STATE_SELECTED | STATE_HOVER | STATE_HIDDEN)) == 0) return true;
        return false;
    }

    private bool GhostEdgeAny()
    {
        foreach (var s in _edgeStateData)
            if ((s & STATE_DIMMED) != 0 && (s & (STATE_SELECTED | STATE_HOVER | STATE_HIDDEN)) == 0) return true;
        return false;
    }

    /// <summary>
    /// Blends the ghosted faces over the opaque frame as one translucent layer. A depth-only pass
    /// over a copy of the opaque depth finds the nearest ghost surface in front of the opaque scene;
    /// the blended pass draws only that surface, once per pixel. Blending every ghost triangle
    /// instead accumulates (the front and back of every shell, parts nested behind each other)
    /// until the rest of the assembly is opaque again and hides the selected part inside.
    /// The face polygon offset must be enabled around this call.
    /// </summary>
    private void DrawGhostFaces(MeshData body, Mat4 vp, Mat4 view, double[]? clip, double[] modelCol,
        int clearFrom, int clearLen)
    {
        Array.Copy(_depth, clearFrom, _ghostDepth, clearFrom, clearLen);
        Array.Clear(_ghostMask, clearFrom, clearLen);
        var depthOnly = new Target
        {
            W = _width, H = _height, Ox = 0, Oy = 0, Color = null, Depth = _ghostDepth,
        };
        DrawMesh(depthOnly, body, vp, view, clip, 0, 1, true, modelCol, ghost: true, depthOnly: true);
        var blend = new Target
        {
            W = _width, H = _height, Ox = 0, Oy = 0, Color = _pixels, Depth = _ghostDepth,
        };
        _blendEncoded = true;
        _blendOnce = true;
        _depthMask = false;
        DrawMesh(blend, body, vp, view, clip, 0, DimAlpha, true, modelCol, ghost: true);
        _depthMask = true;
        _blendOnce = false;
        _blendEncoded = false;
    }

    private IEnumerable<T> Ordered<T>(Dictionary<string, T> map, string depth) where T : class
    {
        double OrderOf(T b) => b switch
        {
            LineBatch l => l.Order ?? 0,
            PointBatch p => p.Order ?? 0,
            TriBatch tb => tb.Order ?? 0,
            _ => 0,
        };
        string DepthOf(T b) => b switch
        {
            LineBatch l => l.Depth,
            PointBatch p => p.Depth,
            TriBatch tb => tb.Depth,
            _ => "test",
        };
        return map.Values.Where(b => DepthOf(b) == depth).OrderBy(OrderOf).ThenBy(b => 0).ToArray();
    }

    /// <summary>
    /// A feature's result previewed in place of the model (fillet, shell...) has
    /// other faces and edges than the model, which is what the selection and
    /// hover refer to and what is picked: draw the model's selected and hovered
    /// faces and edges over the preview, or picks there show nothing.
    /// </summary>
    private void DrawModelStates(Target t, MeshData m, Mat4 vp, Mat4 view, double[]? clip, bool wire)
    {
        var faces = FaceStateAny();
        var edges = m.EdgePositions.Length >= 6 && EdgeStateAny();
        if (!faces && !edges) return;
        if (wire) _depthTest = false;
        if (faces)
        {
            _blend = true;
            _depthMask = false;
            DrawMesh(t, m, vp, view, clip, 2, 1, true, Srgb.ToLinear(Theme.Model));
            _depthMask = true;
            _blend = false;
        }
        if (edges)
        {
            DrawSegs(t, m.EdgePositions, m.EdgeIds, null, new[] { 0.0, 0.0, 0.0, 0.0 },
                EdgeWidth, clip, true, true, true, 0, EdgePull(m), 0, true, m.EdgePull);
        }
        if (wire) _depthTest = true;
    }

    private SectionCut? _cut;

    private sealed class SectionCut
    {
        public MeshData Mesh = null!;
        public string Key = "";
        public float[]? Positions;
    }

    /// <summary>Segments where the section plane cuts a mesh, cached until the plane or mesh changes.</summary>
    private float[]? SectionOutline(MeshData? m)
    {
        var sec = Section;
        var key = sec != null ? $"{sec.Normal.X},{sec.Normal.Y},{sec.Normal.Z},{sec.Offset}" : "";
        if (_cut != null && ReferenceEquals(_cut.Mesh, m) && _cut.Key == key) return _cut.Positions;
        _cut = null;
        if (m == null || sec == null) return null;
        var P = m.Positions;
        var I = m.Indices;
        double nx = sec.Normal.X, ny = sec.Normal.Y, nz = sec.Normal.Z;
        var d = new float[P.Length / 3];
        for (var i = 0; i < d.Length; i++)
            d[i] = (float)(P[i * 3] * nx + P[i * 3 + 1] * ny + P[i * 3 + 2] * nz - sec.Offset);
        var output = new List<float>();
        for (var t = 0; t + 2 < I.Length; t += 3)
        {
            var found = 0;
            for (var e = 0; e < 3; e++)
            {
                var u = I[t + e];
                var v = I[t + (e + 1) % 3];
                if ((d[u] > 0) == (d[v] > 0)) continue;
                var k = d[u] / (d[u] - d[v]);
                for (var j = 0; j < 3; j++) output.Add(P[u * 3 + j] + k * (P[v * 3 + j] - P[u * 3 + j]));
                found++;
            }
            if (found == 1) output.RemoveRange(output.Count - 3, 3);
        }
        var positions = output.Count > 0 ? output.ToArray() : null;
        _cut = new SectionCut { Mesh = m, Key = key, Positions = positions };
        return positions;
    }

    // ---- section caps ----

    private void DrawCap(Target t, MeshData m, string box, Mat4 vp, double[] clip, double[] color)
    {
        var bounds = BoundsOf(new[] { box });
        if (bounds == null) return;
        // Parity of the remaining surfaces behind each pixel's point on the plane: odd inside.
        ParityPass(t, m, vp, clip);
        // A square on the plane, around the mesh, drawn where the parity is odd.
        var n = new Vec3(clip[0], clip[1], clip[2]);
        var c = bounds.Center;
        var center = Vec.Sub(c, Vec.Scale(n, Vec.Dot(n, c) + clip[3]));
        var r = bounds.Radius * 1.5 + 1;
        var a = Vec.Perpendicular(n);
        var U = Vec.Scale(a, r);
        var V = Vec.Scale(Vec.Cross(n, a), r);
        var corners = new[]
        {
            Mul(vp, Vec.Add(center, Vec.Add(Vec.Scale(U, -1), Vec.Scale(V, -1)))),
            Mul(vp, Vec.Add(center, Vec.Add(Vec.Scale(U, 1), Vec.Scale(V, -1)))),
            Mul(vp, Vec.Add(center, Vec.Add(Vec.Scale(U, -1), Vec.Scale(V, 1)))),
            Mul(vp, Vec.Add(center, Vec.Add(Vec.Scale(U, 1), Vec.Scale(V, 1)))),
        };
        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front) =>
            StorePixel(t, x, y, color[0], color[1], color[2], 1.0);

        _stencilTest = true;
        _stencilRef = 1;
        _stencilMask = 1;
        EnablePolyOffset(FacePolyOffset);
        RasterTri(t, corners[0], corners[1], corners[2], Frag);
        RasterTri(t, corners[1], corners[3], corners[2], Frag);
        DisablePolyOffset();
        _stencilTest = false;
    }

    private void ParityPass(Target t, MeshData m, Mat4 vp, double[] clip)
    {
        var P = m.Positions;
        var I = m.Indices;
        var ox = t.Ox;
        var oy = t.Oy;
        for (var i = 0; i + 2 < I.Length; i += 3)
        {
            var c0 = Mul(vp, P, I[i]);
            var c1 = Mul(vp, P, I[i + 1]);
            var c2 = Mul(vp, P, I[i + 2]);
            if (c0.W <= 1e-9 || c1.W <= 1e-9 || c2.W <= 1e-9) continue;
            var a = ToScreen(c0);
            var b = ToScreen(c1);
            var c = ToScreen(c2);
            var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (Math.Abs(area) < 1e-12) continue;
            var x0 = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5) - ox);
            var x1 = Math.Min(t.W - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) + 0.5) - ox);
            var y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5) - oy);
            var y1 = Math.Min(t.H - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) + 0.5) - oy);
            if (_bandActive)
            {
                y0 = Math.Max(y0, _bandY0 - oy);
                y1 = Math.Min(y1, _bandY1 - 1 - oy);
                if (y0 > y1) continue;
            }
            var w0 = World(P, I[i]);
            var w1 = World(P, I[i + 1]);
            var w2 = World(P, I[i + 2]);
            var iw0 = 1 / c0.W;
            var iw1 = 1 / c1.W;
            var iw2 = 1 / c2.W;
            for (var y = y0; y <= y1; y++)
            {
                double py = y + oy + 0.5;
                for (var x = x0; x <= x1; x++)
                {
                    double px = x + ox + 0.5;
                    var l0 = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                    var l1 = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                    var l2 = 1 - l0 - l1;
                    if (l0 < 0 || l1 < 0 || l2 < 0) continue;
                    var q0 = l0 * iw0;
                    var q1 = l1 * iw1;
                    var q2 = l2 * iw2;
                    var sum = q0 + q1 + q2;
                    if (sum == 0) sum = 1;
                    q0 /= sum;
                    q1 /= sum;
                    q2 /= sum;
                    var wx = q0 * w0.X + q1 * w1.X + q2 * w2.X;
                    var wy = q0 * w0.Y + q1 * w1.Y + q2 * w2.Y;
                    var wz = q0 * w0.Z + q1 * w1.Z + q2 * w2.Z;
                    if (wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) continue;
                    var idx = y * t.W + x;
                    _stencil[idx] ^= 1;
                }
            }
        }
    }

    // ---- shaders ----

    /// <summary>flat: 0 shaded, 1 background fill (line styles), 2 only selected/hovered faces, translucent (wireframe).
    /// ghost: draw only the ghosted faces (STATE_DIMMED without selection or hover), for the blended pass.
    /// depthOnly: skip shading, just write depth (the ghost pass' nearest-surface prepass).</summary>
    private void DrawMesh(Target t, MeshData m, Mat4 vp, Mat4 view, double[]? clip, int flat, double alpha, bool useState, double[] color, bool ghost = false, bool depthOnly = false)
    {
        var bg = Srgb.ToLinear(Theme.Background);
        var sel = Srgb.ToLinear(Theme.Selection);
        var hover = Srgb.ToLinear(Theme.Hover);
        var faceState = _faceStateData;
        var faceColor = _faceColorData;
        var ortho = _cam.Ortho;
        var P = m.Positions;
        var N = m.Normals;
        var F = m.VertexFace;
        var I = m.Indices;
        // Orthographic views have a constant view and half vector.
        double ox0 = 0, oy0 = 0, oz0 = 1;
        HalfVector(ox0, oy0, oz0, out var ohx, out var ohy, out var ohz);
        // Per-triangle resolved colour/state, set in the triangle loop.
        var flatFill = false;
        double fr = 0, fg = 0, fb = 0, fa = 1;
        var baseR = color[0]; var baseG = color[1]; var baseB = color[2];
        double tintR = 0, tintG = 0, tintB = 0, tintMix = 0;
        // Orthographic triangles whose vertex normals agree have one colour everywhere.
        var constShade = false;
        double cfR = 0, cfG = 0, cfB = 0, ckR = 0, ckG = 0, ckB = 0;

        void ShadeConst(double nx, double ny, double nz, out double cr, out double cg, out double cb)
        {
            var nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl > 0) { var inv = 1 / nl; nx *= inv; ny *= inv; nz *= inv; }
            ShadeSurface(nx, ny, nz, ox0, oy0, oz0, ohx, ohy, ohz, baseR, baseG, baseB, out cr, out cg, out cb);
            if (tintMix > 0)
            {
                cr += (tintR - cr) * tintMix; cg += (tintG - cg) * tintMix; cb += (tintB - cb) * tintMix;
            }
        }

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            if (clip != null)
            {
                var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
                var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
                var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
                if (wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            }
            if (depthOnly) return StorePixel(t, x, y, 0, 0, 0, 1);
            if (flatFill) return StorePixel(t, x, y, fr, fg, fb, fa);
            if (constShade)
            {
                return front
                    ? StorePixel(t, x, y, cfR, cfG, cfB, alpha)
                    : StorePixel(t, x, y, ckR, ckG, ckB, alpha);
            }
            // Shaded
            var nx = _cV0.X + p1 * _cD1.X + p2 * _cD2.X;
            var ny = _cV0.Y + p1 * _cD1.Y + p2 * _cD2.Y;
            var nz = _cV0.Z + p1 * _cD1.Z + p2 * _cD2.Z;
            var nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl > 0) { var inv = 1 / nl; nx *= inv; ny *= inv; nz *= inv; }
            if (!front) { nx = -nx; ny = -ny; nz = -nz; }
            double vx, vy, vz, hx, hy, hz;
            if (ortho)
            {
                vx = ox0; vy = oy0; vz = oz0; hx = ohx; hy = ohy; hz = ohz;
            }
            else
            {
                var pvx = -(p0 * _bV0.X + p1 * _bV1.X + p2 * _bV2.X);
                var pvy = -(p0 * _bV0.Y + p1 * _bV1.Y + p2 * _bV2.Y);
                var pvz = -(p0 * _bV0.Z + p1 * _bV1.Z + p2 * _bV2.Z);
                var vl = Math.Sqrt(pvx * pvx + pvy * pvy + pvz * pvz);
                if (vl > 0) { var inv = 1 / vl; vx = pvx * inv; vy = pvy * inv; vz = pvz * inv; }
                else { vx = 0; vy = 0; vz = 0; }
                HalfVector(vx, vy, vz, out hx, out hy, out hz);
            }
            ShadeSurface(nx, ny, nz, vx, vy, vz, hx, hy, hz, baseR, baseG, baseB, out var cr, out var cg, out var cb);
            if (tintMix > 0)
            {
                cr += (tintR - cr) * tintMix; cg += (tintG - cg) * tintMix; cb += (tintB - cb) * tintMix;
            }
            return StorePixel(t, x, y, cr, cg, cb, alpha);
        }

        for (var i = 0; i + 2 < I.Length; i += 3)
        {
            uint i0 = I[i], i1 = I[i + 1], i2 = I[i + 2];
            var fi = (int)(F[i0] + 0.5);
            baseR = color[0]; baseG = color[1]; baseB = color[2];
            var st = 0;
            var ghostFace = false;
            if (useState)
            {
                if (fi * 4 + 3 < faceColor.Length && faceColor[fi * 4 + 3] > 0)
                {
                    baseR = Srgb.ToLinear(faceColor[fi * 4]);
                    baseG = Srgb.ToLinear(faceColor[fi * 4 + 1]);
                    baseB = Srgb.ToLinear(faceColor[fi * 4 + 2]);
                }
                st = fi < faceState.Length ? faceState[fi] : 0;
                if ((st & STATE_HIDDEN) != 0) continue;
                ghostFace = (st & STATE_DIMMED) != 0 && (st & (STATE_SELECTED | STATE_HOVER)) == 0;
            }
            // Shaded frames draw the ghosted faces in their own blended pass after this one; the
            // line styles keep filling them flat like every other face.
            if (flat == 0 && ghostFace != ghost) continue;
            if (flat != 0)
            {
                // Line styles: faces hide what is behind them in the background colour
                // (1) or are not drawn at all (2, wireframe); a selected or hovered face
                // still gets a light tint of the shaded style's colour.
                if (flat == 2 && (st & 3) == 0) continue;
                double tr = 0, tg = 0, tb = 0, k;
                if ((st & STATE_SELECTED) != 0) { tr = sel[0]; tg = sel[1]; tb = sel[2]; k = 0.3; }
                else if ((st & STATE_HOVER) != 0) { tr = hover[0]; tg = hover[1]; tb = hover[2]; k = 0.18; }
                else k = 0;
                flatFill = true;
                if (flat == 2) { fr = tr; fg = tg; fb = tb; fa = k; }
                else
                {
                    fr = bg[0] + (tr - bg[0]) * k;
                    fg = bg[1] + (tg - bg[1]) * k;
                    fb = bg[2] + (tb - bg[2]) * k;
                    fa = 1.0;
                }
            }
            else
            {
                flatFill = false;
                if ((st & STATE_SELECTED) != 0) { tintR = sel[0]; tintG = sel[1]; tintB = sel[2]; tintMix = 0.62; }
                else if ((st & STATE_HOVER) != 0) { tintR = hover[0]; tintG = hover[1]; tintB = hover[2]; tintMix = 0.45; }
                else { tintMix = 0; }
            }
            var w0 = World(P, i0);
            var w1 = World(P, i1);
            var w2 = World(P, i2);
            var c0 = Mul(vp, w0);
            var c1 = Mul(vp, w1);
            var c2 = Mul(vp, w2);
            if (BandMissTri(c0, c1, c2)) continue;
            _aV0 = w0; _aV1 = w1; _aV2 = w2;
            if (depthOnly)
            {
                constShade = false;
            }
            else
            {
                _bV0 = MulPoint(view, w0); _bV1 = MulPoint(view, w1); _bV2 = MulPoint(view, w2);
                _cV0 = MulDir(view, Normal(N, i0)); _cV1 = MulDir(view, Normal(N, i1)); _cV2 = MulDir(view, Normal(N, i2));
                _cD1 = new Vec3(_cV1.X - _cV0.X, _cV1.Y - _cV0.Y, _cV1.Z - _cV0.Z);
                _cD2 = new Vec3(_cV2.X - _cV0.X, _cV2.Y - _cV0.Y, _cV2.Z - _cV0.Z);
                constShade = flat == 0 && ortho && _cV0 == _cV1 && _cV1 == _cV2;
                if (constShade)
                {
                    ShadeConst(_cV0.X, _cV0.Y, _cV0.Z, out cfR, out cfG, out cfB);
                    ShadeConst(-_cV0.X, -_cV0.Y, -_cV0.Z, out ckR, out ckG, out ckB);
                }
            }
            _flatIdx = fi;
            RasterTri(t, c0, c1, c2, Frag);
        }
    }

    private void DrawSolid(Target t, SolidBatch solid, Mat4 vp, Mat4 view, double[]? clip)
    {
        var ortho = _cam.Ortho;
        var P = solid.Positions;
        var N = solid.Normals;
        var C = solid.Colors;
        var I = solid.Indices;

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (clip != null && wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            var nx = p0 * _cV0.X + p1 * _cV1.X + p2 * _cV2.X;
            var ny = p0 * _cV0.Y + p1 * _cV1.Y + p2 * _cV2.Y;
            var nz = p0 * _cV0.Z + p1 * _cV1.Z + p2 * _cV2.Z;
            var nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl > 0) { nx /= nl; ny /= nl; nz /= nl; }
            if (!front) { nx = -nx; ny = -ny; nz = -nz; }
            double vx, vy, vz;
            if (ortho) { vx = 0; vy = 0; vz = 1; }
            else
            {
                var pvx = -(p0 * _bV0.X + p1 * _bV1.X + p2 * _bV2.X);
                var pvy = -(p0 * _bV0.Y + p1 * _bV1.Y + p2 * _bV2.Y);
                var pvz = -(p0 * _bV0.Z + p1 * _bV1.Z + p2 * _bV2.Z);
                var vl = Math.Sqrt(pvx * pvx + pvy * pvy + pvz * pvz);
                if (vl > 0) { vx = pvx / vl; vy = pvy / vl; vz = pvz / vl; }
                else { vx = 0; vy = 0; vz = 0; }
            }
            HalfVector(vx, vy, vz, out var hx, out var hy, out var hz);
            ShadeSurface(nx, ny, nz, vx, vy, vz, hx, hy, hz,
                p0 * _k0.R + p1 * _k1.R + p2 * _k2.R,
                p0 * _k0.G + p1 * _k1.G + p2 * _k2.G,
                p0 * _k0.B + p1 * _k1.B + p2 * _k2.B,
                out var br, out var bgc, out var bb);
            return StorePixel(t, x, y, br, bgc, bb, 1.0);
        }

        for (var i = 0; i + 2 < I.Length; i += 3)
        {
            uint i0 = I[i], i1 = I[i + 1], i2 = I[i + 2];
            var w0 = World(P, i0);
            var w1 = World(P, i1);
            var w2 = World(P, i2);
            var c0 = Mul(vp, w0);
            var c1 = Mul(vp, w1);
            var c2 = Mul(vp, w2);
            if (BandMissTri(c0, c1, c2)) continue;
            _aV0 = w0; _aV1 = w1; _aV2 = w2;
            _bV0 = MulPoint(view, w0); _bV1 = MulPoint(view, w1); _bV2 = MulPoint(view, w2);
            _cV0 = MulDir(view, Normal(N, i0)); _cV1 = MulDir(view, Normal(N, i1)); _cV2 = MulDir(view, Normal(N, i2));
            _k0 = Col(C, i0); _k1 = Col(C, i1); _k2 = Col(C, i2);
            RasterTri(t, c0, c1, c2, Frag);
        }
    }

    private struct Col4
    {
        public double R, G, B, A;
    }

    private static Col4 Col(byte[] colors, uint i)
    {
        var o = (int)i * 4;
        if (o + 3 >= colors.Length) return new Col4 { A = 1 };
        return new Col4 { R = Srgb.ToLinear(colors[o]), G = Srgb.ToLinear(colors[o + 1]), B = Srgb.ToLinear(colors[o + 2]), A = colors[o + 3] / 255.0 };
    }

    private void DrawSegs(Target t, float[] positions, float[]? ids, byte[]? colors, double[] color, double width, double[]? clip, bool useState, bool useColor, bool fromColor, double bias, double pull, double dash, bool onlyStates, float[]? pulls = null, bool ghost = false)
    {
        var edgeState = _edgeStateData;
        var sel = Srgb.ToLinear(Theme.Selection);
        var hover = Srgb.ToLinear(Theme.Hover);
        var wDev = width * RasterDpr;
        var dashDev = dash * RasterDpr;
        var halfW = _width / 2.0;
        var halfH = _height / 2.0;
        var vp = _cam.ViewProj();
        var eye = _cam.Eye;
        var back = _cam.Back;
        var ortho = _cam.Ortho;
        var count = positions.Length / 6;

        // The world-space pull towards the viewer: along the view axis for an ortho camera, which
        // leaves the projection alone, or along the end's own view ray for a perspective one, which
        // does. Either way the line only moves in depth, never sideways across the face it sits on.
        Vec3 TowardViewer(Vec3 p, double pull)
        {
            if (pull == 0) return p;
            if (ortho) return new Vec3(p.X + back.X * pull, p.Y + back.Y * pull, p.Z + back.Z * pull);
            var dx = eye.X - p.X; var dy = eye.Y - p.Y; var dz = eye.Z - p.Z;
            var l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (l <= 1e-12) return p;
            var k = pull / l;
            return new Vec3(p.X + dx * k, p.Y + dy * k, p.Z + dz * k);
        }

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (clip != null && wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            var dist = p0 * _s0 + p1 * _s1 + p2 * _s2;
            if (dashDev > 0 && dist % (dashDev * 2) > dashDev) return false;
            double r, g, b, a;
            if (fromColor)
            {
                if (useColor && colors != null && _segIndex * 4 + 3 < colors.Length)
                {
                    var o = _segIndex * 4;
                    r = Srgb.ToLinear(colors[o]); g = Srgb.ToLinear(colors[o + 1]); b = Srgb.ToLinear(colors[o + 2]); a = colors[o + 3] / 255.0;
                }
                else { r = color[0]; g = color[1]; b = color[2]; a = color[3]; }
            }
            else { r = color[0]; g = color[1]; b = color[2]; a = color[3]; }
            if (useState)
            {
                var st = _segId >= 0 && _segId < edgeState.Length ? edgeState[_segId] : (byte)0;
                if ((st & STATE_HIDDEN) != 0) return false;
                var selected = (st & STATE_SELECTED) != 0;
                var hovered = (st & STATE_HOVER) != 0;
                var dimmed = (st & STATE_DIMMED) != 0;
                if (ghost)
                {
                    if (onlyStates || selected || hovered || !dimmed) return false;
                    a = DimAlpha;
                }
                else
                {
                    if (!onlyStates && !selected && !hovered && dimmed) return false;
                    if (selected) { r = sel[0]; g = sel[1]; b = sel[2]; a = 1; }
                    else if (hovered) { r = hover[0]; g = hover[1]; b = hover[2]; a = 1; }
                }
            }
            return StorePixel(t, x, y, r, g, b, a);
        }

        if (onlyStates) _blend = true;
        Span<(double X, double Y, double Z, double W, Vec3 World, double Dist)> quads = stackalloc (double, double, double, double, Vec3, double)[4];
        for (var i = 0; i < count; i++)
        {
            var o = i * 6;
            var A = new Vec3(positions[o], positions[o + 1], positions[o + 2]);
            var B = new Vec3(positions[o + 3], positions[o + 4], positions[o + 5]);
            var segPull = pull;
            if (pulls is { Length: > 0 } && ids != null && i * 2 < ids.Length)
            {
                var pid = (int)(ids[i * 2] + 0.5);
                if ((uint)pid < (uint)pulls.Length) segPull = pulls[pid];
            }
            var ca = Mul(vp, TowardViewer(A, segPull));
            var cb = Mul(vp, TowardViewer(B, segPull));
            if (ca.W <= 1e-9 || cb.W <= 1e-9) continue;
            if (_bandActive)
            {
                var ya = ScreenY(ca);
                var yb = ScreenY(cb);
                if (Math.Max(ya, yb) + wDev + 2 < _bandY0 || Math.Min(ya, yb) - wDev - 2 > _bandY1) continue;
            }
            var sax = ca.X / ca.W * halfW; var say = ca.Y / ca.W * halfH;
            var sbx = cb.X / cb.W * halfW; var sby = cb.Y / cb.W * halfH;
            var dx = sbx - sax; var dy = sby - say;
            var l = Math.Sqrt(dx * dx + dy * dy);
            double dirx = l > 1e-6 ? dx / l : 1, diry = l > 1e-6 ? dy / l : 0;
            var nrmx = -diry; var nrmy = dirx;
            _segId = ids != null && i * 2 < ids.Length ? (int)(ids[i * 2] + 0.5) : 0;
            _segIndex = i;
            // Quad corners: (x along the segment 0..1, y across -1..1).
            for (var k = 0; k < 4; k++)
            {
                double xAlong = k >= 2 ? 1 : 0;
                double side = (k & 1) == 0 ? -1 : 1;
                var cx = ca.X + (cb.X - ca.X) * xAlong;
                var cy = ca.Y + (cb.Y - ca.Y) * xAlong;
                var cz = ca.Z + (cb.Z - ca.Z) * xAlong;
                var cw = ca.W + (cb.W - ca.W) * xAlong;
                var offx = nrmx * side * wDev * 0.5 + dirx * (xAlong * 2 - 1) * wDev * 0.5;
                var offy = nrmy * side * wDev * 0.5 + diry * (xAlong * 2 - 1) * wDev * 0.5;
                cx += offx / halfW * cw;
                cy += offy / halfH * cw;
                cz -= bias * cw;
                quads[k] = (cx, cy, cz, cw, Vec.Lerp(A, B, xAlong), xAlong * l);
            }
            // Triangle strip (0,1,2),(2,1,3): (0,-1),(1,-1),(0,1),(1,1).
            SegmentTri(t, quads[0], quads[1], quads[2], Frag);
            SegmentTri(t, quads[2], quads[1], quads[3], Frag);
        }
        if (onlyStates) _blend = false;
    }

    private void SegmentTri(Target t, (double X, double Y, double Z, double W, Vec3 World, double Dist) a,
        (double X, double Y, double Z, double W, Vec3 World, double Dist) b,
        (double X, double Y, double Z, double W, Vec3 World, double Dist) c, Fragment frag)
    {
        _aV0 = a.World; _aV1 = b.World; _aV2 = c.World;
        _s0 = a.Dist; _s1 = b.Dist; _s2 = c.Dist;
        RasterTri(t, new ClipPoint(a.X, a.Y, a.Z, a.W), new ClipPoint(b.X, b.Y, b.Z, b.W), new ClipPoint(c.X, c.Y, c.Z, c.W), frag);
    }

    private void DrawLineBatch(Target t, LineBatch b, Mat4 vp, double[]? clip)
    {
        DrawSegs(t, b.Positions, b.Ids, b.Colors, new[] { 0.0, 0.0, 0.0, 1.0 }, b.Width,
            b.Clip == false ? null : clip, false, true, true, b.Bias ?? 4e-5, 0, b.Dash ?? 0, false);
    }

    private void DrawPointBatch(Target t, PointBatch b, Mat4 vp, double[]? clip)
    {
        DrawPoints(t, b.Positions, b.Colors, b.SizeStyle, vp, clip, 1e-4, 1);
    }

    private void DrawPoints(Target t, float[] positions, byte[] colors, float[] sizeStyle, Mat4 vp, double[]? clip, double bias, int mode)
    {
        var halfW = _width / 2.0;
        var halfH = _height / 2.0;
        var count = positions.Length / 3;
        var ortho = _cam.Ortho;
        var view = _cam.View();

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (clip != null && wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            if (mode == 2)
            {
                // Pick point: id is the instance index.
                WritePick(t, x, y, (3u << 28) | (uint)_ptIndex, -(view[2] * wx + view[6] * wy + view[10] * wz + view[14]));
                return true;
            }
            var u = p0 * _cV0.X + p1 * _cV1.X + p2 * _cV2.X;
            var v = p0 * _cV0.Y + p1 * _cV1.Y + p2 * _cV2.Y;
            var r = Math.Sqrt(u * u + v * v);
            if (_ptStyle == 1 && r > 1) return false;
            if (_ptStyle == 2 && (r > 1 || r < 0.55)) return false;
            return StorePixel(t, x, y, _k0.R, _k0.G, _k0.B, _k0.A);
        }

        Span<ClipPoint> corners = stackalloc ClipPoint[4];
        Span<Vec3> uvs = stackalloc Vec3[4];
        for (var i = 0; i < count; i++)
        {
            var p = new Vec3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]);
            var cp = Mul(vp, p);
            if (cp.W <= 1e-9) continue;
            var size = mode == 2 ? 11 * RasterDpr : sizeStyle[i * 2] * RasterDpr;
            if (_bandActive)
            {
                var ys = ScreenY(cp);
                if (ys + size + 2 < _bandY0 || ys - size - 2 > _bandY1) continue;
            }
            _ptIndex = i;
            _ptStyle = mode == 2 ? 0 : (int)(sizeStyle[i * 2 + 1] + 0.5);
            if (mode != 2) _k0 = Col(colors, (uint)i);
            for (var k = 0; k < 4; k++)
            {
                double ux = (k & 1) == 0 ? -1 : 1;
                double uy = k < 2 ? -1 : 1;
                corners[k] = new ClipPoint(
                    cp.X + ux * size * 0.5 / halfW * cp.W,
                    cp.Y + uy * size * 0.5 / halfH * cp.W,
                    cp.Z - bias * cp.W,
                    cp.W);
                uvs[k] = new Vec3(ux, uy, 0);
            }
            PointTri(t, corners[0], corners[1], corners[2], uvs[0], uvs[1], uvs[2], p, Frag);
            PointTri(t, corners[2], corners[1], corners[3], uvs[2], uvs[1], uvs[3], p, Frag);
        }
    }

    private void PointTri(Target t, ClipPoint a, ClipPoint b, ClipPoint c, Vec3 uvA, Vec3 uvB, Vec3 uvC, Vec3 world, Fragment frag)
    {
        _aV0 = world; _aV1 = world; _aV2 = world;
        _cV0 = uvA; _cV1 = uvB; _cV2 = uvC;
        RasterTri(t, a, b, c, frag);
    }

    private void DrawTriBatch(Target t, TriBatch b, Mat4 vp)
    {
        var P = b.Positions;
        var C = b.Colors;

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var r = p0 * _k0.R + p1 * _k1.R + p2 * _k2.R;
            var g = p0 * _k0.G + p1 * _k1.G + p2 * _k2.G;
            var bb = p0 * _k0.B + p1 * _k1.B + p2 * _k2.B;
            var a = p0 * _k0.A + p1 * _k1.A + p2 * _k2.A;
            return StorePixel(t, x, y, r, g, bb, a);
        }

        for (var i = 0; i + 2 < P.Length / 3; i += 3)
        {
            var c0 = Mul(vp, new Vec3(P[i * 3], P[i * 3 + 1], P[i * 3 + 2]));
            var c1 = Mul(vp, new Vec3(P[(i + 1) * 3], P[(i + 1) * 3 + 1], P[(i + 1) * 3 + 2]));
            var c2 = Mul(vp, new Vec3(P[(i + 2) * 3], P[(i + 2) * 3 + 1], P[(i + 2) * 3 + 2]));
            if (BandMissTri(c0, c1, c2)) continue;
            _k0 = Col(C, (uint)i); _k1 = Col(C, (uint)(i + 1)); _k2 = Col(C, (uint)(i + 2));
            RasterTri(t, c0, c1, c2, Frag);
        }
    }

    // ---- rasterizer ----

    private delegate bool Fragment(int x, int y, float z, double p0, double p1, double p2, bool front);

    private sealed class Target
    {
        public int W, H, Ox, Oy;
        public uint[]? Color;
        public float[] Depth = Array.Empty<float>();
        public byte[]? Stencil;
        public uint[]? Ids;
        public float[]? EyeDepth;
    }

    private Target MainTarget() => new()
    {
        W = _width, H = _height, Ox = 0, Oy = 0, Color = _pixels, Depth = _depth, Stencil = _stencil,
    };

    private readonly struct ClipPoint
    {
        public readonly double X, Y, Z, W;
        public ClipPoint(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }
    }

    private readonly record struct ScreenVert(double X, double Y, double Z, double InvW);

    private ScreenVert ToScreen(ClipPoint c)
    {
        var iw = c.W != 0 ? 1 / c.W : 0;
        var x = (c.X * iw * 0.5 + 0.5) * _width;
        var y = (1 - (c.Y * iw * 0.5 + 0.5)) * _height;
        var z = c.Z * iw * 0.5 + 0.5;
        return new ScreenVert(x, y, z, iw);
    }

    private static ClipPoint Mul(Mat4 m, double x, double y, double z) => new(
        m[0] * x + m[4] * y + m[8] * z + m[12],
        m[1] * x + m[5] * y + m[9] * z + m[13],
        m[2] * x + m[6] * y + m[10] * z + m[14],
        m[3] * x + m[7] * y + m[11] * z + m[15]);

    private static ClipPoint Mul(Mat4 m, Vec3 p) => Mul(m, p.X, p.Y, p.Z);

    private static ClipPoint Mul(Mat4 m, float[] positions, uint index)
    {
        var o = (int)index * 3;
        return Mul(m, positions[o], positions[o + 1], positions[o + 2]);
    }

    private static Vec3 World(float[] positions, uint index)
    {
        var o = (int)index * 3;
        return new Vec3(positions[o], positions[o + 1], positions[o + 2]);
    }

    private static Vec3 Normal(float[] normals, uint index)
    {
        var o = (int)index * 3;
        if (o + 2 >= normals.Length) return new Vec3(0, 0, 1);
        return new Vec3(normals[o], normals[o + 1], normals[o + 2]);
    }

    private static Vec3 MulPoint(Mat4 m, Vec3 p) => new(
        m[0] * p.X + m[4] * p.Y + m[8] * p.Z + m[12],
        m[1] * p.X + m[5] * p.Y + m[9] * p.Z + m[13],
        m[2] * p.X + m[6] * p.Y + m[10] * p.Z + m[14]);

    private static Vec3 MulDir(Mat4 m, Vec3 d) => new(
        m[0] * d.X + m[4] * d.Y + m[8] * d.Z,
        m[1] * d.X + m[5] * d.Y + m[9] * d.Z,
        m[2] * d.X + m[6] * d.Y + m[10] * d.Z);

    // GL state emulation (only the switches the renderer sets).
    private bool _depthTest = true;
    private int _depthFunc;
    private bool _depthMask = true;
    private bool _blend;
    // Ghost passes blend on the encoded sRGB bytes, which is the GPU's UNorm blend; _blend is the
    // rasteriser's own linear-light blend for the preview and batch overlays.
    private bool _blendEncoded;
    // The ghost face pass blends once per pixel: the rasteriser counts a pixel on a shared triangle
    // edge in both triangles, which would otherwise double-blend every mesh diagonal.
    private bool _blendOnce;
    private bool _colorMask = true;
    private bool _stencilTest;
    private int _stencilRef;
    private int _stencilMask = 0xff;
    private bool _markCaps;
    // A flat push-back for faces, in depth units: separates coplanar passes and lets the edge
    // overlay, which pulls itself towards the viewer by the edge's pull distance (the mesh's chord
    // tolerance for curved geometry), win on the face it outlines. Deliberately without a slope
    // term: at a grazing view the depth slope reaches millimetres per pixel, and scaling it pushed
    // a cover face back past the hidden edges behind it.
    private double _polyUnits;
    private const int DepthLequal = 0, DepthAlways = 1, DepthGreater = 2;

    private void ResetGlState()
    {
        _depthTest = true;
        _depthFunc = DepthLequal;
        _depthMask = true;
        _blend = false;
        _blendEncoded = false;
        _blendOnce = false;
        _colorMask = true;
        _stencilTest = false;
        _markCaps = false;
        _polyUnits = 0;
    }

    private void EnablePolyOffset(double units)
    {
        _polyUnits = units;
    }

    private void DisablePolyOffset()
    {
        _polyUnits = 0;
    }

    // Per-fragment attributes of the triangle being rasterized.
    private Vec3 _aV0, _aV1, _aV2;
    private Vec3 _bV0, _bV1, _bV2;
    private Vec3 _cV0, _cV1, _cV2;
    private Vec3 _cD1, _cD2;
    private double _s0, _s1, _s2;
    private Col4 _k0, _k1, _k2;
    private int _flatIdx;
    private int _segId, _segIndex;
    private int _ptIndex, _ptStyle;

    private static bool DepthPass(int func, float z, float refZ) => func switch
    {
        DepthAlways => true,
        DepthGreater => z > refZ,
        _ => z <= refZ,
    };

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static uint Pack(double r, double g, double b, double a)
    {
        static uint C(double v) => v <= 0 ? 0u : v >= 1 ? 255u : (uint)(v * 255 + 0.5);
        return (C(a) << 24) | ((uint)Srgb.Encode(r) << 16) | ((uint)Srgb.Encode(g) << 8) | Srgb.Encode(b);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private bool StorePixel(Target t, int x, int y, double r, double g, double b, double a)
    {
        var idx = y * t.W + x;
        if (t.Color != null && _colorMask)
        {
            if (_blendEncoded)
            {
                if (_blendOnce)
                {
                    if (_ghostMask[idx] != 0) return false;
                    _ghostMask[idx] = 1;
                }
                // Ghost pass: source alpha over the encoded destination byte, rounded to even like
                // the fixed-function blend on the GPU's UNorm target.
                var dst = t.Color[idx];
                var dr = (int)((dst >> 16) & 255);
                var dg = (int)((dst >> 8) & 255);
                var db = (int)(dst & 255);
                var inv = 1 - a;
                var cr = (uint)Math.Round(Srgb.Encode(r) * a + dr * inv, MidpointRounding.ToEven);
                var cg = (uint)Math.Round(Srgb.Encode(g) * a + dg * inv, MidpointRounding.ToEven);
                var cb = (uint)Math.Round(Srgb.Encode(b) * a + db * inv, MidpointRounding.ToEven);
                t.Color[idx] = 0xFF000000u | (cr << 16) | (cg << 8) | cb;
            }
            else if (_blend)
            {
                var dst = t.Color[idx];
                var dr = Srgb.ToLinear((byte)((dst >> 16) & 255));
                var dg = Srgb.ToLinear((byte)((dst >> 8) & 255));
                var db = Srgb.ToLinear((byte)(dst & 255));
                r = r * a + dr * (1 - a);
                g = g * a + dg * (1 - a);
                b = b * a + db * (1 - a);
                t.Color[idx] = Pack(r, g, b, 1);
            }
            else t.Color[idx] = Pack(r, g, b, 1);
        }
        return true;
    }

    private static void WritePick(Target t, int x, int y, uint id, double eyeDepth)
    {
        var idx = y * t.W + x;
        if (t.Ids != null) t.Ids[idx] = id;
        if (t.EyeDepth != null) t.EyeDepth[idx] = (float)eyeDepth;
    }

    private bool _fragZOverrideOn;
    private float _fragZOverride;

    private void RasterTri(Target t, ClipPoint ca, ClipPoint cb, ClipPoint cc, Fragment frag)
    {
        if (ca.W <= 1e-9 || cb.W <= 1e-9 || cc.W <= 1e-9) return;
        var a = ToScreen(ca);
        var b = ToScreen(cb);
        var c = ToScreen(cc);
        var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        if (Math.Abs(area) < 1e-12) return;
        var front = area < 0;
        var ox = t.Ox;
        var oy = t.Oy;
        var x0 = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5) - ox);
        var x1 = Math.Min(t.W - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) + 0.5) - ox);
        var y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5) - oy);
        var y1 = Math.Min(t.H - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) + 0.5) - oy);
        if (_bandActive && oy == 0)
        {
            if (y0 < _bandY0) y0 = _bandY0;
            if (y1 >= _bandY1) y1 = _bandY1 - 1;
        }
        if (x0 > x1 || y0 > y1) return;
        var offset = _polyUnits;
        var depthTest = _depthTest;
        var depthFunc = _depthFunc;
        var depthMask = _depthMask;
        var stencilTest = _stencilTest;
        var stencilRef = _stencilRef & _stencilMask;
        var stencilMask = _stencilMask;
        var markCaps = _markCaps;
        var depth = t.Depth;
        var tWidth = t.W;
        var invArea = 1.0 / area;
        // Barycentric weights are linear in screen space: step them along each row.
        var stepL0 = (b.Y - c.Y) * invArea;
        var stepL1 = (c.Y - a.Y) * invArea;
        var dzA = a.Z - c.Z;
        var dzB = b.Z - c.Z;
        var zBase = c.Z + offset;
        var perspective = a.InvW != b.InvW || b.InvW != c.InvW;
        var aw = a.InvW;
        var bw = b.InvW;
        var cw = c.InvW;
        var px0 = x0 + ox + 0.5;
        if (depthTest && depthMask && depthFunc == DepthLequal && !stencilTest && !markCaps && !perspective && t.Color != null)
        {
            for (var y = y0; y <= y1; y++)
            {
                double py = y + oy + 0.5;
                var l0 = (b.X * (c.Y - py) - c.X * (b.Y - py) + px0 * (b.Y - c.Y)) * invArea;
                var l1 = (c.X * (a.Y - py) - a.X * (c.Y - py) + px0 * (c.Y - a.Y)) * invArea;
                var rowBase = y * tWidth;
                for (var x = x0; x <= x1; x++, l0 += stepL0, l1 += stepL1)
                {
                    var l2 = 1 - l0 - l1;
                    if (l0 < 0 || l1 < 0 || l2 < 0) continue;
                    var z = (float)(zBase + l0 * dzA + l1 * dzB);
                    var idx = rowBase + x;
                    if (!(z <= depth[idx])) continue;
                    if (!frag(x, y, z, l0, l1, l2, front)) continue;
                    depth[idx] = z;
                }
            }
            return;
        }
        for (var y = y0; y <= y1; y++)
        {
            double py = y + oy + 0.5;
            var l0 = (b.X * (c.Y - py) - c.X * (b.Y - py) + px0 * (b.Y - c.Y)) * invArea;
            var l1 = (c.X * (a.Y - py) - a.X * (c.Y - py) + px0 * (c.Y - a.Y)) * invArea;
            var rowBase = y * tWidth;
            for (var x = x0; x <= x1; x++, l0 += stepL0, l1 += stepL1)
            {
                var l2 = 1 - l0 - l1;
                if (l0 < 0 || l1 < 0 || l2 < 0) continue;
                var z = (float)(zBase + l0 * dzA + l1 * dzB);
                var idx = rowBase + x;
                if (depthTest && !DepthPass(depthFunc, z, depth[idx])) continue;
                if (stencilTest && (t.Stencil![idx] & stencilMask) != stencilRef) continue;
                double p0, p1, p2;
                if (!perspective)
                {
                    p0 = l0; p1 = l1; p2 = l2;
                }
                else
                {
                    var q0 = l0 * aw;
                    var q1 = l1 * bw;
                    var q2 = l2 * cw;
                    var sum = q0 + q1 + q2;
                    var inv = sum == 0 ? 1 : 1 / sum;
                    p0 = q0 * inv; p1 = q1 * inv; p2 = q2 * inv;
                }
                _fragZOverrideOn = false;
                var wrote = frag(x, y, z, p0, p1, p2, front);
                if (!wrote) continue;
                if (markCaps && t.Stencil != null) t.Stencil[idx] = front ? (byte)0 : (byte)1;
                if (depthTest && depthMask) depth[idx] = _fragZOverrideOn ? _fragZOverride : z;
            }
        }
    }

    // ---- capture ----

    /// <summary>Draws a frame now and returns it as JPEG bytes, scaled so its longer side is at most maxSide pixels.</summary>
    public byte[]? Capture(double maxSide = 1024)
    {
        if (Lost) return null;
        Draw();
        var scale = Math.Min(1, maxSide / Math.Max(_outW, _outH));
        var ow = Math.Max(1, (int)Math.Round(_outW * scale));
        var oh = Math.Max(1, (int)Math.Round(_outH * scale));
        using var full = ToBitmap(_outPixels, _outW, _outH);
        SKBitmap? scaled = null;
        try
        {
            SKBitmap bmp = full;
            if (ow != _outW || oh != _outH)
            {
                scaled = new SKBitmap(new SKImageInfo(ow, oh, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(scaled))
                {
                    canvas.Clear(SKColors.Black);
                    using var paint = new SKPaint { IsAntialias = false };
                    canvas.DrawBitmap(full, new SKRect(0, 0, ow, oh), paint);
                }
                bmp = scaled;
            }
            using var image = SKImage.FromBitmap(bmp);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            return data.ToArray();
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    /// <summary>Copies the frame buffer into a BGRA bitmap of the renderer's size (for a host canvas).</summary>
    public void CopyPixelsTo(SKBitmap bitmap)
    {
        var src = MemoryMarshal.AsBytes(_outPixels.AsSpan());
        var dst = bitmap.GetPixelSpan();
        if (dst.Length < src.Length) throw new InvalidOperationException("bitmap too small");
        src.CopyTo(dst);
    }

    private static SKBitmap ToBitmap(uint[] pixels, int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var src = MemoryMarshal.AsBytes(pixels.AsSpan());
        var dst = bmp.GetPixelSpan();
        if (dst.Length < src.Length) throw new InvalidOperationException("bitmap too small");
        src.CopyTo(dst);
        return bmp;
    }

    // ---- picking ----

    private sealed class PickRegion
    {
        public int X0, Y0, W, H, Px, Py;
    }

    private Target? RenderPick(double x, double y, PickWant want, double radius)
    {
        var m = _modelMesh;
        if (m == null || Lost) return null;
        var dpr = RasterDpr;
        var r = (int)Math.Ceiling(radius * dpr);
        var size = r * 2 + 1;
        var px = (int)Math.Floor(x * dpr);
        var py = (int)Math.Floor(y * dpr);
        if (px < 0 || py < 0 || px >= _width || py >= _height) return null;
        var x0 = Math.Max(0, px - r);
        var y0 = Math.Max(0, py - r);
        var w = Math.Min(size, _width - x0);
        var h = Math.Min(size, _height - y0);
        if (w <= 0 || h <= 0) return null;
        var t = new Target
        {
            W = w, H = h, Ox = x0, Oy = y0,
            Depth = new float[w * h],
            Ids = new uint[w * h],
            EyeDepth = new float[w * h],
            Stencil = new byte[w * h],
        };
        Array.Fill(t.Depth, 1f);
        var region = new PickRegion { X0 = x0, Y0 = y0, W = w, H = h, Px = px, Py = py };
        _region = region;

        // State of renderPick: depth LEQUAL, no blending, colour writes on.
        ResetGlState();
        var vp = _cam.ViewProj();
        var view = _cam.View();
        var clip = ClipVec();
        var wire = DisplayStyle == DisplayStyles.Wireframe;
        // The region's triangles, looked up instead of walked: on a large body this is the
        // difference between a hover costing a frame and costing microseconds.
        var tris = PickTris(t, m);

        if (!wire || want.Face)
        {
            var caps = clip != null && !wire;
            PickMeshPass(t, m, vp, view, clip, want.Face, caps, wire, tris);
            if (caps)
            {
                PickCapDepth(t, m, vp, view, clip!, want.Face, tris);
            }
        }
        if (want.Edge && m.EdgePositions.Length >= 6)
        {
            PickSegs(t, m, vp, view, clip, wire);
        }
        if (want.Vertex && m.Vertices.Length >= 9)
        {
            PickPoints(t, m, vp, view, clip, wire);
        }
        ResetGlState();
        _markCaps = false;
        return t;
    }

    private PickRegion? _region;
    private readonly TriTree _pickTree = new();
    private readonly double[] _pickPlanes = new double[16];

    /// <summary>Off in the tests, which compare a tree-assisted pick against the walk it replaced.
    /// Set to false and every pick reads the whole index buffer, as it did before the tree.</summary>
    internal bool PickReject = true;

    /// <summary>Triangles the last pick read out of the tree, which is zero whenever it fell back to
    /// walking the body.</summary>
    internal int PickCandidates => _pickTree.LastCandidates;

    /// <summary>The triangles this pick region can see, or null when it can see enough of the body
    /// that walking is the cheaper answer. The tree is built here, on a model's first pick, because
    /// that is the moment its cost has a hover to hide inside.</summary>
    private ArraySegment<int>? PickTris(Target t, MeshData m)
    {
        if (!PickReject) return null;
        var planes = TryPickPlanes(t);
        if (planes == 0) return null;
        if (!_pickTree.Ready(m)) _pickTree.Build(m);
        return _pickTree.Query(_pickPlanes, planes, out var tris) ? (ArraySegment<int>?)tris : null;
    }

    /// <summary>The four side planes of a pick region: the plane through each edge of its screen box
    /// and the camera, which for an ortho view is the plane carrying that edge along the view
    /// direction. Those device pixels carry the half pixel RasterTri adds around a triangle's screen
    /// box. Depth is deliberately unbounded, because RasterTri drops only a triangle whose w is
    /// non-positive: a region bounded at the near plane would hide the hit from a pick taken while
    /// zoomed into a solid. Fewer than four planes come back when an edge is degenerate or the
    /// projection cannot be inverted, in which case the caller walks the body as it always has.</summary>
    private int TryPickPlanes(Target t)
    {
        var inv = Vec.Invert4(_cam.ViewProj());
        if (inv is null) return 0;
        var nx0 = Math.Max(0, t.Ox - 1) / (double)_width * 2 - 1;
        var nx1 = Math.Min(_width, t.Ox + t.W + 1) / (double)_width * 2 - 1;
        var ny0 = 1 - Math.Min(_height, t.Oy + t.H + 1) / (double)_height * 2;
        var ny1 = 1 - Math.Max(0, t.Oy - 1) / (double)_height * 2;
        Span<Vec3> c = stackalloc Vec3[4];
        for (var i = 0; i < 4; i++)
        {
            var x = (i & 1) == 0 ? nx0 : nx1;
            var y = (i & 2) == 0 ? ny0 : ny1;
            c[i] = Vec.TransformPoint(inv, new Vec3(x, y, -1));
            if (!double.IsFinite(c[i].X) || !double.IsFinite(c[i].Y) || !double.IsFinite(c[i].Z)) return 0;
        }
        var mid = Vec.TransformPoint(inv, new Vec3((nx0 + nx1) / 2, (ny0 + ny1) / 2, -1));
        if (!double.IsFinite(mid.X) || !double.IsFinite(mid.Y) || !double.IsFinite(mid.Z)) return 0;

        var ortho = _cam.Ortho;
        var sweep = new Vec3(-_cam.Back.X, -_cam.Back.Y, -_cam.Back.Z);
        var eye = _cam.Eye;
        Span<int> edge = stackalloc[] { 0, 2, 1, 3, 0, 1, 2, 3 };
        var n = 0;
        for (var i = 0; i < 4; i++)
        {
            var a = c[edge[i * 2]];
            var b = c[edge[i * 2 + 1]];
            // The edge and the direction it sweeps out the region bound one plane each.
            var dir = ortho ? sweep : new Vec3(eye.X - a.X, eye.Y - a.Y, eye.Z - a.Z);
            var ex = b.X - a.X; var ey = b.Y - a.Y; var ez = b.Z - a.Z;
            var px = ey * dir.Z - ez * dir.Y;
            var py = ez * dir.X - ex * dir.Z;
            var pz = ex * dir.Y - ey * dir.X;
            var len = Math.Sqrt(px * px + py * py + pz * pz);
            if (len < 1e-12) continue;
            px /= len; py /= len; pz /= len;
            // Inward-facing, so the region's own centre ray is on the inside of all four.
            if (px * (mid.X - a.X) + py * (mid.Y - a.Y) + pz * (mid.Z - a.Z) < 0) { px = -px; py = -py; pz = -pz; }
            var p = n * 4;
            _pickPlanes[p] = px; _pickPlanes[p + 1] = py; _pickPlanes[p + 2] = pz;
            _pickPlanes[p + 3] = -(px * a.X + py * a.Y + pz * a.Z);
            n++;
        }
        return n;
    }

    private void PickMeshPass(Target t, MeshData m, Mat4 vp, Mat4 view, double[]? clip, bool wantFace,
        bool caps, bool wire, ArraySegment<int>? tris)
    {
        var P = m.Positions;
        var F = m.VertexFace;
        var I = m.Indices;
        var faceState = _faceStateData;

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (clip != null && wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            var fi = _flatIdx;
            var st = fi < faceState.Length ? faceState[fi] : 0;
            if ((st & STATE_HIDDEN) != 0) return false;
            if (wantFace)
            {
                var eye = -(p0 * _bV0.Z + p1 * _bV1.Z + p2 * _bV2.Z);
                WritePick(t, x, y, (1u << 28) | (uint)fi, eye);
            }
            return true;
        }

        if (!wire) EnablePolyOffset(FacePolyOffset);
        _markCaps = caps;
        // The tree's answer, or the whole body: either way the triangles are visited in index order,
        // so RasterTri receives the sequence it has always received.
        var list = tris ?? default;
        var arr = list.Array;
        var n = arr == null ? I.Length / 3 : list.Count;
        for (var k = 0; k < n; k++)
        {
            var i = (arr == null ? k : arr[list.Offset + k]) * 3;
            uint i0 = I[i], i1 = I[i + 1], i2 = I[i + 2];
            var w0 = World(P, i0);
            var w1 = World(P, i1);
            var w2 = World(P, i2);
            var c0 = Mul(vp, w0);
            var c1 = Mul(vp, w1);
            var c2 = Mul(vp, w2);
            _aV0 = w0; _aV1 = w1; _aV2 = w2;
            var pv0 = MulPoint(view, w0); var pv1 = MulPoint(view, w1); var pv2 = MulPoint(view, w2);
            _bV0 = pv0; _bV1 = pv1; _bV2 = pv2;
            _flatIdx = (int)(F[i0] + 0.5);
            RasterTri(t, c0, c1, c2, Frag);
        }
        _markCaps = false;
        if (!wire) DisablePolyOffset();
    }

    private void PickCapDepth(Target t, MeshData m, Mat4 vp, Mat4 view, double[] clip, bool wantFace,
        ArraySegment<int>? tris)
    {
        var P = m.Positions;
        var I = m.Indices;
        var eye = _cam.Eye;
        var back = _cam.Back;
        var ortho = _cam.Ortho;
        var viewDir = new Vec3(-back.X, -back.Y, -back.Z);

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            if (front) return false;
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            double dx, dy, dz;
            if (ortho) { dx = viewDir.X; dy = viewDir.Y; dz = viewDir.Z; }
            else
            {
                dx = wx - eye.X; dy = wy - eye.Y; dz = wz - eye.Z;
                var dl = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dl > 0) { dx /= dl; dy /= dl; dz /= dl; }
            }
            var dn = clip[0] * dx + clip[1] * dy + clip[2] * dz;
            if (Math.Abs(dn) < 1e-6) return false;
            var tt = (clip[0] * wx + clip[1] * wy + clip[2] * wz + clip[3]) / dn;
            var qx = wx - dx * tt;
            var qy = wy - dy * tt;
            var qz = wz - dz * tt;
            var cq = Mul(vp, qx, qy, qz);
            if (cq.W <= 1e-12) return false;
            var zw = Math.Clamp(cq.Z / cq.W * 0.5 + 0.5, 0.0, 1.0);
            var zfrag = Math.Min((double)z, zw);
            _fragZOverrideOn = true;
            _fragZOverride = (float)zfrag;
            if (wantFace && t.EyeDepth != null)
            {
                var surfEye = -(p0 * _bV0.Z + p1 * _bV1.Z + p2 * _bV2.Z);
                var planeEye = -(view[2] * qx + view[6] * qy + view[10] * qz + view[14]);
                t.EyeDepth[y * t.W + x] = (float)Math.Min(surfEye, planeEye);
            }
            return true;
        }

        // capDepth: stencil EQUAL 1, depth ALWAYS, colour masked off.
        _depthFunc = DepthAlways;
        _depthMask = true;
        _stencilTest = true;
        _stencilRef = 1;
        _stencilMask = 0xff;
        var colorMask = _colorMask;
        _colorMask = false;
        var depthTest = _depthTest;
        _depthTest = true;
        var list = tris ?? default;
        var arr = list.Array;
        var n = arr == null ? I.Length / 3 : list.Count;
        for (var k = 0; k < n; k++)
        {
            var i = (arr == null ? k : arr[list.Offset + k]) * 3;
            uint i0 = I[i], i1 = I[i + 1], i2 = I[i + 2];
            var w0 = World(P, i0);
            var w1 = World(P, i1);
            var w2 = World(P, i2);
            var c0 = Mul(vp, w0);
            var c1 = Mul(vp, w1);
            var c2 = Mul(vp, w2);
            _aV0 = w0; _aV1 = w1; _aV2 = w2;
            _bV0 = MulPoint(view, w0); _bV1 = MulPoint(view, w1); _bV2 = MulPoint(view, w2);
            // The cap pass must not write ids: swap the target's id buffers off.
            var ids = t.Ids;
            var eyeD = t.EyeDepth;
            if (!wantFace) { t.Ids = null; t.EyeDepth = null; }
            RasterTri(t, c0, c1, c2, Frag);
            t.Ids = ids;
            t.EyeDepth = eyeD;
        }
        _colorMask = colorMask;
        _depthTest = depthTest;
        _depthFunc = DepthLequal;
        _stencilTest = false;
    }

    private void PickSegs(Target t, MeshData m, Mat4 vp, Mat4 view, double[]? clip, bool wire)
    {
        var edgeState = _edgeStateData;
        var positions = m.EdgePositions;
        var edgeIds = m.EdgeIds;
        var wDev = 7 * RasterDpr;
        var bias = 2e-4;
        var halfW = _width / 2.0;
        var halfH = _height / 2.0;
        var count = positions.Length / 6;

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (clip != null && wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            var eye = -(view[2] * wx + view[6] * wy + view[10] * wz + view[14]);
            WritePick(t, x, y, (2u << 28) | (uint)_segId, eye);
            return true;
        }

        if (wire) _depthTest = false;
        Span<(double X, double Y, double Z, double W, Vec3 World, double Dist)> quads = stackalloc (double, double, double, double, Vec3, double)[4];
        for (var i = 0; i < count; i++)
        {
            var o = i * 6;
            var A = new Vec3(positions[o], positions[o + 1], positions[o + 2]);
            var B = new Vec3(positions[o + 3], positions[o + 4], positions[o + 5]);
            var ca = Mul(vp, A);
            var cb = Mul(vp, B);
            if (ca.W <= 1e-9 || cb.W <= 1e-9) continue;
            var sax = ca.X / ca.W * halfW; var say = ca.Y / ca.W * halfH;
            var sbx = cb.X / cb.W * halfW; var sby = cb.Y / cb.W * halfH;
            var dx = sbx - sax; var dy = sby - say;
            var l = Math.Sqrt(dx * dx + dy * dy);
            double dirx = l > 1e-6 ? dx / l : 1, diry = l > 1e-6 ? dy / l : 0;
            var nrmx = -diry; var nrmy = dirx;
            _segId = i * 2 < edgeIds.Length ? (int)(edgeIds[i * 2] + 0.5) : 0;
            for (var k = 0; k < 4; k++)
            {
                double xAlong = k >= 2 ? 1 : 0;
                double side = (k & 1) == 0 ? -1 : 1;
                var cx = ca.X + (cb.X - ca.X) * xAlong;
                var cy = ca.Y + (cb.Y - ca.Y) * xAlong;
                var cz = ca.Z + (cb.Z - ca.Z) * xAlong;
                var cw = ca.W + (cb.W - ca.W) * xAlong;
                var offx = nrmx * side * wDev * 0.5 + dirx * (xAlong * 2 - 1) * wDev * 0.5;
                var offy = nrmy * side * wDev * 0.5 + diry * (xAlong * 2 - 1) * wDev * 0.5;
                cx += offx / halfW * cw;
                cy += offy / halfH * cw;
                cz -= bias * cw;
                quads[k] = (cx, cy, cz, cw, Vec.Lerp(A, B, xAlong), xAlong * l);
            }
            SegmentTri(t, quads[0], quads[1], quads[2], Frag);
            SegmentTri(t, quads[2], quads[1], quads[3], Frag);
        }
        _depthTest = true;
    }

    private void PickPoints(Target t, MeshData m, Mat4 vp, Mat4 view, double[]? clip, bool wire)
    {
        var verts = m.Vertices;
        var halfW = _width / 2.0;
        var halfH = _height / 2.0;
        var count = verts.Length / 3;

        bool Frag(int x, int y, float z, double p0, double p1, double p2, bool front)
        {
            var wx = p0 * _aV0.X + p1 * _aV1.X + p2 * _aV2.X;
            var wy = p0 * _aV0.Y + p1 * _aV1.Y + p2 * _aV2.Y;
            var wz = p0 * _aV0.Z + p1 * _aV1.Z + p2 * _aV2.Z;
            if (clip != null && wx * clip[0] + wy * clip[1] + wz * clip[2] + clip[3] > 0) return false;
            var eye = -(view[2] * wx + view[6] * wy + view[10] * wz + view[14]);
            WritePick(t, x, y, (3u << 28) | (uint)_ptIndex, eye);
            return true;
        }

        if (wire) _depthTest = false;
        var size = 11 * RasterDpr;
        Span<ClipPoint> corners = stackalloc ClipPoint[4];
        for (var i = 0; i < count; i++)
        {
            var p = new Vec3(verts[i * 3], verts[i * 3 + 1], verts[i * 3 + 2]);
            var cp = Mul(vp, p);
            if (cp.W <= 1e-9) continue;
            _ptIndex = i;
            for (var k = 0; k < 4; k++)
            {
                double ux = (k & 1) == 0 ? -1 : 1;
                double uy = k < 2 ? -1 : 1;
                corners[k] = new ClipPoint(
                    cp.X + ux * size * 0.5 / halfW * cp.W,
                    cp.Y + uy * size * 0.5 / halfH * cp.W,
                    cp.Z - 0.0005 * cp.W,
                    cp.W);
            }
            var zero = new Vec3(0, 0, 0);
            _aV0 = p; _aV1 = p; _aV2 = p;
            RasterTri(t, corners[0], corners[1], corners[2], Frag);
            RasterTri(t, corners[2], corners[1], corners[3], Frag);
        }
        _depthTest = true;
    }

    /// <summary>
    /// Picks at CSS pixel (x, y). want filters entity kinds; vertices and
    /// edges win over faces within radius pixels.
    /// </summary>
    /// <remarks>Gated against the pump: a pick writes the same raster state the frame's passes read,
    /// so it cannot run alongside one, and it answers for the camera and batches of that instant.</remarks>
    public PickHit? Pick(double x, double y, PickWant? want = null, double radius = 6)
    {
        lock (_gate) return PickCore(x, y, want ?? PickWant.All, radius);
    }

    /// <summary>Same as Pick in the browser edition's asynchronous variant (hover pre-selection).</summary>
    public Task<PickHit?> PickAsync(double x, double y, PickWant? want = null, double radius = 6)
    {
        lock (_gate) return Task.FromResult(PickCore(x, y, want ?? PickWant.All, radius));
    }

    private PickHit? PickCore(double x, double y, PickWant want, double radius)
    {
        PromoteFrame();
        var t = RenderPick(x, y, want, radius);
        if (t == null || _region == null) return null;
        var r = _region;
        var ids = t.Ids!;
        var depths = t.EyeDepth;
        var w = t.W;
        var h = t.H;
        var cx = r.Px - r.X0 - 0; // top-left coordinates match the scan
        var cy = r.Py - r.Y0;
        int bestKind = 0, bestIdx = 0;
        double bestD = 0, bestDepth = 0;
        var found = false;
        static int Rank(int k) => k == 3 ? 0 : k == 2 ? 1 : 2;
        for (var j = 0; j < h; j++)
        {
            for (var i = 0; i < w; i++)
            {
                var v = ids[j * w + i];
                if (v == 0) continue;
                var kind = (int)(v >> 28);
                var idx = (int)(v & 0x0fffffff);
                var d = Math.Sqrt((i - cx) * (i - cx) + (j - cy) * (j - cy));
                if (kind == 1 && d > 0.5) continue;
                var pr = Rank(kind);
                if (!found || pr < Rank(bestKind) || (pr == Rank(bestKind) && d < bestD))
                {
                    found = true;
                    bestKind = kind;
                    bestIdx = idx;
                    bestD = d;
                    bestDepth = depths != null ? depths[j * w + i] : 0;
                }
            }
        }
        if (!found) return null;
        var cam = _cam;
        var pickKind = bestKind == 1 ? "face" : bestKind == 2 ? "edge" : "vertex";
        Vec3? point = null;
        // Any depth is valid with a depth target: an orthographic view zoomed in
        // past a face draws it behind the eye, at a negative eye distance.
        if (depths != null && double.IsFinite(bestDepth))
        {
            var (o, dir) = cam.Ray(x, y);
            if (cam.Ortho)
            {
                // Move the ray origin onto the eye plane; depth is measured from it.
                var eye = cam.Eye;
                var back = cam.Back;
                var s2 = (o.X - eye.X) * back.X + (o.Y - eye.Y) * back.Y + (o.Z - eye.Z) * back.Z;
                point = Vec.Add(Vec.Add(o, Vec.Scale(dir, s2)), Vec.Scale(dir, bestDepth));
            }
            else
            {
                var dn = -(dir.X * cam.Back.X + dir.Y * cam.Back.Y + dir.Z * cam.Back.Z);
                point = Vec.Add(cam.Eye, Vec.Scale(dir, bestDepth / Math.Max(1e-9, dn)));
            }
        }
        return new PickHit(pickKind, bestIdx, point);
    }

    public void Dispose()
    {
        // The pump releases the device on its own thread as it leaves; joining it first is what
        // makes the rest of this safe to do here.
        StopPump();
        lock (_gate)
        {
            ReleaseGpu();
            _faceCountMesh = null;
            _pool?.Dispose();
            _pool = null;
            _lines.Clear();
            _points.Clear();
            _tris.Clear();
            _solids.Clear();
            _modelMesh = null;
            _previewMesh = null;
            _cut = null;
        }
    }
}
