// Ported from reference/everything/src/parametric/src/model/weldments.ts (AGPL-3.0-only).

using System.Globalization;
using System.Text.RegularExpressions;

namespace BkCad.Parametric.Model;

/// <summary>A member as built, reported by the geometry kernel with every rebuild.</summary>
public sealed class WeldMemberInfo
{
    /// <summary>Structural member feature.</summary>
    public string Feature { get; set; } = "";
    /// <summary>Sketch segment the member runs along ("sketch/entity").</summary>
    public string Member { get; set; } = "";
    public int Group { get; set; }
    public string Standard { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Size { get; set; } = "";
    /// <summary>e.g. "SQ TUBE 40 x 40 x 3".</summary>
    public string Desc { get; set; } = "";
    /// <summary>Overall length (long point to long point), mm.</summary>
    public double Length { get; set; }
    /// <summary>End cut angles from square, degrees (0 for a square cut, 45 for a miter of a right-angle corner).</summary>
    public double Angle1 { get; set; }
    public double Angle2 { get; set; }
    /// <summary>Volume of the member, mm³.</summary>
    public double Volume { get; set; }
    /// <summary>Cross-section area, mm².</summary>
    public double Area { get; set; }
    /// <summary>The member follows an arc.</summary>
    public bool Curved { get; set; }
    /// <summary>Radius of the arc it follows (sketch arc), mm.</summary>
    public double? Radius { get; set; }
}

public sealed class CutListItem
{
    public int Item { get; set; }
    public int Quantity { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Length of one piece, mm.</summary>
    public double Length { get; set; }
    public double Angle1 { get; set; }
    public double Angle2 { get; set; }
    /// <summary>Mass of one piece, kg.</summary>
    public double Mass { get; set; }
    public double TotalLength { get; set; }
    public double TotalMass { get; set; }
    public bool Curved { get; set; }
    /// <summary>Radius of the arc a curved piece follows, mm.</summary>
    public double? Radius { get; set; }
    public List<MemberRef> Members { get; set; } = new();
}

public sealed class CutList
{
    public List<CutListItem> Items { get; set; } = new();
    /// <summary>Pieces in all.</summary>
    public int Count { get; set; }
    public double TotalLength { get; set; }
    /// <summary>kg</summary>
    public double TotalMass { get; set; }
    /// <summary>The density used, kg/m³, and whether it is the part's material.</summary>
    public double Density { get; set; }
    public string? Material { get; set; }
    /// <summary>A later feature other than a cut (a fillet, a shell) changed the members: the masses are from before it.</summary>
    public bool MassApproximate { get; set; }
}

public sealed class CutListRows
{
    public List<string> Header { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
    public List<string> Total { get; set; } = new();
}

public static class Weldments
{
    /// <summary>A member's key inside its feature: the sketch segment it runs along.</summary>
    public static string MemberKey(SegmentRef s) => $"{s.Sketch}/{s.Entity}";

