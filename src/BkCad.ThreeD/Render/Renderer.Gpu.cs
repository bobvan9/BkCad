// The GPU end of the render seam: which frames the D3D11 mesh pass draws, and how the renderer
// decides whether to use it.
//
// The decision is empirical, because "has a GPU" does not predict which backend is faster here. The
// first few eligible idle frames are drawn by the software rasteriser and timed, then a few more by
// the GPU and timed, and the winner is latched for the renderer's lifetime; the GPU has to be
// clearly faster to take over. Both backends agree per pixel (GpuShadingTests), so the choice is
// about speed alone, and a machine that cannot start D3D11 simply never leaves the rasteriser.
//
// What the GPU takes over is the model's face batches and the edge overlay that sits on them,
// section plane included: the faces discard in front of it and the overlay carries its own cut
// outline. What stays on the CPU rasteriser is everything else, depth-testing against the depth this
// pass reads back: the cut face, which is a parity count over the mesh rather than a shading pass,
// the line and point batches, the tool solids, the translucent preview, the pick pass. That is why
// the eligible set is narrow: the line styles fill the body flat instead of shading it, and a
// feature preview needs the model drawn as tint only, neither of which these passes implement yet.
// The remaining passes then run on one thread, since the band pool would be rasterising faces the
// frame already has.

using System.Numerics;
using BkCad.Core;
using BkCad.ThreeD.Kernel;

namespace BkCad.ThreeD.Render;

public enum BackendMode
{
    /// <summary>Time both backends on the first eligible idle frames and keep the faster one.</summary>
    Auto,
    /// <summary>The software rasteriser, always.</summary>
    Cpu,
    /// <summary>D3D11 for the face batches, without timing either side.</summary>
    Gpu,
}

public sealed partial class Renderer
{
    /// <summary>Below this raster area a frame is cheap enough that a device and a readback are the
    /// slower option; it also keeps thumbnails and the small render tests off the GPU.</summary>
    private const int GpuMinPixels = 250_000;
    /// <summary>The triangle count under which rasterising the faces is not worth the handoff.</summary>
    private const int GpuMinTris = 8_000;
    private const int TrialFrames = 3;
    /// <summary>How much faster the GPU must measure, so noise cannot flip the latch.</summary>
    private const double GpuWinMargin = 0.9;

    private static readonly string GpuEnv = Environment.GetEnvironmentVariable("BKCAD_GPU") ?? "";

    /// <summary>Which backend may draw the faces. `BKCAD_GPU` = 0 forces the rasteriser, 1 the GPU,
    /// and `warp` the GPU on the operating system's software rasteriser, which is how an A/B is run
    /// on a machine whose adapter is unavailable.</summary>
    public BackendMode Backend { get; set; } = GpuEnv switch
    {
        "0" => BackendMode.Cpu,
        "1" or "warp" => BackendMode.Gpu,
        _ => BackendMode.Auto,
    };

    /// <summary>Which backend drew the faces of the last frame, for a host's status readout.</summary>
    public string ActiveBackend => _facesOnGpu ? "gpu" : "cpu";

    /// <summary>Whether the edge overlay of the last frame was drawn by the GPU pass too, which is what
    /// makes the rasteriser's own overlay block skip.</summary>
    internal bool EdgesOnGpu => _edgesOnGpu;

    /// <summary>Set by the tests, which need a deterministic rasteriser rather than the fastest one.</summary>
    internal GpuTier? GpuTierOverride;

    /// <summary>The trial's verdict: null while it is still sampling.</summary>
    internal bool? GpuFaster => _gpuFaster;

