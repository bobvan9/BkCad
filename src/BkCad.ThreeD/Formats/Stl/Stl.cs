// STL import: binary and text STL meshes are read into a triangle mesh. STL
// has no faces or edges of its own, so the mesh keeps its own topology:
// coplanar connected triangles form one face, sharp creases and open
// boundaries become pickable edges, and closed meshes report volume. The
// prepared mesh is stored as compact text for the regular import path.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Formats.Stl;

public sealed class StlImport
{
    /// <summary>The mesh in compact encoded form, for the regular import path.</summary>
    public string Mesh { get; set; } = "";
    /// <summary>Triangles read from the file.</summary>
    public int Triangles { get; set; }
    /// <summary>Faces after coplanar facets are merged.</summary>
    public int Faces { get; set; }
    public int Solids { get; set; }
    /// <summary>Open shells imported as surfaces.</summary>
    public int Sheets { get; set; }
    /// <summary>Facets dropped because they have no area or could not be built.</summary>
    public int Skipped { get; set; }
    public List<string> Problems { get; set; } = new();
}

public static class Stl
{
    private const int MaxTriangles = 2_000_000;

    private readonly struct Tri
    {
        public readonly Vec3 A, B, C;
        public Tri(Vec3 a, Vec3 b, Vec3 c) { A = a; B = b; C = c; }
    }

    /// <summary>
    /// Reads a binary or text STL file into one mesh body: closed shells report
    /// volume, open meshes stay surfaces. Coordinates are taken as millimetres.
    /// </summary>
    public static StlImport Import(byte[] data)
    {
        if (data == null || data.Length == 0) throw new FeatureError("The STL file is empty.");
        List<Tri> triangles;
        int read, skipped;
        if (IsBinary(data)) (triangles, read, skipped) = ParseBinary(data);
        else (triangles, read, skipped) = ParseText(data);
        if (read == 0) throw new FeatureError("The STL file contains no triangles.");
        if (triangles.Count == 0) throw new FeatureError("The STL file contains only degenerate triangles.");

        var min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
        void Include(Vec3 p)
        {
            if (p.X < min.X) min = new Vec3(p.X, min.Y, min.Z);
            if (p.Y < min.Y) min = new Vec3(min.X, p.Y, min.Z);
            if (p.Z < min.Z) min = new Vec3(min.X, min.Y, p.Z);
            if (p.X > max.X) max = new Vec3(p.X, max.Y, max.Z);
            if (p.Y > max.Y) max = new Vec3(max.X, p.Y, max.Z);
            if (p.Z > max.Z) max = new Vec3(max.X, max.Y, p.Z);
        }
        foreach (var t in triangles)
        {
            Include(t.A);
            Include(t.B);
            Include(t.C);
        }
        var diag = Vec.Dist(min, max);
        if (!(diag > 0) || !double.IsFinite(diag)) throw new FeatureError("The STL file contains only degenerate triangles.");

        // Facets with no area cannot bound a face; drop them relative to the model size.
        var areaEps = diag * diag * 1e-12;
        // Duplicated STL vertices differ by no more than single precision rounding;
        // weld them relative to the model so the triangles share corners and edges.
        var weldTol = Math.Max(diag * 1e-5, 1e-9);
        var cell = weldTol;
        var verts = new List<Vec3>(triangles.Count / 2 + 4);
        var cells = new Dictionary<(long, long, long), List<int>>(triangles.Count / 2 + 4);
        var indices = new List<int>(triangles.Count * 3);

        int VertexOf(Vec3 p)
        {
            var cx = (long)Math.Floor((p.X - min.X) / cell);
            var cy = (long)Math.Floor((p.Y - min.Y) / cell);
            var cz = (long)Math.Floor((p.Z - min.Z) / cell);
            bool Found(int x, int y, int z, out int idx)
            {
                idx = -1;
                var key = (cx + x, cy + y, cz + z);
                if (!cells.TryGetValue(key, out var list)) return false;
                foreach (var i in list)
                {
                    var d = verts[i] - p;
                    if (Vec.Dot(d, d) <= weldTol * weldTol) { idx = i; return true; }
                }
                return false;
            }
            if (!Found(0, 0, 0, out var found))
            {
                var hit = false;
                for (var dx = -1; dx <= 1 && !hit; dx++)
                for (var dy = -1; dy <= 1 && !hit; dy++)
                for (var dz = -1; dz <= 1 && !hit; dz++)
                {
                    if (dx == 0 && dy == 0 && dz == 0) continue;
                    if (Found(dx, dy, dz, out found)) hit = true;
                }
            }
            if (found >= 0) return found;
            var id = verts.Count;
            verts.Add(p);
            var own = (cx, cy, cz);
            if (cells.TryGetValue(own, out var bucket)) bucket.Add(id);
            else cells[own] = new List<int> { id };
            return id;
        }

        foreach (var t in triangles)
        {
            var ux = t.B.X - t.A.X; var uy = t.B.Y - t.A.Y; var uz = t.B.Z - t.A.Z;
            var vx = t.C.X - t.A.X; var vy = t.C.Y - t.A.Y; var vz = t.C.Z - t.A.Z;
            var nx = uy * vz - uz * vy;
            var ny = uz * vx - ux * vz;
            var nz = ux * vy - uy * vx;
            var cross = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (!(cross > areaEps)) { skipped++; continue; }
            var ia = VertexOf(t.A);
            var ib = VertexOf(t.B);
            var ic = VertexOf(t.C);
            if (ia == ib || ib == ic || ic == ia) { skipped++; continue; }
            indices.Add(ia);
            indices.Add(ib);
            indices.Add(ic);
        }
        if (indices.Count == 0) throw new FeatureError("The STL file contains only degenerate triangles.");

        var prepared = StlMesh.Prepare(verts.ToArray(), indices.ToArray());
        return new StlImport
        {
            Mesh = StlMesh.Encode(prepared.Vertices, prepared.Triangles),
            Triangles = read,
            Faces = prepared.FaceCount,
            Solids = prepared.Solids,
            Sheets = prepared.Sheets,
            Skipped = skipped,
        };
    }