    private static readonly Regex FaceRx = new(@"\A([^:|@#/]+):([^:|@#/]+\/[^:|@#/]+):\d+(?:#\d+)?\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// The member a face of a structural member belongs to. Member faces are
    /// named "&lt;feature&gt;:&lt;sketch&gt;/&lt;entity&gt;:&lt;n&gt;".
    /// </summary>
    public static MemberRef? MemberOfFace(string name)
    {
        var m = FaceRx.Match(name);
        return m.Success ? new MemberRef { Feature = m.Groups[1].Value, Member = m.Groups[2].Value } : null;
    }

    public static bool SameMember(MemberRef a, MemberRef b) => a.Feature == b.Feature && a.Member == b.Member;

    public static StructuralMemberFeature NewStructuralMember(string id, string name, List<List<SegmentRef>>? groups = null)
    {
        return new StructuralMemberFeature
        {
            Id = id, Name = name, Standard = "iso", Profile = "squareTube", Size = "40x40x3",
            Groups = (groups ?? new()).Select(segments => new MemberGroup { Segments = segments }).ToList(),
            Rotation = 0, Mirror = false, Pierce = "centroid", Corner = "miter", Gap = 0, TrimGroups = true, Gap2 = 0,
        };
    }

    public static TrimExtendFeature NewTrimExtend(string id, string name) => new()
    {
        Id = id, Name = name, Members = new(), Boundary = "faces", Faces = new(), BoundaryMembers = new(), AllowExtension = true, Coped = false, Gap = 0,
    };

    public static EndCapFeature NewEndCap(string id, string name, double thickness) => new()
    {
        Id = id, Name = name, Faces = new(), Thickness = thickness, Offset = 0, Inward = false,
    };

    public static GussetFeature NewGusset(string id, string name, double size, double thickness) => new()
    {
        Id = id, Name = name, Faces = new(), Shape = "triangular", D1 = size, D2 = size, D3 = size / 2, Thickness = thickness, Location = "center", Chamfer = 0,
    };

    public static WeldBeadFeature NewWeldBead(string id, string name, double size) => new() { Id = id, Name = name, Edges = new(), Size = size };

    // ---------- cut list ----------

    /// <summary>Lengths and angles closer than these make identical pieces.</summary>
    public const double LengthTolerance = 0.01;
    public const double AngleTolerance = 0.01;

    /// <summary>
    /// The cut list of a part's weldment: identical members (same profile, same
    /// length and the same end angles, either way round, within the tolerance)
    /// are one item with their quantity. Mass uses the part's material (1000
    /// kg/m³ when it has none, as mass properties do).
    /// </summary>
    public static CutList WeldmentCutList(PartDocument doc, IEnumerable<WeldMemberInfo>? members)
    {
        var density = doc.Material?.Density ?? 1000;
        var items = new List<CutListItem>();
        static bool Close(double a, double b, double t) => Math.Abs(a - b) <= t;
        foreach (var m in members ?? Enumerable.Empty<WeldMemberInfo>())
        {
            // The smaller angle first, so a piece cut the other way round matches.
            var (a1, a2) = m.Angle1 <= m.Angle2 ? (m.Angle1, m.Angle2) : (m.Angle2, m.Angle1);
            var mass = m.Volume * 1e-9 * density;
            // Curved pieces of one length are bent to different radii.
            bool SameBend(CutListItem it) => !it.Curved || Close(it.Radius ?? 0, m.Radius ?? 0, LengthTolerance);
            var same = items.FirstOrDefault(it => it.Description == m.Desc && it.Curved == m.Curved && Close(it.Length, m.Length, LengthTolerance)
                && Close(it.Angle1, a1, AngleTolerance) && Close(it.Angle2, a2, AngleTolerance) && SameBend(it));
            if (same is not null)
            {
                same.Quantity++;
                same.TotalLength += m.Length;
                same.TotalMass += mass;
                same.Members.Add(new MemberRef { Feature = m.Feature, Member = m.Member });
            }
            else
            {
                var item = new CutListItem
                {
                    Item = 0, Quantity = 1, Description = m.Desc, Length = m.Length, Angle1 = a1, Angle2 = a2, Mass = mass, TotalLength = m.Length, TotalMass = mass,
                    Curved = m.Curved, Members = new() { new MemberRef { Feature = m.Feature, Member = m.Member } },
                };
                if (m.Curved && m.Radius is not null) item.Radius = m.Radius;
                items.Add(item);
            }
        }
        foreach (var it in items) it.Mass = it.TotalMass / it.Quantity;
        var sorted = items.OrderBy(it => it, Comparer<CutListItem>.Create((a, b) =>
        {
            var c = LocaleCompareNumeric(a.Description, b.Description);
            if (c != 0) return c;
            c = b.Length.CompareTo(a.Length);
            if (c != 0) return c;
            c = a.Angle1.CompareTo(b.Angle1);
            if (c != 0) return c;
            c = a.Angle2.CompareTo(b.Angle2);
            if (c != 0) return c;
            return (a.Radius ?? 0).CompareTo(b.Radius ?? 0);
        })).ToList();
        for (var i = 0; i < sorted.Count; i++) sorted[i].Item = i + 1;
        return new CutList
        {
            Items = sorted,
            Count = sorted.Sum(it => it.Quantity),
            TotalLength = sorted.Sum(it => it.TotalLength),
            TotalMass = sorted.Sum(it => it.TotalMass),
            Density = density,
            Material = doc.Material?.Name,
        };
    }

    /// <summary>Comparison like String.prototype.localeCompare(other, 'en', { numeric: true }).</summary>
    private static int LocaleCompareNumeric(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            var ca = a[i];
            var cb = b[j];
            if (char.IsAsciiDigit(ca) && char.IsAsciiDigit(cb))
            {
                var si = i;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                var sj = j;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                var nc = string.CompareOrdinal(na, nb);
                if (nc != 0) return nc;
                continue;
            }
            var la = char.ToLowerInvariant(ca);
            var lb = char.ToLowerInvariant(cb);
            if (la != lb) return la.CompareTo(lb);
            i++; j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    /// <summary>Cut list rows as text in the part's units: what the dialog shows and the CSV holds.</summary>
    public static CutListRows CutListRows(CutList list, UnitSystem units, double decimals)
    {
        var u = Units.UNIT_SYSTEMS[units];
        string Len(double mm) => Units.FormatNumber(mm / u.Scale, decimals);
        string Mass(double kg) => Units.FormatNumber(kg / u.MassScale, Math.Max(2, decimals));
        static string Ang(double d) => Units.FormatNumber(d, 2);
        var m = list.MassApproximate ? $"{u.Mass}, before later changes" : u.Mass;
        var rows = list.Items.Select(it => new List<string>
        {
            it.Item.ToString(CultureInfo.InvariantCulture), it.Quantity.ToString(CultureInfo.InvariantCulture),
            it.Description + (it.Curved ? (it.Radius is not null ? $" (curved, R {Len(it.Radius.Value)})" : " (curved)") : ""),
            Len(it.Length), Ang(it.Angle1), Ang(it.Angle2), Len(it.TotalLength), Mass(it.Mass), Mass(it.TotalMass),
        }).ToList();
        return new CutListRows
        {
            Header = new List<string> { "Item", "Qty", "Description", $"Length ({u.Length})", "Angle 1 (°)", "Angle 2 (°)", $"Total length ({u.Length})", $"Mass each ({m})", $"Total mass ({m})" },
            Rows = rows,
            Total = new List<string> { "", list.Count.ToString(CultureInfo.InvariantCulture), "Total", "", "", "", Len(list.TotalLength), "", Mass(list.TotalMass) },
        };
    }

    /// <summary>The cut list as CSV (RFC 4180 quoting).</summary>
    public static string CutListCsv(CutList list, UnitSystem units, double decimals)
    {
        var r = CutListRows(list, units, decimals);
        static string Cell(string s) => Regex.IsMatch(s, "[,\"\n\r]") ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
        var lines = new List<List<string>> { r.Header };
        lines.AddRange(r.Rows);
        lines.Add(r.Total);
        return string.Join("\r\n", lines.Select(r => string.Join(",", r.Select(Cell)))) + "\r\n";
    }
}
