// Diagnostic read-out of the renderer for the application log: which backend drew the frame,
// why the automatic trial settled where it did, and how long the interactive gesture frames
// actually took. The host logs one line once a model is on screen and one line when a gesture
// ends, so a slow machine's log says what was rendered, by which path, at what size.

using System.Globalization;

namespace BkCad.ThreeD.Render;

public sealed record RenderDiagnostics(
    int ModelGeneration,
    bool Partial,
    int Triangles,
    int Vertices,
    int Faces,
    int Edges,
    string Style,
    bool ShowEdges,
    bool Section,
    bool Preview,
    int LineBatches,
    int PointBatches,
    int TriBatches,
    int SolidBatches,
    string Backend,
    string TrialState,
    int TrialStage,
    int TrialFrames,
    bool? GpuFaster,
    string ActiveBackend,
    bool GpuComposited,
    bool EdgesOnGpu,
    double CpuTrialMs,
    int CpuTrialSamples,
    double GpuTrialMs,
    int GpuTrialSamples,
    string Gpu,
    double CssWidth,
    double CssHeight,
    double Dpr,
    double RenderScale,
    int OutputWidth,
    int OutputHeight,
    int SuperSample,
    int RasterWidth,
    int RasterHeight,
    bool Interactive,
    bool PumpActive,
    bool GpuReadbackForced)
{
    public string ToLogLine()
    {
        var cpu = RenderLogFormat.Avg(CpuTrialMs, CpuTrialSamples);
        var gpu = RenderLogFormat.Avg(GpuTrialMs, GpuTrialSamples);
        return $"3D render: model=#{ModelGeneration} tris={Triangles} verts={Vertices} faces={Faces} topoEdges={Edges} " +
               $"style={Style} showEdges={RenderLogFormat.Flag(ShowEdges)} section={RenderLogFormat.Flag(Section)} " +
               $"preview={RenderLogFormat.Flag(Preview)} partial={RenderLogFormat.Flag(Partial)} " +
               $"batches=lines:{LineBatches},points:{PointBatches},tri:{TriBatches},solid:{SolidBatches}" +
               $" | backend={Backend} trial={RenderLogFormat.Trial(TrialState, TrialStage, TrialFrames)} " +
               $"verdict={RenderLogFormat.Verdict(GpuFaster)} active={ActiveBackend} " +
               $"composited={RenderLogFormat.Flag(GpuComposited)} edgesGpu={RenderLogFormat.Flag(EdgesOnGpu)}" +
               $" | trialCpu={cpu}ms(n={CpuTrialSamples}) trialGpu={gpu}ms(n={GpuTrialSamples})" +
               $" | gpu=[{Gpu}]" +
               $" | css={RenderLogFormat.Num(CssWidth)}x{RenderLogFormat.Num(CssHeight)} " +
               $"dpr={RenderLogFormat.Num(Dpr)} scale={RenderLogFormat.Num(RenderScale)} " +
               $"out={OutputWidth}x{OutputHeight} ss={SuperSample} raster={RasterWidth}x{RasterHeight} " +
               $"interactive={RenderLogFormat.Flag(Interactive)} pump={RenderLogFormat.Flag(PumpActive)} " +
               $"readbackForced={RenderLogFormat.Flag(GpuReadbackForced)}";
    }
}

