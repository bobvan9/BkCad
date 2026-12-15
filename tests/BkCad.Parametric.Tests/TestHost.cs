// Ported from reference/everything/src/parametric/tests/assistant-host.ts (AGPL-3.0-only).
// The assistant's host without the interface: the document store and the
// real kernel, rebuilt on every settle.

using System.Text.Json.Nodes;
using BkCad.Parametric.Assistant;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public sealed class TestHost : AssistantHost
{
    private readonly ModelBuilder builder = new();
    private Dictionary<string, FeatureStatus> statuses = new();

    public DocStore Store { get; } = new();
    public List<FaceInfo> Faces { get; private set; } = new();
    public List<EdgeInfo> Edges { get; private set; } = new();
    public Dictionary<string, Frame> Frames { get; private set; } = new();
    public BBox? Bbox { get; private set; }
    public AssistantUI? Ui => null;

    IReadOnlyList<FaceInfo> AssistantHost.Faces => Faces;
    IReadOnlyList<EdgeInfo> AssistantHost.Edges => Edges;
    IReadOnlyDictionary<string, Frame> AssistantHost.Frames => Frames;

    public FeatureStatus? FeatureStatus(string id) => statuses.TryGetValue(id, out var s) ? s : null;

    public Task Settle()
    {
        var r = Store.Resolve();
        var res = builder.Build(new BuildRequest
        {
            Features = r.Features,
            UpTo = Store.BuiltCount,
            Blobs = Store.Doc.Blobs,
            Quality = 0,
        });
        Faces = res.Faces;
        Edges = res.Edges;
        Frames = res.Frames;
        Bbox = res.Bbox;
        statuses = new Dictionary<string, FeatureStatus>();
        foreach (var s in res.Status) statuses[s.Id] = s;
        foreach (var kv in r.Errors) statuses[kv.Key] = new FeatureStatus { Id = kv.Key, Ok = false, Error = kv.Value };
        return Task.CompletedTask;
    }

    public Task<MassProperties?> MassProperties() => Task.FromResult(builder.MassProperties());

    public Task<MeasureResult> Measure(MeasureTarget a, MeasureTarget b) => Task.FromResult(builder.Measure(a, b));

    public void PrepareForEdit() { }

    /// <summary>Runs a tool; fails the test with the tool's message when it errors and `ok` is expected.</summary>
    public async Task<ToolResult> Call(string name, JsonObject? args = null, bool expectOk = true)
    {
        var r = await Tools.RunTool(this, name, args ?? new JsonObject());
        if (expectOk && !r.Ok) throw new Exception($"{name} failed: {r.Content}");
        return r;
    }

    public double Volume() => builder.MassProperties()?.Volume ?? 0;
}
