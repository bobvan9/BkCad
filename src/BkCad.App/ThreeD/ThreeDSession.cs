// The part session of the desktop workspace: the rebuild pipeline
// (document store -> kernel) run inline in this process.

using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.App.ThreeD;

/// <summary>A part opened from an assembly component: its first build reuses the component's
/// geometry already built for the assembly (by the source builder, when given), in the
/// component's placed coordinates.</summary>
internal sealed record ComponentSource(AssemblyModel Assembly, IReadOnlyList<string> LeafIds, Quat Rotation, Vec3 Offset, double Scale = 1, ModelBuilder? Source = null);

internal sealed class ThreeDSession
{
    /// <summary>What one rebuild depends on, taken on the UI thread so a background build never reads the store.</summary>
    public sealed class BuildInput
    {
        public AssemblyModel? Assembly { get; init; }
        public Func<AssemblyNode, bool>? Visible { get; init; }
        public Quat Rotation { get; init; } = Quat.Identity;
        public Vec3 Offset { get; init; } = Vec3.Zero;
        public double Scale { get; init; } = 1;
        public string FeatureId { get; init; } = "";
        public List<Feature> Features { get; init; } = new();
        public Dictionary<string, string> Blobs { get; init; } = new();
        /// <summary>Shapes the file check already read, so the first build need not read the file again.</summary>
        public Dictionary<string, Sh> Prepared { get; init; } = new();
        public double Quality { get; init; }
        public ComponentSource? Component { get; init; }
    }

    private readonly ModelBuilder builder = new();
    private readonly ModelBuilder evaluation = new();
    private readonly Dictionary<string, FeatureStatus> statuses = new();
    private readonly Dictionary<string, Sh> preparedImports = new();

    public DocStore Store { get; } = new();
    public Selection Selection { get; } = new();
    public Settings Settings { get; set; } = AppSettings.Default;
    public List<FaceInfo> Faces { get; private set; } = new();
    public List<EdgeInfo> Edges { get; private set; } = new();
    public BBox? Bbox { get; private set; }
    public MeshData? Mesh { get; private set; }
    public double BuildMs { get; private set; }
    public bool MeshOnly { get; private set; }
    public int BuildVersion { get; private set; }

    /// <summary>The next rebuild frames the view on the part (a document was just loaded).</summary>
    public bool FitPending { get; set; } = true;

    /// <summary>Set when the document holds a STEP assembly instead of a single body.</summary>
    public AssemblyModel? Assembly { get; set; }
    public Func<AssemblyNode, bool>? AssemblyVisible { get; set; }

    /// <summary>Graphical PMI read from the imported STEP file.</summary>
    public PmiModel? Pmi { get; set; }
    /// <summary>The import feature the PMI belongs to (its rotation/offset/scale move the PMI).</summary>
    public string? PmiFeatureId { get; set; }

    public ImportFeature? PmiImport()
    {
        var imports = Store.Doc.Features.OfType<ImportFeature>();
        if (!string.IsNullOrEmpty(PmiFeatureId))
            foreach (var feature in imports)
                if (feature.Id == PmiFeatureId) return feature;
        return imports.FirstOrDefault(f => f.Format == "step") ?? imports.FirstOrDefault();
    }

    /// <summary>Set on the first build of a part opened from an assembly component; read once.</summary>
    public ComponentSource? Component { get; set; }

    public string DocName => Store.Doc.Name;
    public bool Dirty => Store.Dirty;
    public IReadOnlyDictionary<string, FeatureStatus> Statuses => statuses;

    /// <summary>The builder behind the rebuilds, for handing a built assembly component to another session.</summary>
    internal ModelBuilder Builder => builder;

    public FeatureStatus? FeatureStatus(string id) => statuses.TryGetValue(id, out var s) ? s : null;

    /// <summary>A rebuild finished: geometry, statuses and selection are current.</summary>
    public event Action? Built;

    public void LoadDocument(PartDocument doc)
    {
        Selection.Clear();
        Mesh = null;
        MeshOnly = false;
        Faces = new();
        Edges = new();
        Bbox = null;
        statuses.Clear();
        FitPending = true;
        Assembly = null;
        AssemblyVisible = null;
        Pmi = null;
        PmiFeatureId = null;
        Component = null;
        preparedImports.Clear();
        builder.Reset();
        evaluation.Reset();
        Store.Load(doc);
    }