public sealed record InteractionDiagnostics(
    int Frames,
    double MeanMs,
    double MedianMs,
    double P95Ms,
    double MaxMs,
    int GpuFrames,
    int CompositedFrames,
    int CpuFrames,
    int Triangles,
    int Faces,
    int Edges,
    string Style,
    bool ShowEdges,
    bool Section,
    bool Preview,
    int LineBatches,
    int PointBatches,
    int TriBatches,
    int SolidBatches,
    string Backend,
    string TrialState,
    string Gpu,
    double CssWidth,
    double CssHeight,
    double Dpr,
    double MinScale,
    double MaxScale,
    int OutputWidth,
    int OutputHeight,
    int SuperSample,
    int RasterWidth,
    int RasterHeight,
    bool PumpActive)
{
    public string ToLogLine()
    {
        return $"3D interaction: frames={Frames} mean={RenderLogFormat.F2(MeanMs)}ms " +
               $"median={RenderLogFormat.F2(MedianMs)}ms p95={RenderLogFormat.F2(P95Ms)}ms max={RenderLogFormat.F2(MaxMs)}ms" +
               $" | gpuFrames={GpuFrames} composited={CompositedFrames} cpuFrames={CpuFrames}" +
               $" | tris={Triangles} faces={Faces} topoEdges={Edges} style={Style} " +
               $"showEdges={RenderLogFormat.Flag(ShowEdges)} section={RenderLogFormat.Flag(Section)} " +
               $"preview={RenderLogFormat.Flag(Preview)} " +
               $"batches=lines:{LineBatches},points:{PointBatches},tri:{TriBatches},solid:{SolidBatches}" +
               $" | backend={Backend} trial={TrialState} gpu=[{Gpu}]" +
               $" | css={RenderLogFormat.Num(CssWidth)}x{RenderLogFormat.Num(CssHeight)} " +
               $"dpr={RenderLogFormat.Num(Dpr)} scale={RenderLogFormat.ScaleRange(MinScale, MaxScale)} " +
               $"out={OutputWidth}x{OutputHeight} ss={SuperSample} raster={RasterWidth}x{RasterHeight} " +
               $"pump={RenderLogFormat.Flag(PumpActive)}";
    }
}

internal static class RenderLogFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Num(double value) => value.ToString("0.##", Inv);
    public static string F2(double value) => value.ToString("F2", Inv);
    public static string Flag(bool value) => value ? "on" : "off";
    public static string Avg(double totalMs, int samples) => F2(samples > 0 ? totalMs / samples : 0);

    public static string Trial(string state, int stage, int frames) =>
        state == "pending" ? $"pending({(stage == 0 ? "cpu" : "gpu")}-stage frame={frames})" : state;

    public static string Verdict(bool? faster) => faster switch { true => "gpu", false => "cpu", _ => "?" };

    public static string ScaleRange(double min, double max) =>
        Math.Abs(max - min) < 0.0005 ? Num(min) : Num(min) + ".." + Num(max);
}

public sealed partial class Renderer
{
    private const int InteractionSampleCap = 1024;
    private readonly double[] _iaTimes = new double[InteractionSampleCap];
    private int _iaHead, _iaStored, _iaFrames, _iaGpuFrames, _iaCompositedFrames;
    private double _iaSumMs, _iaMaxMs, _iaMinScale = double.MaxValue, _iaMaxScale;
    private int _iaOutW, _iaOutH, _iaSs, _iaRasterW, _iaRasterH;

    /// <summary>What the renderer is drawing and how it got there, for the host's diagnostic log.</summary>
    public RenderDiagnostics DiagnosticsSnapshot()
    {
        lock (_gate) return DiagnosticsSnapshotLocked();
    }

    /// <summary>Statistics of the interactive frames since the last take or model change.
    /// Returns null when no interactive frame was drawn, and clears the counters either way.</summary>
    public InteractionDiagnostics? TakeInteractionDiagnostics()
    {
        lock (_gate)
        {
            if (_iaFrames == 0) return null;
            var stats = InteractionDiagnosticsLocked();
            ResetInteractionLocked();
            return stats;
        }
    }

    private RenderDiagnostics DiagnosticsSnapshotLocked()
    {
        var m = _modelMesh;
        return new RenderDiagnostics(
            _modelGeneration,
            _partialModel,
            m is null ? 0 : m.Indices.Length / 3,
            m is null ? 0 : m.Positions.Length / 3,
            _modelFaceCount,
            _modelEdgeCount,
            DisplayStyle,
            ShowEdges,
            Section != null,
            _previewMesh != null,
            _lines.Count,
            _points.Count,
            _tris.Count,
            _solids.Count,
            BackendName(),
            TrialStateLocked(),
            _trialStage,
            _trialFrames,
            _gpuFaster,
            ActiveBackend,
            GpuComposited,
            _edgesOnGpu,
            _cpuTrialMs,
            _cpuTrialN,
            _gpuTrialMs,
            _gpuTrialN,
            GpuInfoLocked(),
            _cssW,
            _cssH,
            _baseDpr,
            _renderScale,
            _outW,
            _outH,
            _ss,
            _width,
            _height,
            _interactive,
            _pump is not null,
            GpuReadbackForced);
    }

