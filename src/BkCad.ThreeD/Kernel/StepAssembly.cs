// Reads the product structure of a STEP assembly (names, nesting, placements)
// through OpenCascade's XCAF application document.

using System.Text;
using BkCad.Core;
using OCC.Core.IFSelect;
using OCC.Core.Quantity;
using OCC.Core.STEPCAFControl;
using OCC.Core.TDataStd;
using OCC.Core.TDF;
using OCC.Core.TDocStd;
using OCC.Core.TopAbs;
using OCC.Core.TopLoc;
using OCC.Core.XCAFApp;
using OCC.Core.XCAFDoc;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

public sealed class AssemblyNode
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsAssembly { get; init; }
    public AssemblyNode? Parent { get; internal set; }
    public List<AssemblyNode> Children { get; } = new();
    /// <summary>The component shape in its own coordinates.</summary>
    public Sh? LocalShape { get; init; }
    /// <summary>The component shape placed in assembly coordinates (what Open Part opens).</summary>
    public Sh? WorldShape { get; init; }
    public bool HasGeometry { get; init; }
    /// <summary>Per-face sRGB colors (RGBA, alpha 0 = no color) in the leaf's local face order; null when the file has none.</summary>
    public byte[]? FaceColors { get; init; }
    public bool IsLeaf => Children.Count == 0;

    /// <summary>True when this node or one of its descendants carries geometry.</summary>
    public bool HasAnyGeometry
    {
        get
        {
            if (HasGeometry) return true;
            foreach (var child in Children)
                if (child.HasAnyGeometry) return true;
            return false;
        }
    }

    /// <summary>The node's geometry placed in assembly coordinates: a leaf's own shape, or the
    /// compound of its descendant leaves' shapes for a sub-assembly. Null when it holds none.</summary>
    public Sh? PlacedShape()
    {
        if (HasGeometry && WorldShape is { } own && !own.IsNull()) return own;
        var shapes = new List<Sh>();
        foreach (var leaf in LeafNodes())
            if (leaf.HasGeometry && leaf.WorldShape is { } placed && !placed.IsNull()) shapes.Add(placed);
        if (shapes.Count == 0) return null;
        return shapes.Count == 1 ? shapes[0] : Occ.Compound(shapes);
    }

    public IEnumerable<AssemblyNode> LeafNodes()
    {
        if (IsLeaf)
        {
            yield return this;
            yield break;
        }
        foreach (var child in Children)
            foreach (var leaf in child.LeafNodes())
                yield return leaf;
    }
}

public sealed class AssemblyModel
{
    internal string? MeshCachePrefix { get; private init; }
    private string? previewKey;
    private StepMeshCache.Entry[]? previewEntries;

    internal StepMeshCache.Entry[]? TakePreviewEntries(string key)
    {
        var entries = Interlocked.Exchange(ref previewEntries, null);
        return key == previewKey ? entries : null;
    }

    public sealed record DisplayPreview(MeshData Mesh, byte[] Colors, int EdgeCount);
    public AssemblyNode Root { get; }
    public IReadOnlyList<AssemblyNode> Leaves { get; }
    public string RootName => Root.Name;
    public bool IsAssembly => Root.Children.Count > 0;
    /// <summary>Graphical PMI read with the assembly, when requested and present.</summary>
    public PmiModel? Pmi { get; }

    public AssemblyModel(AssemblyNode root, PmiModel? pmi = null)
    {
        Root = root;
        Pmi = pmi is { IsEmpty: false } ? pmi : null;
        var leaves = new List<AssemblyNode>();
        foreach (var leaf in root.LeafNodes())
            if (leaf.HasGeometry)
                leaves.Add(leaf);
        Leaves = leaves;
    }

    public Sh? BuildVisibleShape(Func<AssemblyNode, bool> visible)
    {
        var shapes = new List<Sh>();
        foreach (var leaf in Leaves)
        {
            if (!visible(leaf) || leaf.WorldShape is not { } shape || shape.IsNull()) continue;
            shapes.Add(shape);
        }
        if (shapes.Count == 0) return null;
        return shapes.Count == 1 ? shapes[0] : Occ.Compound(shapes);
    }