    private GpuDevice? _gpu;
    private GpuMeshPass? _gpuPass;
    private GpuEdgePass? _gpuEdges;
    private GpuGradientPass? _gpuGradient;
    private GpuFace[] _gpuFaces = Array.Empty<GpuFace>();
    private Vector4[] _edgeCols = Array.Empty<Vector4>();
    private float[] _edgePulls = Array.Empty<float>();
    private bool _facesOnGpu;
    private bool _edgesOnGpu;
    private bool? _gpuFaster;
    private int _gpuThread = -1;
    private int _trialStage;
    private int _trialFrames;
    private double _cpuTrialMs, _gpuTrialMs;
    private int _cpuTrialN, _gpuTrialN;
    private bool _gpuAttempted;
    private string? _gpuFailure;
    private MeshData? _faceCountMesh;
    private int _faceCount;

    /// <summary>Draws this frame's faces and edge overlay into the device's raster target and reports
    /// whether it did. The overlay is optional: a frame with no edges, or no edge states to show, leaves
    /// <see cref="_edgesOnGpu"/> false and the rasteriser's own edge block runs, which draws nothing in
    /// exactly the same circumstances. Nothing here comes back to the CPU: that is the composited
    /// frame's whole point, and Renderer.ReadbackGpuFaces is what the overlay passes wait for.</summary>
    private bool TryGpuFaces()
    {
        _facesOnGpu = false;
        _edgesOnGpu = false;
        if (!WantsGpu()) return false;
        var mesh = _modelMesh!;
        if (!EnsureGpu()) return false;

        // Renderer.Pack stores the background as Encode(ToLinear(theme)), and an UNORM target keeps
        // whatever it is handed, so the clear gets that same final byte rather than the theme's. A
        // theme with a viewport gradient fills the same bytes as rows through the gradient pass.
        var clip = ClipVec();
        _gpu!.Resize(_width, _height);
        if (Theme.BackgroundTop is { } top && Theme.BackgroundBottom is { } bottom)
        {
            _gpuGradient!.Fill(_gpu, top, bottom);
        }
        else
        {
            var bg = Srgb.ToLinear(Theme.Background);
            _gpu.Clear(Srgb.Encode(bg[0]) / 255.0, Srgb.Encode(bg[1]) / 255.0, Srgb.Encode(bg[2]) / 255.0);
        }
        _gpuPass!.Render(_gpu, mesh, BuildGpuFaces(mesh), GpuFrame.From(_cam, clip), FaceCount(mesh));
        if (GpuEdgeOverlay(mesh, clip)) _edgesOnGpu = true;
        _facesOnGpu = true;
        return true;
    }

    /// <summary>Brings the device's raster target back as the arrays the software passes read and
    /// write: the colour they blend over and the depth they test against.</summary>
    private void ReadbackGpuFaces()
    {
        _gpu!.Readback(_pixels);
        _gpu.ReadbackDepth(_depth);
    }

    /// <summary>Draws the analytic edge overlay the shaded styles put over the faces, if this frame
    /// has one, and reports whether it did. The rules are Renderer.DrawSoftware's: ShadedEdges shows
    /// every edge that is not hidden, Shaded shows only the selected and hovered ones.</summary>
    private bool GpuEdgeOverlay(MeshData mesh, double[]? clip)
    {
        var segs = mesh.EdgePositions.Length / 6;
        if (segs == 0) return false;
        var onlyStates = DisplayStyle == DisplayStyles.Shaded;
        if (onlyStates && !EdgeStateAny()) return false;
        if (onlyStates == false && !ShowEdges) return false;
        var k = GpuEdgeConst.From(_cam, _width, _height, EdgeWidth * RasterDpr, EdgePull(mesh), clip);
        _gpuEdges!.Render(_gpu!, mesh.EdgePositions, BuildEdgeCols(mesh, segs, onlyStates, 0), segs, k, BuildEdgePulls(mesh, segs));
        // Ghost edges blend in a second draw after the opaque ones, which is DrawSoftware's pass
        // order: the opaque overlay is in the target first and the ghost quads blend over it. They
        // test against the ghost depth, so only edges on the surface that won the blend show.
        if (!onlyStates && GhostEdgeAny())
        {
            _gpuEdges.Render(_gpu!, mesh.EdgePositions, BuildEdgeCols(mesh, segs, onlyStates, 1), segs, k,
                BuildEdgePulls(mesh, segs), ghostDepth: true);
        }
        // Where the section plane cuts the body, drawn like an edge and only for this style, which is
        // the block's own rule in DrawSoftware. Its points lie in the plane, so no discard applies.
        if (onlyStates) return true;
        var cut = SectionOutline(mesh);
        if (cut != null)
        {
            var n = cut.Length / 6;
            _gpuEdges.Render(_gpu!, cut, FillEdgeCols(n, Linear(Theme.Edge, 1f)), n,
                GpuEdgeConst.From(_cam, _width, _height, EdgeWidth * RasterDpr, EdgePull(mesh), null));
        }
        return true;
    }