    private InteractionDiagnostics InteractionDiagnosticsLocked()
    {
        var n = _iaStored;
        var sorted = new double[n];
        if (n > 0)
        {
            var start = (_iaHead - n + InteractionSampleCap) % InteractionSampleCap;
            for (var i = 0; i < n; i++) sorted[i] = _iaTimes[(start + i) % InteractionSampleCap];
            Array.Sort(sorted);
        }
        var median = 0.0;
        var p95 = 0.0;
        if (n > 0)
        {
            median = n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) * 0.5;
            p95 = sorted[Math.Clamp((int)Math.Ceiling(n * 0.95) - 1, 0, n - 1)];
        }
        var frames = _iaFrames;
        var m = _modelMesh;
        return new InteractionDiagnostics(
            frames,
            frames > 0 ? _iaSumMs / frames : 0,
            median,
            p95,
            _iaMaxMs,
            _iaGpuFrames,
            _iaCompositedFrames,
            frames - _iaGpuFrames,
            m is null ? 0 : m.Indices.Length / 3,
            _modelFaceCount,
            _modelEdgeCount,
            DisplayStyle,
            ShowEdges,
            Section != null,
            _previewMesh != null,
            _lines.Count,
            _points.Count,
            _tris.Count,
            _solids.Count,
            BackendName(),
            TrialStateLocked(),
            GpuInfoLocked(),
            _cssW,
            _cssH,
            _baseDpr,
            frames > 0 ? _iaMinScale : 1,
            frames > 0 ? _iaMaxScale : 1,
            _iaOutW,
            _iaOutH,
            _iaSs,
            _iaRasterW,
            _iaRasterH,
            _pump is not null);
    }

    /// <summary>Called at the end of DrawCore under the gate, so the counters need no lock of their own.</summary>
    private void RecordInteractionLocked(double ms, double scale)
    {
        _iaFrames++;
        _iaSumMs += ms;
        if (ms > _iaMaxMs) _iaMaxMs = ms;
        _iaTimes[_iaHead] = ms;
        _iaHead = (_iaHead + 1) % InteractionSampleCap;
        if (_iaStored < InteractionSampleCap) _iaStored++;
        if (scale < _iaMinScale) _iaMinScale = scale;
        if (scale > _iaMaxScale) _iaMaxScale = scale;
        if (_facesOnGpu) _iaGpuFrames++;
        if (GpuComposited) _iaCompositedFrames++;
        _iaOutW = _outW;
        _iaOutH = _outH;
        _iaSs = _ss;
        _iaRasterW = _width;
        _iaRasterH = _height;
    }

    private void ResetInteractionLocked()
    {
        _iaHead = 0;
        _iaStored = 0;
        _iaFrames = 0;
        _iaGpuFrames = 0;
        _iaCompositedFrames = 0;
        _iaSumMs = 0;
        _iaMaxMs = 0;
        _iaMinScale = double.MaxValue;
        _iaMaxScale = 0;
        _iaOutW = _outW;
        _iaOutH = _outH;
        _iaSs = _ss;
        _iaRasterW = _width;
        _iaRasterH = _height;
    }

    private string BackendName() => Backend switch
    {
        BackendMode.Cpu => "forced-cpu",
        BackendMode.Gpu => "forced-gpu",
        _ => "auto",
    };

    private string TrialStateLocked()
    {
        if (Backend == BackendMode.Cpu) return "forced-cpu";
        if (Backend == BackendMode.Gpu) return "forced-gpu";
        if (_gpuFaster == true) return "gpu";
        if (_gpuFaster == false)
            return _gpu is null && _gpuFailure != null ? "gpu-unavailable" : "cpu";
        if (Lost) return "stopped";
        var m = _modelMesh;
        if (m is null || m.Indices.Length < 3 || m.Positions.Length < 9) return "no-model";
        if (_partialModel) return "skipped-partial";
        if (HasPreviewBody) return "skipped-preview";
        if (DisplayStyle != DisplayStyles.ShadedEdges && DisplayStyle != DisplayStyles.Shaded) return "skipped-style";
        if (m.Indices.Length / 3 < GpuMinTris) return "skipped-small-model";
        if ((long)_width * _height < GpuMinPixels) return "skipped-small-view";
        if (SkipGpuTrial) return "skipped-large-model";
        return "pending";
    }

    private string GpuInfoLocked()
    {
        if (_gpu is not null) return _gpu.AdapterInfo;
        if (_gpuFailure is not null) return $"unavailable ({_gpuFailure})";
        return _gpuAttempted ? "not-created" : "not-probed";
    }
}
