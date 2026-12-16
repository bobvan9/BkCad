// Reads the product structure of a STEP assembly (names, nesting, placements)
// through OpenCascade's XCAF application document.

using System.Text;
using OCC.Core.IFSelect;
using OCC.Core.STEPCAFControl;
using OCC.Core.TDataStd;
using OCC.Core.TDF;
using OCC.Core.TDocStd;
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
    /// <summary>The component shape in its own coordinates (what Open Part opens).</summary>
    public Sh? LocalShape { get; init; }
    /// <summary>The component shape placed in assembly coordinates.</summary>
    public Sh? WorldShape { get; init; }
    public bool HasGeometry { get; init; }
    public bool IsLeaf => Children.Count == 0;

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
    public AssemblyNode Root { get; }
    public IReadOnlyList<AssemblyNode> Leaves { get; }
    public string RootName => Root.Name;
    public bool IsAssembly => Root.Children.Count > 0;

    public AssemblyModel(AssemblyNode root)
    {
        Root = root;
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
    public static bool MayContainAssembly(string stepText) =>
        stepText.Contains("NEXT_ASSEMBLY_USAGE_OCCURRENCE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Null for a single-part STEP file or when the product structure cannot be read.
    /// <paramref name="sourcePath"/> is the file <paramref name="stepText"/> was decoded
    /// from; passing it avoids copying the whole file to a temporary one.
    /// </summary>
    public static AssemblyModel? Read(string stepText, string? sourcePath = null)
    {
        if (string.IsNullOrWhiteSpace(stepText)) return null;
        string? temp = null;
        var path = sourcePath;
        if (path == null)
        {
            temp = Path.Combine(Path.GetTempPath(), $"bkcad-xcaf-{Guid.NewGuid():N}.stp");
            File.WriteAllText(temp, stepText, new UTF8Encoding(false));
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
            if (reader.ReadFile(path) != IFSelect_ReturnStatus.IFSelect_RetDone) return null;
            if (!reader.Transfer(doc)) return null;
            var shapeTool = XCAFDoc_DocumentTool.ShapeTool(doc.Main());
            var free = new TDF_LabelSequence();
            shapeTool.GetFreeShapes(free);
            if (free.Count == 0) return null;
            if (free.Count == 1)
            {
                var root = BuildNode(free.Value(1), new TopLoc_Location(), "0", null, 0);
                if (root == null || root.Children.Count == 0) return null;
                return new AssemblyModel(root);
            }
            var group = new AssemblyNode { Id = "", Name = "", IsAssembly = true };
            for (var i = 1; i <= free.Count; i++)
            {
                var child = BuildNode(free.Value(i), new TopLoc_Location(), i.ToString(), null, 1);
                if (child != null)
                {
                    child.Parent = group;
                    group.Children.Add(child);
                }
            }
            return group.Children.Count > 0 ? new AssemblyModel(group) : null;
        }
        finally
        {
            if (temp != null)
            {
                try { File.Delete(temp); } catch { /* best effort */ }
            }
        }
    }

    private static AssemblyNode? BuildNode(TDF_Label label, TopLoc_Location world, string path, string? occurrenceName, int depth)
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
            var child = BuildNode(referred, childWorld, path + "/" + i, occName, depth + 1);
            if (child == null) continue;
            child.Parent = node;
            node.Children.Add(child);
        }
        return node.Children.Count > 0 ? node : null;
    }

    private static string NameOf(TDF_Label label)
    {
        try
        {
            TDF_Attribute? attr = null;
            if (!label.FindAttribute(TDataStd_Name.GetID(), ref attr) || attr == null) return "";
            return TDataStd_GenericExtString.DownCast(attr)?.Get() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string CleanName(string s)
    {
        var trimmed = s.Replace('\0', ' ').Trim();
        return trimmed;
    }
}
