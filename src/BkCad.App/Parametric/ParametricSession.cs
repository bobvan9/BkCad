// The parametric part session of the WinForms workspace: the rebuild pipeline
// of app.ts (document store -> resolve -> kernel) run inline in this process.

using System.Diagnostics;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.App.Parametric;

internal sealed class ParametricSession
{
    private readonly ModelBuilder builder = new();
    private readonly Dictionary<string, FeatureStatus> statuses = new();
    private Dictionary<string, string> resolveErrors = new();

    public DocStore Store { get; } = new();
    public Selection Selection { get; } = new();
    public Settings Settings { get; set; } = AppSettings.Default;
    public List<FaceInfo> Faces { get; private set; } = new();
    public List<EdgeInfo> Edges { get; private set; } = new();
    public Dictionary<string, Frame> Frames { get; private set; } = new();
    public List<WeldMemberInfo> Weldments { get; private set; } = new();
    public BBox? Bbox { get; private set; }
    public MeshData? Mesh { get; private set; }
    public double BuildMs { get; private set; }
    public int BuildVersion { get; private set; }
    public Dictionary<string, string> ResolveErrors { get; private set; } = new();
    /// <summary>Number of features the last build ran to (rollback, sketch or edit position).</summary>
    public int BuildUpTo { get; private set; }
    /// <summary>Preview tool body for the feature being edited, as built.</summary>
    public MeshData? PreviewMesh { get; private set; }
    public string? PreviewKind { get; private set; }
    public bool PreviewCut { get; private set; }
    public string? PreviewError { get; private set; }
    public string? PreviewWarning { get; private set; }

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
        Frames = new();
        Weldments = new();
        Bbox = null;
        PreviewMesh = null;
        PreviewKind = null;
        PreviewError = null;
        PreviewWarning = null;
        resolveErrors = new();
        statuses.Clear();
        FitPending = true;
        Store.Load(doc);
    }

    public void OpenExample(Example example) => LoadDocument(example.Make());

    public void NewPart(string name = "Part1", UnitSystem units = UnitSystem.MMGS) =>
        LoadDocument(Document.NewDocument(name, units));

    /// <summary>
    /// Rebuilds the model. <paramref name="buildLimit"/> is the number of features the
    /// model shows (rollback, sketch or edit position); <paramref name="preview"/> is
    /// the feature being edited, built on top without joining the model.
    /// </summary>
    public BuildResult Rebuild(int? buildLimit = null, Feature? preview = null, bool previewIsCut = false)
    {
        var r = Store.Resolve();
        var upTo = Math.Max(0, Math.Min(buildLimit ?? Store.BuiltCount, r.Features.Count));
        Feature? resolvedPreview = null;
        if (preview != null)
        {
            // Evaluate preview parameters through a temporary store pass.
            var trial = new List<Feature>();
            for (var i = 0; i < upTo && i < Store.Doc.Features.Count; i++) trial.Add(Store.Doc.Features[i]);
            trial.Add(preview);
            try
            {
                var feats = new DocStore(Document.WithFeatures(Store.Doc, trial)).Resolve().Features;
                resolvedPreview = upTo < feats.Count ? feats[upTo] : preview;
            }
            catch
            {
                resolvedPreview = preview;
            }
        }
        // Sketches keep the shape they were last solved to; other features with
        // a value that cannot be evaluated fail rather than build with zero.
        Dictionary<string, string>? invalid = null;
        foreach (var kv in r.Errors)
        {
            if (Store.Feature(kv.Key)?.Type == FeatureType.sketch) continue;
            invalid ??= new Dictionary<string, string>();
            invalid[kv.Key] = kv.Value;
        }
        var res = builder.Build(new BuildRequest
        {
            Features = r.Features,
            UpTo = upTo,
            Blobs = Store.Doc.Blobs,
            Quality = Settings.Quality,
            Preview = resolvedPreview,
            Invalid = invalid,
        });
        resolveErrors = r.Errors;
        BuildVersion++;
        BuildUpTo = upTo;
        PreviewMesh = res.Preview;
        PreviewKind = res.PreviewKind;
        PreviewCut = previewIsCut;
        PreviewError = res.PreviewError;
        PreviewWarning = res.PreviewWarning;
        statuses.Clear();
        foreach (var s in res.Status) statuses[s.Id] = s;
        foreach (var kv in resolveErrors)
        {
            // A suppressed feature is not built, so its values are not used either.
            var suppressed = Store.Feature(kv.Key)?.Suppressed == true || (statuses.TryGetValue(kv.Key, out var st) && st.Suppressed == true);
            if (!suppressed) statuses[kv.Key] = new FeatureStatus { Id = kv.Key, Ok = false, Error = kv.Value };
        }
        Faces = res.Faces;
        Edges = res.Edges;
        Frames = res.Frames;
        Weldments = res.Weldments ?? new();
        Bbox = res.Bbox;
        Mesh = res.Mesh;
        BuildMs = res.Ms;
        Selection.Revalidate(Faces, Edges);
        Built?.Invoke();
        return res;
    }

    public MassProperties? MassProperties() => builder.MassProperties();

    public IReadOnlyList<FeatureStatus> FailedStatuses()
    {
        var order = new Dictionary<string, int>();
        for (var i = 0; i < Store.Doc.Features.Count; i++) order[Store.Doc.Features[i].Id] = i;
        return statuses.Values.Where(s => !s.Ok).OrderBy(s => order.TryGetValue(s.Id, out var i) ? i : int.MaxValue).ToList();
    }
}