    /// <summary>A cheap test before parsing: only STEP files with product occurrences can hold an assembly.</summary>
    public static bool MayContainAssembly(string? stepText) =>
        stepText != null && stepText.Contains("NEXT_ASSEMBLY_USAGE_OCCURRENCE", StringComparison.OrdinalIgnoreCase);

    /// <summary>The same marker test over a file on disk, without loading the whole file.</summary>
    public static bool MayContainAssemblyFile(string path, CancellationToken cancel = default)
    {
        const string marker = "NEXT_ASSEMBLY_USAGE_OCCURRENCE";
        const int chunk = 64 * 1024;
        var buf = new byte[chunk + marker.Length - 1];
        var carry = 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, chunk, FileOptions.SequentialScan);
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var read = stream.Read(buf, carry, chunk);
            if (read <= 0) return false;
            var total = carry + read;
            for (var i = 0; i + marker.Length <= total; i++)
            {
                if (buf[i] != marker[0]) continue;
                var match = true;
                for (var k = 1; k < marker.Length; k++)
                {
                    var c = buf[i + k];
                    if (c >= (byte)'a' && c <= (byte)'z') c -= 32;
                    if (c != marker[k]) { match = false; break; }
                }
                if (match) return true;
            }
            carry = Math.Min(marker.Length - 1, total);
            Buffer.BlockCopy(buf, total - carry, buf, 0, carry);
        }
    }

    /// <summary>
    /// Null for a single-part STEP file or when the product structure cannot be read.
    /// <paramref name="stepText"/> may be null when <paramref name="sourcePath"/> names the file.
    /// <paramref name="sourcePath"/> is the file <paramref name="stepText"/> was decoded
    /// from; passing it avoids copying the whole file to a temporary one.
    /// <paramref name="progress"/> receives OCCT's overall transfer position (0..1).
    /// </summary>
    public static AssemblyModel? Read(string? stepText, string? sourcePath = null, Action<double>? progress = null,
        CancellationToken cancel = default, Action<ReadStage, double>? stagedProgress = null,
        string? meshCacheDirectory = null, double previewQuality = 1,
        Action<DisplayPreview>? onPreview = null, bool withPmi = false)
    {
        if (stepText != null && string.IsNullOrWhiteSpace(stepText)) return null;
        if (string.IsNullOrWhiteSpace(sourcePath) && string.IsNullOrWhiteSpace(stepText)) return null;
        cancel.ThrowIfCancellationRequested();
        string? temp = null;
        var path = sourcePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            temp = Path.Combine(Path.GetTempPath(), $"bkcad-xcaf-{Guid.NewGuid():N}.stp");
            File.WriteAllText(temp, stepText!, new UTF8Encoding(false));
            path = temp;
        }
        try
        {
            var app = XCAFApp_Application.GetApplication();
            var doc = new TDocStd_Document("MDTV-XCAF");
            app.InitDocument(doc);
            var reader = new STEPCAFControl_Reader();
            reader.SetNameMode(true);
            reader.SetColorMode(true);
            if (withPmi)
            {
                reader.SetGDTMode(true);
                reader.SetViewMode(true);
            }
            stagedProgress?.Invoke(ReadStage.Parsing, 0);
            IFSelect_ReturnStatus status;
            string? prefix = null;
            string? key = null;
            StepMeshCache.Entry[]? cached = null;
            PmiModel? pmi = null;
            var pmiRead = false;
            AssemblyModel Result(AssemblyNode node)
            {
                if (withPmi && !pmiRead)
                {
                    pmiRead = true;
                    try { pmi = StepPmi.FromDocument(doc, reader.Reader(), cancel); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception err) when (err is not OutOfMemoryException)
                    {
                        Diagnostics.Report("3D: assembly PMI could not be read", err);
                        pmi = null;
                    }
                }
                return new AssemblyModel(node, pmi) { MeshCachePrefix = prefix, previewKey = key, previewEntries = cached };
            }
            if (cancel.CanBeCanceled || stagedProgress != null || meshCacheDirectory != null)
            {
                using var file = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (meshCacheDirectory != null)
                {
                    prefix = StepMeshCache.SourcePrefix(file, meshCacheDirectory, cancel);
                    file.Position = 0;
                    if (onPreview != null)
                    {
                        key = StepMeshCache.Key(prefix, previewQuality, Quat.Identity, Vec3.Zero, 1);
                        cached = StepMeshCache.Read(key, null, cancel);
                        if (cached != null && StepMeshCache.Preview(cached, cancel) is { } preview)
                            onPreview(preview);
                    }
                }
                var stream = new ProgressStream(file, file.Length, cancel,
                    stagedProgress == null ? null : f => stagedProgress(ReadStage.Parsing, f));
                try
                {
                    status = reader.ReadStream(path!, stream);
                }
                catch (Exception) when (cancel.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancel);
                }
            }
            else
            {
                status = reader.ReadFile(path!);
            }
            cancel.ThrowIfCancellationRequested();
            if (status != IFSelect_ReturnStatus.IFSelect_RetDone) return null;
            if (stagedProgress != null)
            {
                stagedProgress(ReadStage.Parsing, 1);
                stagedProgress(ReadStage.Transferring, 0);
            }
            try
            {
                if (progress == null && stagedProgress == null)
                {
                    if (!reader.Transfer(doc)) return null;
                }
                else
                {
                    var relay = new ProgressRelay(f =>
                    {
                        progress?.Invoke(f);
                        stagedProgress?.Invoke(ReadStage.Transferring, f);
                    }, cancel);
                    var done = reader.Transfer(doc, relay.Start());
                    GC.KeepAlive(relay);
                    cancel.ThrowIfCancellationRequested();
                    if (!done) return null;
                }
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            var shapeTool = XCAFDoc_DocumentTool.ShapeTool(doc.Main());
            var colorTool = XCAFDoc_DocumentTool.ColorTool(doc.Main());
            var free = new TDF_LabelSequence();
            shapeTool.GetFreeShapes(free);
            if (free.Count == 0) return null;
            if (free.Count == 1)
            {
                var root = BuildNode(free.Value(1), colorTool, new TopLoc_Location(), "0", null, 0);
                if (root == null || root.Children.Count == 0) return null;
                return Result(root);
            }
            var group = new AssemblyNode { Id = "", Name = "", IsAssembly = true };
            for (var i = 1; i <= free.Count; i++)
            {
                var child = BuildNode(free.Value(i), colorTool, new TopLoc_Location(), i.ToString(), null, 1);
                if (child != null)
                {
                    child.Parent = group;
                    group.Children.Add(child);
                }
            }
            return group.Children.Count > 0 ? Result(group) : null;
        }
        finally
        {
            if (temp != null)
            {
                try { File.Delete(temp); }
                catch (Exception err) when (err is not OutOfMemoryException) { Diagnostics.Report($"3D: could not delete temporary file {temp}", err); }
            }
        }
    }

    private static AssemblyNode? BuildNode(TDF_Label label, XCAFDoc_ColorTool colorTool, TopLoc_Location world, string path, string? occurrenceName, int depth)
    {
        if (depth > 64) return null;
        var name = CleanName(NameOf(label));
        if (name.Length == 0) name = CleanName(occurrenceName ?? "");
        var comps = new TDF_LabelSequence();
        var hasComponents = XCAFDoc_ShapeTool.GetComponents(label, comps, false) && comps.Count > 0;
        if (!hasComponents)
        {
            var shape = XCAFDoc_ShapeTool.GetShape(label);
            if (shape == null || shape.IsNull()) return null;
            var repaired = Occ.Repair(shape);
            if (repaired.Changed) shape = repaired.Shape;
            var worldShape = world.IsIdentity() ? shape : shape.Moved(world);
            if (Occ.IsEmpty(worldShape)) return null;
            return new AssemblyNode
            {
                Id = path,
                Name = name.Length > 0 ? name : "Part",
                IsAssembly = false,
                LocalShape = shape,
                WorldShape = worldShape,
                HasGeometry = true,
                FaceColors = ReadFaceColors(colorTool, label, shape, worldShape),
            };
        }
        var node = new AssemblyNode { Id = path, Name = name, IsAssembly = true };
        for (var i = 1; i <= comps.Count; i++)
        {
            var comp = comps.Value(i);
            var localLoc = XCAFDoc_ShapeTool.GetLocation(comp);
            var childWorld = world.Multiplied(localLoc);
            var occName = CleanName(NameOf(comp));
            var referred = comp;
            if (XCAFDoc_ShapeTool.IsReference(comp))
            {
                var refLabel = new TDF_Label();
                if (XCAFDoc_ShapeTool.GetReferredShape(comp, refLabel)) referred = refLabel;
            }
            var child = BuildNode(referred, colorTool, childWorld, path + "/" + i, occName, depth + 1);
            if (child == null) continue;
            child.Parent = node;
            node.Children.Add(child);
        }
        return node.Children.Count > 0 ? node : null;
    }

    /// <summary>
    /// The part's color (label or instance, general then surface) for every face, with per-face
    /// sub-shape colors laid over it. Skips the work when the label carries no colors.
    /// </summary>
    private static byte[]? ReadFaceColors(XCAFDoc_ColorTool colorTool, TDF_Label label, Sh localShape, Sh worldShape)
    {
        var subs = new TDF_LabelSequence();
        var hasSubs = XCAFDoc_ShapeTool.GetSubShapes(label, subs) && subs.Count > 0;
        var hasPartColor = TryLabelColor(label, out var partColor) || TryShapeColor(colorTool, worldShape, out partColor);
        if (!hasPartColor && !hasSubs) return null;
        var faces = Occ.SubShapes(localShape, TopoKind.face);
        if (faces.Count == 0) return null;
        byte[]? colors = null;
        if (hasPartColor)
        {
            colors = new byte[faces.Count * 4];
            var rgb = ToSrgb(partColor);
            for (var k = 0; k < faces.Count; k++)
            {
                colors[k * 4] = rgb[0];
                colors[k * 4 + 1] = rgb[1];
                colors[k * 4 + 2] = rgb[2];
                colors[k * 4 + 3] = 255;
            }
        }
        if (hasSubs)
        {
            var index = new Occ.ShapeIndex(faces);
            for (var i = 1; i <= subs.Count; i++)
            {
                var subLabel = subs.Value(i);
                var subShape = XCAFDoc_ShapeTool.GetShape(subLabel);
                if (subShape == null || subShape.IsNull() || subShape.ShapeType() != TopAbs_ShapeEnum.TopAbs_FACE) continue;
                if (!TryLabelColor(subLabel, out var subColor)) continue;
                var fi = index.Find(subShape);
                if (fi < 0) continue;
                colors ??= new byte[faces.Count * 4];
                var rgb = ToSrgb(subColor);
                colors[fi * 4] = rgb[0];
                colors[fi * 4 + 1] = rgb[1];
                colors[fi * 4 + 2] = rgb[2];
                colors[fi * 4 + 3] = 255;
            }
        }
        return colors;
    }

    private static bool TryLabelColor(TDF_Label label, out Quantity_Color color)
    {
        color = new Quantity_Color();
        if (XCAFDoc_ColorTool.GetColor(label, XCAFDoc_ColorType.XCAFDoc_ColorGen, ref color)) return true;
        color = new Quantity_Color();
        return XCAFDoc_ColorTool.GetColor(label, XCAFDoc_ColorType.XCAFDoc_ColorSurf, ref color);
    }

    private static bool TryShapeColor(XCAFDoc_ColorTool colorTool, Sh shape, out Quantity_Color color)
    {
        color = new Quantity_Color();
        if (colorTool.GetInstanceColor(shape, XCAFDoc_ColorType.XCAFDoc_ColorGen, ref color)) return true;
        color = new Quantity_Color();
        return colorTool.GetInstanceColor(shape, XCAFDoc_ColorType.XCAFDoc_ColorSurf, ref color);
    }

    // Quantity_Color reports linear RGB; the renderer's override bytes are sRGB.
    private static byte[] ToSrgb(Quantity_Color color)
    {
        double r = 0, g = 0, b = 0;
        color.Values(ref r, ref g, ref b, Quantity_TypeOfColor.Quantity_TOC_sRGB);
        return new[] { Byte(r), Byte(g), Byte(b) };
    }

    private static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    private static string NameOf(TDF_Label label)
    {
        try
        {
            TDF_Attribute? attr = null;
            if (!label.FindAttribute(TDataStd_Name.GetID(), ref attr) || attr == null) return "";
            return TDataStd_GenericExtString.DownCast(attr)?.Get() ?? "";
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: assembly component name could not be read", err);
            return "";
        }
    }

    private static string CleanName(string s)
    {
        var trimmed = s.Replace('\0', ' ').Trim();
        return trimmed;
    }
}
