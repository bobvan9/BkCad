// The part session of the WinForms workspace: the rebuild pipeline
// (document store -> kernel) run inline in this process.

using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal sealed class ThreeDSession
{
    /// <summary>What one rebuild depends on, taken on the UI thread so a background build never reads the store.</summary>
    public sealed class BuildInput
    {
        public AssemblyModel? Assembly { get; init; }
        public Func<AssemblyNode, bool>? Visible { get; init; }
        public Quat Rotation { get; init; } = Quat.Identity;
        public Vec3 Offset { get; init; } = Vec3.Zero;
        public string FeatureId { get; init; } = "";
        public List<Feature> Features { get; init; } = new();
        public Dictionary<string, string> Blobs { get; init; } = new();
        public double Quality { get; init; }
    }

    private readonly ModelBuilder builder = new();
    private readonly ModelBuilder evaluation = new();
    private readonly Dictionary<string, FeatureStatus> statuses = new();

    public DocStore Store { get; } = new();
    public Selection Selection { get; } = new();
    public Settings Settings { get; set; } = AppSettings.Default;
    public List<FaceInfo> Faces { get; private set; } = new();
    public List<EdgeInfo> Edges { get; private set; } = new();
    public BBox? Bbox { get; private set; }
    public MeshData? Mesh { get; private set; }
    public double BuildMs { get; private set; }
    public int BuildVersion { get; private set; }

    /// <summary>The next rebuild frames the view on the part (a document was just loaded).</summary>
    public bool FitPending { get; set; } = true;

    /// <summary>Set when the document holds a STEP assembly instead of a single body.</summary>
    public AssemblyModel? Assembly { get; set; }
    public Func<AssemblyNode, bool>? AssemblyVisible { get; set; }

    public string DocName => Store.Doc.Name;
    public bool Dirty => Store.Dirty;
    public IReadOnlyDictionary<string, FeatureStatus> Statuses => statuses;

    public FeatureStatus? FeatureStatus(string id) => statuses.TryGetValue(id, out var s) ? s : null;

    /// <summary>A rebuild finished: geometry, statuses and selection are current.</summary>
    public event Action? Built;

    public void LoadDocument(PartDocument doc)
    {
        Selection.Clear();
        Mesh = null;
        Faces = new();
        Edges = new();
        Bbox = null;
        statuses.Clear();
        FitPending = true;
        Assembly = null;
        AssemblyVisible = null;
        Store.Load(doc);
    }

    /// <summary>Rebuilds the model from the document's features.</summary>
    public BuildResult Rebuild()
    {
        var res = RunBuild(CaptureBuild());
        ApplyBuild(res);
        return res;
    }

    /// <summary>Reads everything a rebuild needs from the document, view state and assembly visibility.</summary>
    public BuildInput CaptureBuild()
    {
        var quality = Settings.Quality;
        if (Assembly is { } assembly)
        {
            var import = Store.Doc.Features.OfType<ImportFeature>().FirstOrDefault();
            var visible = new HashSet<string>(StringComparer.Ordinal);
            foreach (var leaf in assembly.Leaves)
                if (AssemblyVisible?.Invoke(leaf) ?? true) visible.Add(leaf.Id);
            return new BuildInput
            {
                Assembly = assembly,
                Visible = leaf => visible.Contains(leaf.Id),
                Rotation = import?.Rotation ?? Quat.Identity,
                Offset = import?.Offset ?? Vec3.Zero,
                FeatureId = import?.Id ?? "",
                Quality = quality,
            };
        }
        var features = Store.Doc.Features;
        var copy = features.Count == 0
            ? new List<Feature>()
            : ThreeDJson.Deserialize<List<Feature>>(ThreeDJson.Serialize(features));
        return new BuildInput
        {
            Features = copy,
            Blobs = new Dictionary<string, string>(Store.Doc.Blobs),
            Quality = quality,
        };
    }

    /// <summary>Builds the geometry for the given input; safe to call on a worker thread.</summary>
    public BuildResult RunBuild(BuildInput input)
    {
        if (input.Assembly is { } assembly)
            return builder.BuildAssembly(assembly, leaf => input.Visible?.Invoke(leaf) ?? true, input.Quality, input.Rotation, input.Offset, input.FeatureId);
        return builder.Build(new BuildRequest
        {
            Features = input.Features,
            Blobs = input.Blobs,
            Quality = input.Quality,
        });
    }

    /// <summary>Publishes a finished build as the session's current geometry (UI thread).</summary>
    public void ApplyBuild(BuildResult res)
    {
        BuildVersion++;
        statuses.Clear();
        foreach (var s in res.Status) statuses[s.Id] = s;
        Faces = res.Faces;
        Edges = res.Edges;
        Bbox = res.Bbox;
        Mesh = res.Mesh;
        BuildMs = res.Ms;
        evaluation.AdoptState(builder.Current);
        Selection.Revalidate(Faces, Edges);
        Built?.Invoke();
    }

    public MassProperties? MassProperties() => evaluation.MassProperties();

    public MeasureResult Measure(MeasureTarget a, MeasureTarget b) => evaluation.Measure(a, b);

    public byte[] ExportStep(string? name = null) => evaluation.ExportStep(name);

    public byte[] ExportIges(string? name = null) => evaluation.ExportIges(name);

    public byte[] ExportStl(double quality) => evaluation.ExportStl(quality);

    public IReadOnlyList<FeatureStatus> FailedStatuses()
    {
        var order = new Dictionary<string, int>();
        for (var i = 0; i < Store.Doc.Features.Count; i++) order[Store.Doc.Features[i].Id] = i;
        return statuses.Values.Where(s => !s.Ok).OrderBy(s => order.TryGetValue(s.Id, out var i) ? i : int.MaxValue).ToList();
    }
}
