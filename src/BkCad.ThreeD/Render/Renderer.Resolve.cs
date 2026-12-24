// S4: the tail of a GPU frame stays on the GPU. At supersample 2 the face and edge passes cost about
// a millisecond at 3200x1800, and the two readbacks that follow them - colour and depth, 23 MB each -
// cost nine. Those arrays only exist because the software passes after the faces need them: the cut
// face of a section, the tool solids, the line and point batches, the translucent preview. A frame
// with none of them, which is the plain shaded model this workspace shows most of the time, can have
// its box filter and its interactive smoothing run as pixel shaders and come back once, at output
// size, so the frame pays for a fifth of the bytes and none of the CPU's downsample pass.
//
// The shaders are the rasteriser's own arithmetic moved, so the picture is the one that was approved
// for supersampling and for the interactive FXAA: the same sample positions, the same edge-direction
// estimate and taps. It is not bit-identical: the CPU accumulates integers and rounds a division half
// up, a float sum rounds half to even, so a resolved pixel can differ by one step.
//
// What this costs in bookkeeping is the depth array's freshness. Renderer.Gpu used to guarantee that
// _pixels and _depth held the frame the device drew; when a frame is composited here they hold the
// previous frame's contents, and GpuComposited is how the caller of a draw finds out which happened.

using BkCad.ThreeD.Kernel;

namespace BkCad.ThreeD.Render;

public sealed partial class Renderer
{
    private GpuResolvePass? _gpuResolve;

    /// <summary>Set by the tests that read the raster arrays a composited frame no longer fills, which
    /// is the contract the software overlay passes depend on.</summary>
    internal bool GpuReadbackForced;

    /// <summary>Whether the last frame was finished by the device, so its raster arrays are stale.</summary>
    internal bool GpuComposited { get; private set; }

    /// <summary>
    /// Finishes a GPU frame without the rasteriser, and reports whether it did. Every clause that
    /// declines is one of the blocks in DrawSoftware that would have run after the faces: the section's
    /// cap, the preview body or tool mesh, and the solid, line, point and triangle batches. The edge
    /// overlay is not a clause of its own, because GpuEdgeOverlay declines a frame exactly when
    /// DrawSoftware's edge conditions are empty too.
    /// </summary>
    private bool TryGpuComposite()
    {
        if (GpuReadbackForced || !_facesOnGpu) return false;
        if (Section != null || _previewMesh != null) return false;
        if (_solids.Count > 0 || _tris.Count > 0) return false;
        // Always-on-top annotations are painted onto the resolved output afterwards, so they do not
        // need the raster arrays; only a depth-tested batch, or a supersampled overlay whose target
        // would be the raster size, sends the frame back through the software path.
        if ((_lines.Count != 0 || _points.Count != 0) &&
            (_ss != 1 || _lines.Values.Any(b => b.Depth != "always") ||
             _points.Values.Any(b => b.Depth != "always"))) return false;
        var gpu = _gpu!;
        var ss = _ss;
        // The device's filter is the 2x2 the shader was written out for. A factor past the one the
        // public setter can reach would average the wrong taps, so it stays with the rasteriser.
        if (ss > 2) return false;
        if (ss == 1 && !WantsGpuFxaa())
        {
            // Nothing to filter and nothing to smooth: the raster target is the frame, so this is the
            // one readback and the depth stays where it is.
            gpu.Readback(_outPixels);
            GpuComposited = true;
            return true;
        }
        _gpuResolve ??= new GpuResolvePass(gpu);
        gpu.ResizeResolve(_outW, _outH);
        if (ss == 2)
        {
            _gpuResolve.Box(gpu);
            gpu.ReadbackResolve(_outPixels);
        }
        else
        {
            _gpuResolve.Fxaa(gpu);
            gpu.ReadbackResolve(_outPixels);
        }
        GpuComposited = true;
        return true;
    }

    /// <summary>The rule Renderer.Fxaa applies, in the form the composited frame needs: an interactive
    /// frame that was not supersampled. Below three pixels there is no neighbourhood to smooth.</summary>
    private bool WantsGpuFxaa() =>
        _fxaaInteractive && _interactive && _outW >= 3 && _outH >= 3;

    private void ReleaseGpuResolve()
    {
        _gpuResolve?.Dispose();
        _gpuResolve = null;
    }
}