    /// <summary>Reuses the segment colour scratch for a run that is one flat colour, which is what the
    /// section outline is.</summary>
    private Vector4[] FillEdgeCols(int segs, Vector4 col)
    {
        if (_edgeCols.Length < segs) _edgeCols = new Vector4[Math.Max(segs, 64)];
        for (var i = 0; i < segs; i++) _edgeCols[i] = col;
        return _edgeCols;
    }

    /// <summary>The per-segment colour DrawSegs' Frag resolves: the theme's edge colour, a state
    /// override, or nothing but depth. Hidden edges and the segments a pass leaves to the other draw
    /// get a negative alpha so the shader discards them, because the rasteriser skips those before it
    /// writes colour or depth. Pass 0 is the opaque draw (ghost segments left out), pass 1 the ghost
    /// segments alone.</summary>
    private Vector4[] BuildEdgeCols(MeshData mesh, int segs, bool onlyStates, int pass = 0)
    {
        if (_edgeCols.Length < segs) _edgeCols = new Vector4[Math.Max(segs, 64)];
        var ids = mesh.EdgeIds;
        var state = _edgeStateData;
        var baseCol = Linear(Theme.Edge, 1f);
        var ghostCol = Linear(Theme.Edge, (float)DimAlpha);
        var sel = Linear(Theme.Selection, 1f);
        var hover = Linear(Theme.Hover, 1f);
        for (var i = 0; i < segs; i++)
        {
            var id = ids != null && i * 2 < ids.Length ? (int)(ids[i * 2] + 0.5f) : 0;
            var st = id >= 0 && id < state.Length ? state[id] : (byte)0;
            var ghost = (st & STATE_HIDDEN) == 0 && (st & (STATE_SELECTED | STATE_HOVER)) == 0 &&
                (st & STATE_DIMMED) != 0;
            if (pass == 1)
            {
                _edgeCols[i] = ghost ? ghostCol : HiddenEdge;
                continue;
            }
            _edgeCols[i] = (st & STATE_HIDDEN) != 0 ? HiddenEdge
                : (st & STATE_SELECTED) != 0 ? sel
                : (st & STATE_HOVER) != 0 ? hover
                : onlyStates ? DepthOnly
                : ghost ? HiddenEdge
                : baseCol;
        }
        return _edgeCols;
    }

    /// <summary>The per-segment pull DrawSegs resolves from the edge ids, or null when the mesh
    /// carries no per-edge amounts and every segment takes the uniform chord tolerance.</summary>
    private float[]? BuildEdgePulls(MeshData mesh, int segs)
    {
        var pulls = mesh.EdgePull;
        if (pulls.Length == 0) return null;
        if (_edgePulls.Length < segs) _edgePulls = new float[Math.Max(segs, 64)];
        var ids = mesh.EdgeIds;
        var fallback = (float)EdgePull(mesh);
        for (var i = 0; i < segs; i++)
        {
            var pl = fallback;
            if (ids != null && i * 2 < ids.Length)
            {
                var id = (int)(ids[i * 2] + 0.5f);
                if ((uint)id < (uint)pulls.Length) pl = pulls[id];
            }
            _edgePulls[i] = pl;
        }
        return _edgePulls;
    }

