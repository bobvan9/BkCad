// The part session of the WinForms workspace: the rebuild pipeline
// (document store -> kernel) run inline in this process.

using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.App.ThreeD;

internal sealed class ThreeDSession
{
    private readonly ModelBuilder builder = new();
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
        Store.Load(doc);
    }

    public void NewPart(string name = "Part1", UnitSystem units = UnitSystem.MMGS) =>
        LoadDocument(Document.NewDocument(name, units));

    /// <summary>Rebuilds the model from the document's features.</summary>
    public BuildResult Rebuild()
    {
        var res = builder.Build(new BuildRequest
        {
            Features = Store.Doc.Features,
            Blobs = Store.Doc.Blobs,
            Quality = Settings.Quality,
        });
        BuildVersion++;
        statuses.Clear();
        foreach (var s in res.Status) statuses[s.Id] = s;
        Faces = res.Faces;
        Edges = res.Edges;
        Bbox = res.Bbox;
        Mesh = res.Mesh;
        BuildMs = res.Ms;
        Selection.Revalidate(Faces, Edges);
        Built?.Invoke();
        return res;
    }

    public MassProperties? MassProperties() => builder.MassProperties();

    public MeasureResult Measure(MeasureTarget a, MeasureTarget b) => builder.Measure(a, b);

    public byte[] ExportStep(string? name = null) => builder.ExportStep(name);

    public byte[] ExportIges(string? name = null) => builder.ExportIges(name);

    public byte[] ExportStl(double quality) => builder.ExportStl(quality);

    public IReadOnlyList<FeatureStatus> FailedStatuses()
    {
        var order = new Dictionary<string, int>();
        for (var i = 0; i < Store.Doc.Features.Count; i++) order[Store.Doc.Features[i].Id] = i;
        return statuses.Values.Where(s => !s.Ok).OrderBy(s => order.TryGetValue(s.Id, out var i) ? i : int.MaxValue).ToList();
    }
}
