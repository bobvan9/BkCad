// Rebuilds the Parasolid assembly tree (ASSEMBLY / INSTANCE / TRANSFORM nodes)
// so an X_T assembly is handed to the STEP reader as products and occurrences
// instead of a bag of unplaced BODY definitions.

namespace BkCad.ThreeD.Formats.Sldprt;

public sealed class StepAssemblyNode
{
    public string Name { get; set; } = "";
    public XtNode? Body { get; set; }
    public List<StepAssemblyOccurrence> Occurrences { get; } = new();
}

public sealed class StepAssemblyOccurrence
{
    public string Name { get; set; } = "";
    public StepAssemblyNode Target { get; set; } = null!;
    /// <summary>Row-major 3x3 rotation; local axes are its columns.</summary>
    public double[] Rotation { get; set; } = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
    /// <summary>Translation in metres, the file's base length unit.</summary>
    public double[] Translation { get; set; } = new double[3];
}

internal static class XtAssembly
{
    private static readonly double[] Identity = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };

    private static int? Ptr(XtNode? n, string key) => Pointer(n?.F.GetValueOrDefault(key));

    private static int? Pointer(object? v)
    {
        switch (v)
        {
            case double d when double.IsFinite(d) && d > 0:
                return (int)Math.Round(d);
            case double[] da:
                foreach (var x in da)
                    if (double.IsFinite(x) && x > 0) return (int)Math.Round(x);
                return null;
            case object?[] oa:
                foreach (var x in oa)
                {
                    var p = Pointer(x);
                    if (p != null) return p;
                }
                return null;
            default:
                return null;
        }
    }

    private static List<int> PointerList(object? v)
    {
        var result = new List<int>();
        switch (v)
        {
            case object?[] oa:
                foreach (var x in oa)
                {
                    if (x is double d && double.IsFinite(d) && d > 0) result.Add((int)Math.Round(d));
                }
                break;
            case double[] da:
                foreach (var x in da)
                    if (double.IsFinite(x) && x > 0) result.Add((int)Math.Round(x));
                break;
            case double d when double.IsFinite(d) && d > 0:
                result.Add((int)Math.Round(d));
                break;
        }
        return result;
    }

    private static double[]? Doubles(object? v, int count)
    {
        if (v is double[] da && da.Length == count) return da;
        if (v is object?[] oa && oa.Length == count)
        {
            var r = new double[count];
            for (var i = 0; i < count; i++)
            {
                if (oa[i] is not double d) return null;
                r[i] = d;
            }
            return r;
        }
        return null;
    }

    private static Dictionary<int, string> ReadNames(XtTransmit x)
    {
        var nodes = x.Nodes;
        var defs = new Dictionary<int, string>();
        foreach (var d in nodes.Values)
        {
            if (d.Name != "ATTRIB_DEF") continue;
            if (Ptr(d, "identifier") is int ident && nodes.TryGetValue(ident, out var idNode) &&
                idNode.F.GetValueOrDefault("string") is string s)
                defs[d.Id] = s;
        }
        var nameDefs = defs.Where(kv => kv.Value == "SDL/TYSA_NAME").Select(kv => kv.Key).ToHashSet();
        var names = new Dictionary<int, string>();
        if (nameDefs.Count == 0) return names;
        foreach (var a in nodes.Values.OrderBy(n => n.Id))
        {
            if (a.Name != "ATTRIBUTE") continue;
            if (Ptr(a, "definition") is not int defId || !nameDefs.Contains(defId)) continue;
            if (Ptr(a, "owner") is not int owner || names.ContainsKey(owner)) continue;
            foreach (var fid in PointerList(a.F.GetValueOrDefault("fields")))
            {
                if (!nodes.TryGetValue(fid, out var v)) continue;
                if (v.F.GetValueOrDefault("values") is not string s) continue;
                s = s.Trim();
                if (s.Length > 0) { names[owner] = s; break; }
            }
        }
        return names;
    }

    public static StepAssemblyNode? Build(XtTransmit x, string fallbackName)
    {
        var nodes = x.Nodes;
        var assemblies = nodes.Values.Where(n => n.Name == "ASSEMBLY").OrderBy(n => n.Id).ToDictionary(n => n.Id);
        if (assemblies.Count == 0) return null;
        var instances = nodes.Values.Where(n => n.Name == "INSTANCE").OrderBy(n => n.Id).ToDictionary(n => n.Id);
        var bodies = nodes.Values.Where(n => n.Name == "BODY").OrderBy(n => n.Id).ToDictionary(n => n.Id);
        if (instances.Count == 0 || bodies.Count == 0) return null;

        var names = ReadNames(x);
        var byAssembly = new Dictionary<int, List<int>>();
        foreach (var inst in instances.Values)
        {
            if (Ptr(inst, "assembly") is not int aid) continue;
            if (!byAssembly.TryGetValue(aid, out var list)) byAssembly[aid] = list = new List<int>();
            list.Add(inst.Id);
        }
        var bodyNodes = new Dictionary<int, StepAssemblyNode>();

        StepAssemblyNode? BuildAssembly(int asmId, bool isRoot, HashSet<int> active)
        {
            if (!assemblies.TryGetValue(asmId, out var asm) || !active.Add(asmId)) return null;
            var name = names.TryGetValue(asmId, out var given) && given.Length > 0
                ? given
                : isRoot ? fallbackName : $"Assembly {asmId}";
            var node = new StepAssemblyNode { Name = name };

            var order = new List<int>();
            var seen = new HashSet<int>();
            var cur = Ptr(asm, "sub_instance");
            while (cur is int iid && instances.ContainsKey(iid) && seen.Add(iid))
            {
                order.Add(iid);
                cur = Ptr(instances[iid], "next_in_part");
            }
            if (byAssembly.TryGetValue(asmId, out var extra))
                foreach (var iid in extra)
                    if (seen.Add(iid)) order.Add(iid);

            foreach (var iid in order)
            {
                var inst = instances[iid];
                if (Ptr(inst, "part") is not int partId) continue;
                StepAssemblyNode? target = null;
                if (assemblies.ContainsKey(partId))
                    target = BuildAssembly(partId, false, active);
                else if (bodies.ContainsKey(partId))
                {
                    if (!bodyNodes.TryGetValue(partId, out target))
                    {
                        var bodyName = names.TryGetValue(partId, out var bn) && bn.Length > 0 ? bn : $"Part {partId}";
                        target = new StepAssemblyNode { Name = bodyName, Body = bodies[partId] };
                        bodyNodes[partId] = target;
                    }
                }
                if (target == null) continue;

                var tr = Ptr(inst, "transform") is int tid && nodes.TryGetValue(tid, out var tn) ? tn : null;
                var rot = Doubles(tr?.F.GetValueOrDefault("rotation_matrix"), 9);
                if (rot == null || rot.Any(v => !double.IsFinite(v)) || !UsableRotation(rot)) rot = (double[])Identity.Clone();
                var trans = Doubles(tr?.F.GetValueOrDefault("translation_vector"), 3);
                if (trans == null || trans.Any(v => !double.IsFinite(v))) trans = new double[3];
                node.Occurrences.Add(new StepAssemblyOccurrence
                {
                    Name = target.Name,
                    Target = target,
                    Rotation = rot,
                    Translation = trans,
                });
            }
            active.Remove(asmId);
            return node.Occurrences.Count > 0 ? node : null;
        }

        var roots = assemblies.Values.Where(a => Ptr(a, "ref_instance") == null).OrderBy(a => a.Id).ToList();
        if (roots.Count == 0) return null;
        if (roots.Count == 1)
        {
            var root = BuildAssembly(roots[0].Id, true, new HashSet<int>());
            if (root != null) return root;
            return null;
        }
        // Several unowned assemblies: group them under one synthetic root.
        var multi = new StepAssemblyNode { Name = fallbackName };
        foreach (var a in roots)
        {
            var child = BuildAssembly(a.Id, false, new HashSet<int>());
            if (child == null) continue;
            multi.Occurrences.Add(new StepAssemblyOccurrence
            {
                Name = child.Name,
                Target = child,
                Rotation = (double[])Identity.Clone(),
                Translation = new double[3],
            });
        }
        return multi.Occurrences.Count > 0 ? multi : null;
    }

    private static bool UsableRotation(double[] r)
    {
        // Reject collapsed matrices; slight numerical skew is fixed by Axis2.
        double nx = r[0] * r[0] + r[3] * r[3] + r[6] * r[6];
        double ny = r[1] * r[1] + r[4] * r[4] + r[7] * r[7];
        double nz = r[2] * r[2] + r[5] * r[5] + r[8] * r[8];
        return nx > 0.25 && ny > 0.25 && nz > 0.25;
    }
}