    private static readonly Vector4 HiddenEdge = new(0, 0, 0, -1);
    private static readonly Vector4 DepthOnly = new(0, 0, 0, 0);

    private static Vector4 Linear(double[] srgb, float a)
    {
        var l = Srgb.ToLinear(srgb);
        return new Vector4((float)l[0], (float)l[1], (float)l[2], a);
    }

    // Four software trial frames can block input for a second on large assemblies.
    private bool _partialModel;
    private bool SkipGpuTrial => _partialModel || _modelMesh is { Indices.Length: >= 3 * 500_000 };

    private bool WantsGpu()
    {
        if (Backend == BackendMode.Cpu) return false;
        if (Backend == BackendMode.Gpu) return GpuEligible();
        if (_gpuFaster is not null) return _gpuFaster.Value && GpuEligible();
        if (SkipGpuTrial) return GpuEligible();
        // Undecided: an undecided interactive frame is downscaled, so it cannot say anything about idle ones.
        return !_interactive && _trialStage == 1 && GpuEligible();
    }

    /// <summary>Whether the GPU pass will draw the coming interactive frame, so that it can keep its
    /// full output size. Unlike <see cref="GpuEligible"/> this is safe to ask from the host thread: it
    /// does not claim the device thread latch.</summary>
    private bool GpuDrawsInteractive()
    {
        if (Backend == BackendMode.Cpu) return false;
        if (_gpuFaster == false || (Backend == BackendMode.Auto && _gpuFaster is null && !SkipGpuTrial)) return false;
        if (Lost || _bandActive || HasPreviewBody) return false;
        if (DisplayStyle != DisplayStyles.ShadedEdges && DisplayStyle != DisplayStyles.Shaded) return false;
        if (Backend != BackendMode.Auto) return true;
        // The trial's cost floor is measured on idle frames; the interactive output size is what the
        // software fallback would have shrunk, so the floor is checked against that.
        var m = _modelMesh;
        if (m is null || m.Indices.Length < 3 || m.Positions.Length < 9) return false;
        var fullPixels = _cssW * _baseDpr * _cssH * _baseDpr;
        return m.Indices.Length / 3 >= GpuMinTris && fullPixels >= GpuMinPixels;
    }

    private bool GpuEligible()
    {
        if (Lost || _isWorker || _bandActive) return false;
        if (HasPreviewBody) return false;
        if (DisplayStyle != DisplayStyles.ShadedEdges && DisplayStyle != DisplayStyles.Shaded) return false;
        var m = _modelMesh;
        if (m is null || m.Indices.Length < 3 || m.Positions.Length < 9) return false;
        // The cost floor is a heuristic about whether the handoff is worth it, so it does not apply
        // when the host has asked for the GPU outright.
        if (Backend == BackendMode.Auto &&
            (m.Indices.Length / 3 < GpuMinTris || (long)_width * _height < GpuMinPixels)) return false;
        // An immediate context belongs to the thread that renders with it.
        var thread = Environment.CurrentManagedThreadId;
        if (_gpuThread < 0) _gpuThread = thread;
        return _gpuThread == thread;
    }

    private bool EnsureGpu()
    {
        if (_gpu is not null) return _gpuPass is not null && _gpuEdges is not null && _gpuGradient is not null;
        _gpuAttempted = true;
        try
        {
            var want = GpuTierOverride ?? (GpuEnv == "warp" ? GpuTier.Warp : GpuTier.Hardware);
            var gpu = GpuDevice.TryCreate(_width, _height, want, out var failure);
            if (gpu is null)
            {
                _gpuFailure = failure ?? "D3D11 device creation failed";
                _gpuFaster ??= false;
                return false;
            }
            _gpuFailure = null;
            _gpu = gpu;
            _gpuPass = new GpuMeshPass(gpu);
            _gpuEdges = new GpuEdgePass(gpu);
            _gpuGradient = new GpuGradientPass(gpu);
            return true;
        }
        catch (Exception err)
        {
            _gpuFailure = err.Message;
            Diagnostics.Report("3D GPU: device initialisation failed; software rasteriser is used", err);
            ReleaseGpu();
            _gpuFaster ??= false;
            return false;
        }
    }