    /// <summary>Null when the encoded mesh reads, else a readable error.</summary>
    public static string? CheckMesh(string text) => StlMesh.Check(text);

    // ---------- format detection ----------

    private static bool IsBinary(byte[] data)
    {
        if (data.Length >= 84)
        {
            var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80));
            if (84L + 50L * count == data.Length) return true;
        }
        // Binary files may start with "solid" in their 80 byte header, so only
        // treat the data as text when it starts with the word (with optional BOM).
        var start = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) start = 3;
        while (start < data.Length && (data[start] == ' ' || data[start] == '\t' || data[start] == '\r' || data[start] == '\n')) start++;
        if (!StartsWithWord(data, start, "solid")) return true;
        // Some binary files start with "solid" and carry padding after the
        // triangles; their header holds raw floats (bytes of zero) and they lack
        // the facet keywords a text STL has near its start.
        var probe = Math.Min(data.Length, 512);
        for (var i = 0; i < probe; i++) if (data[i] == 0) return true;
        return !ContainsWord(data, probe, "facet") && !ContainsWord(data, probe, "endsolid");
    }

    private static bool ContainsWord(byte[] data, int limit, string word)
    {
        for (var i = 0; i + word.Length <= limit; i++)
        {
            var ok = true;
            for (var k = 0; k < word.Length; k++)
            {
                if (char.ToLowerInvariant((char)data[i + k]) != word[k]) { ok = false; break; }
            }
            if (ok) return true;
        }
        return false;
    }

    private static bool StartsWithWord(byte[] data, int start, string word)
    {
        if (data.Length - start < word.Length) return false;
        for (var i = 0; i < word.Length; i++)
        {
            var c = (char)data[start + i];
            if (char.ToLowerInvariant(c) != word[i]) return false;
        }
        var next = start + word.Length;
        return next >= data.Length || data[next] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
    }

    // ---------- binary ----------

    private static (List<Tri> Tris, int Read, int Skipped) ParseBinary(byte[] data)
    {
        if (data.Length < 84) throw new FeatureError("The STL file is damaged or incomplete.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80));
        if (count == 0) return (new List<Tri>(), 0, 0);
        if (count > MaxTriangles) throw new FeatureError("The STL file has too many triangles to open.");
        var expected = 84L + 50L * count;
        if (data.Length < expected) throw new FeatureError("The STL file is damaged or incomplete.");
        var tris = new List<Tri>((int)count);
        var skipped = 0;
        var offset = 84;
        for (var i = 0; i < count; i++)
        {
            var p = offset + 12;
            var ax = ReadFloat(data, ref p); var ay = ReadFloat(data, ref p); var az = ReadFloat(data, ref p);
            var bx = ReadFloat(data, ref p); var by = ReadFloat(data, ref p); var bz = ReadFloat(data, ref p);
            var cx = ReadFloat(data, ref p); var cy = ReadFloat(data, ref p); var cz = ReadFloat(data, ref p);
            offset += 50;
            if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(az) ||
                !double.IsFinite(bx) || !double.IsFinite(by) || !double.IsFinite(bz) ||
                !double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(cz))
            {
                skipped++;
                continue;
            }
            tris.Add(new Tri(new Vec3(ax, ay, az), new Vec3(bx, by, bz), new Vec3(cx, cy, cz)));
        }
        return (tris, (int)count, skipped);
    }

    private static double ReadFloat(byte[] data, ref int offset)
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset));
        offset += 4;
        return value;
    }

    // ---------- text ----------

    private ref struct TextReader
    {
        private readonly string _s;
        private int _i;

        public TextReader(string s) { _s = s; _i = 0; }
        public bool AtEnd => _i >= _s.Length;

        public void SkipWhitespace()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        public ReadOnlySpan<char> Next()
        {
            SkipWhitespace();
            if (_i >= _s.Length) return default;
            var start = _i;
            while (_i < _s.Length && !char.IsWhiteSpace(_s[_i])) _i++;
            return _s.AsSpan(start, _i - start);
        }

        public void SkipLine()
        {
            while (_i < _s.Length && _s[_i] != '\n' && _s[_i] != '\r') _i++;
        }

        public void Expect(string word)
        {
            var token = Next();
            if (!token.Equals(word, StringComparison.OrdinalIgnoreCase))
                throw new FeatureError("The STL file is damaged: a facet record is incomplete or out of order.");
        }

        public double Number()
        {
            var token = Next();
            if (token.IsEmpty || !double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                throw new FeatureError("The STL file is damaged: it has an invalid number.");
            return value;
        }
    }

    private static (List<Tri> Tris, int Read, int Skipped) ParseText(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var r = new TextReader(text);
        r.SkipWhitespace();
        if (r.AtEnd) throw new FeatureError("The STL file is empty.");
        var head = r.Next();
        if (!head.Equals("solid", StringComparison.OrdinalIgnoreCase))
            throw new FeatureError("The STL file is damaged: it is neither binary nor text STL.");
        r.SkipLine();

        var tris = new List<Tri>();
        var read = 0;
        var skipped = 0;
        while (true)
        {
            r.SkipWhitespace();
            if (r.AtEnd) break;
            var token = r.Next();
            if (token.Equals("endsolid", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("solid", StringComparison.OrdinalIgnoreCase))
            {
                r.SkipLine();
                continue;
            }
            if (!token.Equals("facet", StringComparison.OrdinalIgnoreCase))
                throw new FeatureError("The STL file is damaged: a facet record is incomplete or out of order.");
            r.Expect("normal");
            r.Number();
            r.Number();
            r.Number();
            r.Expect("outer");
            r.Expect("loop");
            r.Expect("vertex");
            var a = new Vec3(r.Number(), r.Number(), r.Number());
            r.Expect("vertex");
            var b = new Vec3(r.Number(), r.Number(), r.Number());
            r.Expect("vertex");
            var c = new Vec3(r.Number(), r.Number(), r.Number());
            r.Expect("endloop");
            r.Expect("endfacet");
            read++;
            if (read > MaxTriangles) throw new FeatureError("The STL file has too many triangles to open.");
            if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(a.Z) ||
                !double.IsFinite(b.X) || !double.IsFinite(b.Y) || !double.IsFinite(b.Z) ||
                !double.IsFinite(c.X) || !double.IsFinite(c.Y) || !double.IsFinite(c.Z))
            {
                skipped++;
                continue;
            }
            tris.Add(new Tri(a, b, c));
        }
        return (tris, read, skipped);
    }
}