    /// <summary>Lets go of the document and every shape, mesh and cache the closed window held.</summary>
    internal void Release()
    {
        ModelBuilder.ReleaseReadCache(Store.Doc);
        Selection.Clear();
        Mesh = null;
        MeshOnly = false;
        Faces = new();
        Edges = new();
        Bbox = null;
        BuildMs = 0;
        statuses.Clear();
        FitPending = true;
        Assembly = null;
        AssemblyVisible = null;
        Pmi = null;
        PmiFeatureId = null;
        Component = null;
        preparedImports.Clear();
        Built = null;
        BuildVersion++;
        builder.Reset();
        evaluation.Reset();
        Store.Release();
    }

    /// <summary>Hands a shape read while checking an import to the next build of its feature.</summary>
    public void PrepareImport(string blob, Sh shape)
    {
        if (string.IsNullOrEmpty(blob) || shape is null || shape.IsNull()) return;
        preparedImports[blob] = shape;
    }

    /// <summary>Reads everything a rebuild needs from the document, view state and assembly visibility.</summary>
    public BuildInput CaptureBuild(double? qualityOverride = null)
    {
        var quality = qualityOverride ?? Settings.Quality;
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
                Scale = PartTransform.ScaleOf(import),
                FeatureId = import?.Id ?? "",
                Quality = quality,
            };
        }
        var features = Store.Doc.Features;
        var copy = features.Count == 0
            ? new List<Feature>()
            : ThreeDJson.Deserialize<List<Feature>>(ThreeDJson.Serialize(features));
        var component = Component;
        Component = null;
        return new BuildInput
        {
            Features = copy,
            Blobs = new Dictionary<string, string>(Store.Doc.Blobs),
            Prepared = new Dictionary<string, Sh>(preparedImports),
            Quality = quality,
            Component = component,
        };
    }

    /// <summary>Builds the geometry for the given input; safe to call on a worker thread.</summary>
    public BuildResult RunBuild(BuildInput input, Action<int, int, string>? progress = null, Action<BuildResult>? partial = null,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (input.Assembly is { } assembly)
            return builder.BuildAssembly(assembly, leaf => input.Visible?.Invoke(leaf) ?? true, input.Quality, input.Rotation, input.Offset, input.Scale, input.FeatureId, progress, partial, cancel);
        var req = new BuildRequest
        {
            Features = input.Features,
            Blobs = input.Blobs,
            Prepared = input.Prepared,
            Quality = input.Quality,
        };
        if (input.Component is { } component)
        {
            if (component.Source != null)
                builder.AdoptComponent(component.Source, component.Assembly, component.LeafIds, component.Rotation, component.Offset, component.Scale);
            if (builder.BuildComponent(component.Assembly, component.LeafIds, component.Rotation, component.Offset, component.Scale, req, cancel) is { } adopted)
                return adopted;
        }
        return builder.Build(req, cancel);
    }

    /// <summary>Shows the components finished so far while the rest of the build is still running.</summary>
    public void ApplyPartial(BuildResult res)
    {
        Faces = res.Faces;
        Edges = res.Edges;
        Bbox = res.Bbox;
        Mesh = res.Mesh;
        MeshOnly = res.MeshOnly;
    }

    /// <summary>What the view is showing, kept so a failed build can put it back after partial results.</summary>
    public sealed record ShownGeometry(MeshData? Mesh, List<FaceInfo> Faces, List<EdgeInfo> Edges, BBox? Bbox, bool MeshOnly);

    public ShownGeometry CaptureShown() => new(Mesh, Faces, Edges, Bbox, MeshOnly);

    public void RestoreShown(ShownGeometry shown)
    {
        Mesh = shown.Mesh;
        Faces = shown.Faces;
        Edges = shown.Edges;
        Bbox = shown.Bbox;
        MeshOnly = shown.MeshOnly;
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
        MeshOnly = res.MeshOnly;
        BuildMs = res.Ms;
        evaluation.AdoptState(builder.Current);
        Selection.Revalidate(Faces, Edges, MeshOnly ? Mesh?.Vertices : null);
        preparedImports.Clear();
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