    /// <summary>The face records DrawMesh resolves per triangle: base colour, then the selection or
    /// hover tint. The base alpha is the face's opacity: 0 skips it as hidden, 1 draws it opaque and
    /// an in-between value is a ghost face that the pass blends over what is behind it.</summary>
    private GpuFace[] BuildGpuFaces(MeshData mesh)
    {
        var count = FaceCount(mesh);
        if (_gpuFaces.Length < count) _gpuFaces = new GpuFace[Math.Max(count, 16)];
        var model = Srgb.ToLinear(ModelColor ?? Theme.Model);
        var sel = Srgb.ToLinear(Theme.Selection);
        var hover = Srgb.ToLinear(Theme.Hover);
        for (var f = 0; f < count; f++)
        {
            var r = model[0]; var g = model[1]; var b = model[2];
            var key = f * 4;
            if (key + 3 < _faceColorData.Length && _faceColorData[key + 3] > 0)
            {
                r = Srgb.ToLinear(_faceColorData[key]);
                g = Srgb.ToLinear(_faceColorData[key + 1]);
                b = Srgb.ToLinear(_faceColorData[key + 2]);
            }
            var st = f < _faceStateData.Length ? _faceStateData[f] : (byte)0;
            var tint = (st & STATE_SELECTED) != 0
                ? new Vector4((float)sel[0], (float)sel[1], (float)sel[2], 0.62f)
                : (st & STATE_HOVER) != 0
                    ? new Vector4((float)hover[0], (float)hover[1], (float)hover[2], 0.45f)
                    : Vector4.Zero;
            var ghost = (st & STATE_DIMMED) != 0 && tint.W == 0;
            _gpuFaces[f] = new GpuFace
            {
                Base = new Vector4((float)r, (float)g, (float)b,
                    (st & STATE_HIDDEN) != 0 ? 0f : ghost ? (float)DimAlpha : 1f),
                Tint = tint,
            };
        }
        return _gpuFaces;
    }

    private int FaceCount(MeshData mesh)
    {
        if (ReferenceEquals(_faceCountMesh, mesh)) return _faceCount;
        var c = 1;
        foreach (var vf in mesh.VertexFace) if (vf + 1 > c) c = (int)(vf + 1);
        _faceCountMesh = mesh;
        _faceCount = c;
        return c;
    }

    // ---- the trial ----

    /// <summary>Feeds one finished frame's duration to the backend comparison, if it belongs to it.</summary>
    private void TrialFrame(double ms)
    {
        if (Backend != BackendMode.Auto || _gpuFaster is not null || _interactive) return;
        if (_trialStage == 0)
        {
            // The first frame of each stage pays for JIT and for the lazy device work, which would
            // otherwise bias the verdict toward whichever side happened to run second.
            if (++_trialFrames == 1) return;
            _cpuTrialMs += ms;
            _cpuTrialN++;
            if (_trialFrames > TrialFrames)
            {
                _trialStage = 1;
                _trialFrames = 0;
                // Outside the timed span, so neither side pays for the device or the shader compile.
                EnsureGpu();
            }
        }
        else
        {
            if (++_trialFrames == 1) return;
            _gpuTrialMs += ms;
            _gpuTrialN++;
            if (_trialFrames > TrialFrames)
                _gpuFaster = _gpuTrialMs <= _cpuTrialMs * GpuWinMargin;
        }
    }

    private void ReleaseGpu()
    {
        ReleaseGpuResolve();
        _gpuPass?.Dispose();
        _gpuEdges?.Dispose();
        _gpuGradient?.Dispose();
        _gpu?.Dispose();
        _gpuPass = null;
        _gpuEdges = null;
        _gpuGradient = null;
        _gpu = null;
        _edgeCols = Array.Empty<Vector4>();
        _edgePulls = Array.Empty<float>();
    }
}
