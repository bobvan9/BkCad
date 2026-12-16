// Prepared triangle mesh of an STL import. STL files carry no faces or edges,
// only triangles, so the mesh keeps its own topology: coplanar connected
// triangles are grouped into faces, sharp and boundary edges become pickable
// edges, and distances and mass properties are evaluated on the triangles
// directly. This keeps large sculpted meshes (tens of thousands of facets)
// fast to open, draw and measure without turning every triangle into a
// B-rep face.

using System.Buffers.Binary;
using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Formats.Stl;

public sealed class StlMesh
{
    private const string Magic = "BKSTL001";
    private const double CreaseCos = 0.8660254037844387; // 30 degrees
    private const double SmoothCos = 0.8191520442889918; // 35 degrees

    public Vec3[] Vertices { get; }
    public int[] Triangles { get; }

    public int TriangleCount => Triangles.Length / 3;
    public int FaceCount { get; private set; }
    public int EdgeCount { get; private set; }
    public int Solids { get; private set; }
    public int Sheets { get; private set; }
    public BBox Bbox { get; private set; } = new();
    public double TotalArea { get; private set; }
    public bool HasVolume { get; private set; }
    public double Volume { get; private set; }
    public Vec3 Center { get; private set; }
    public double[] Inertia { get; private set; } = new double[9];

    // Faces: CSR ranges over triangle indices.
    internal int[] FaceTriOffset { get; private set; } = Array.Empty<int>();
    internal int[] FaceTris { get; private set; } = Array.Empty<int>();
    internal Vec3[] FaceNormal { get; private set; } = Array.Empty<Vec3>();
    internal double[] FaceArea { get; private set; } = Array.Empty<double>();
    internal Vec3[] FaceCenter { get; private set; } = Array.Empty<Vec3>();

    // Pickable edges (sharp creases and open boundaries), as vertex pairs.
    internal int[] EdgeA { get; private set; } = Array.Empty<int>();
    internal int[] EdgeB { get; private set; } = Array.Empty<int>();
    internal int[] EdgeFace0 { get; private set; } = Array.Empty<int>();
    internal int[] EdgeFace1 { get; private set; } = Array.Empty<int>();

    private int[] _triFace = Array.Empty<int>();

    public static StlMesh Prepare(Vec3[] vertices, int[] triangles) => new(vertices, triangles);

    private StlMesh(Vec3[] vertices, int[] triangles)
    {
        Vertices = vertices;
        Triangles = triangles;
        Prepare();
    }

    // ---------- storage ----------

    public static string Encode(Vec3[] vertices, int[] triangles)
    {
        var buf = new byte[16 + vertices.Length * 24 + triangles.Length * 4];
        Encoding.ASCII.GetBytes(Magic).CopyTo(buf, 0);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), vertices.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12), triangles.Length / 3);
        var o = 16;
        foreach (var v in vertices)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(o), v.X);
            BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(o + 8), v.Y);
            BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(o + 16), v.Z);
            o += 24;
        }
        foreach (var i in triangles)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), i);
            o += 4;
        }
        return Convert.ToBase64String(buf);
    }

    public static StlMesh Decode(string text)
    {
        if (!TryRead(text, out var verts, out var tris)) throw new FeatureError("The STL mesh data is damaged.");
        return new StlMesh(verts, tris);
    }

    public static string? Check(string text) =>
        TryRead(text, out _, out _) ? null : "The STL mesh data is damaged.";

    private static bool TryRead(string text, out Vec3[] verts, out int[] tris)
    {
        verts = Array.Empty<Vec3>();
        tris = Array.Empty<int>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        byte[] buf;
        try { buf = Convert.FromBase64String(text); }
        catch { return false; }
        if (buf.Length < 16 || Encoding.ASCII.GetString(buf, 0, 8) != Magic) return false;
        var vc = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(8));
        var tc = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(12));
        if (vc < 3 || tc < 1 || vc > 20_000_000 || tc > 10_000_000) return false;
        var expected = 16L + vc * 24L + tc * 12L;
        if (buf.Length != expected) return false;
        var vs = new Vec3[vc];
        var o = 16;
        for (var i = 0; i < vc; i++)
        {
            var x = BinaryPrimitives.ReadDoubleLittleEndian(buf.AsSpan(o));
            var y = BinaryPrimitives.ReadDoubleLittleEndian(buf.AsSpan(o + 8));
            var z = BinaryPrimitives.ReadDoubleLittleEndian(buf.AsSpan(o + 16));
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return false;
            vs[i] = new Vec3(x, y, z);
            o += 24;
        }
        var ts = new int[tc * 3];
        for (var i = 0; i < ts.Length; i++)
        {
            var idx = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(o));
            if (idx < 0 || idx >= vc) return false;
            ts[i] = idx;
            o += 4;
        }
        verts = vs;
        tris = ts;
        return true;
    }

    // ---------- construction ----------

    private sealed class Dsu
    {
        private readonly int[] _p;
        public Dsu(int n) { _p = new int[n]; for (var i = 0; i < n; i++) _p[i] = i; }
        public int Find(int x)
        {
            while (_p[x] != x) { _p[x] = _p[_p[x]]; x = _p[x]; }
            return x;
        }
        public void Union(int a, int b)
        {
            a = Find(a); b = Find(b);
            if (a != b) _p[b] = a;
        }
    }

    private struct EdgeRec
    {
        public int A, B, T0, T1, Count;
    }

    private void Prepare()
    {
        var nv = Vertices.Length;
        var nt = TriangleCount;
        if (nv < 3 || nt < 1) throw new FeatureError("The STL file contains no triangles.");

        // Raw triangle geometry and bounds.
        var triN = new Vec3[nt];
        var triA = new double[nt];
        var triC = new Vec3[nt];
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var v in Vertices)
        {
            if (v.X < minX) minX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Z < minZ) minZ = v.Z;
            if (v.X > maxX) maxX = v.X;
            if (v.Y > maxY) maxY = v.Y;
            if (v.Z > maxZ) maxZ = v.Z;
        }
        Bbox = new BBox { Min = new Vec3(minX, minY, minZ), Max = new Vec3(maxX, maxY, maxZ) };
        var diag = Vec.Dist(Bbox.Min, Bbox.Max);
        if (!(diag > 0) || !double.IsFinite(diag)) throw new FeatureError("The STL file contains only degenerate triangles.");
        var areaEps = diag * diag * 1e-14;

        // Edges and connected components.
        var compDsu = new Dsu(nt);
        var edgeMap = new Dictionary<long, int>(nt * 2);
        var edges = new List<EdgeRec>(nt * 2);
        void AddEdge(int t, int u, int v)
        {
            var a = Math.Min(u, v);
            var b = Math.Max(u, v);
            var key = ((long)a << 32) | (uint)b;
            if (edgeMap.TryGetValue(key, out var idx))
            {
                var rec = edges[idx];
                rec.Count++;
                if (rec.T1 < 0) rec.T1 = t;
                edges[idx] = rec;
                compDsu.Union(rec.T0, t);
            }
            else
            {
                edgeMap[key] = edges.Count;
                edges.Add(new EdgeRec { A = a, B = b, T0 = t, T1 = -1, Count = 1 });
            }
        }

        double totalArea = 0;
        for (var t = 0; t < nt; t++)
        {
            var i0 = Triangles[t * 3];
            var i1 = Triangles[t * 3 + 1];
            var i2 = Triangles[t * 3 + 2];
            var a = Vertices[i0];
            var b = Vertices[i1];
            var c = Vertices[i2];
            var cr = Vec.Cross(b - a, c - a);
            var len = Vec.Len(cr);
            if (!(len > areaEps)) throw new FeatureError("The STL file contains only degenerate triangles.");
            triA[t] = len * 0.5;
            triN[t] = cr * (1 / len);
            triC[t] = (a + b + c) * (1.0 / 3.0);
            totalArea += triA[t];
            AddEdge(t, i0, i1);
            AddEdge(t, i1, i2);
            AddEdge(t, i2, i0);
        }
        TotalArea = totalArea;

        // Connected components: closed when every edge is shared by exactly two triangles.
        var compOfTri = new int[nt];
        var rootToComp = new int[nt];
        Array.Fill(rootToComp, -1);
        var compCount = 0;
        for (var t = 0; t < nt; t++)
        {
            var r = compDsu.Find(t);
            if (rootToComp[r] < 0) rootToComp[r] = compCount++;
            compOfTri[t] = rootToComp[r];
        }
        var compClosed = new bool[compCount];
        Array.Fill(compClosed, true);
        foreach (var e in edges)
            if (e.Count != 2) compClosed[compOfTri[e.T0]] = false;
        var compVol = new double[compCount];
        for (var t = 0; t < nt; t++)
        {
            var a = Vertices[Triangles[t * 3]];
            var b = Vertices[Triangles[t * 3 + 1]];
            var c = Vertices[Triangles[t * 3 + 2]];
            compVol[compOfTri[t]] += Vec.Dot(a, Vec.Cross(b, c)) / 6.0;
        }
        // A closed mesh wound inside out still describes the same solid: turn it round.
        for (var t = 0; t < nt; t++)
        {
            var c = compOfTri[t];
            if (!compClosed[c] || compVol[c] >= 0) continue;
            var tmp = Triangles[t * 3 + 1];
            Triangles[t * 3 + 1] = Triangles[t * 3 + 2];
            Triangles[t * 3 + 2] = tmp;
            triN[t] = -triN[t];
        }
        Solids = 0;
        foreach (var c in compClosed) if (c) Solids++;
        Sheets = compCount - Solids;

        // Coplanar connected triangles become one face.
        var faceDsu = new Dsu(nt);
        var planeTol = diag * 1e-4;
        foreach (var e in edges)
        {
            if (e.Count != 2) continue;
            var t0 = e.T0;
            var t1 = e.T1;
            if (Vec.Dot(triN[t0], triN[t1]) > 1 - 1e-7 &&
                Math.Abs(Vec.Dot(triN[t0], triC[t1] - triC[t0])) <= planeTol)
                faceDsu.Union(t0, t1);
        }
        rootToComp = new int[nt];
        Array.Fill(rootToComp, -1);
        _triFace = new int[nt];
        var faceCount = 0;
        for (var t = 0; t < nt; t++)
        {
            var r = faceDsu.Find(t);
            if (rootToComp[r] < 0) rootToComp[r] = faceCount++;
            _triFace[t] = rootToComp[r];
        }
        FaceCount = faceCount;
        var counts = new int[faceCount];
        for (var t = 0; t < nt; t++) counts[_triFace[t]]++;
        FaceTriOffset = new int[faceCount + 1];
        for (var f = 0; f < faceCount; f++) FaceTriOffset[f + 1] = FaceTriOffset[f] + counts[f];
        FaceTris = new int[nt];
        var cursor = new int[faceCount];
        Array.Copy(FaceTriOffset, cursor, faceCount);
        for (var t = 0; t < nt; t++) FaceTris[cursor[_triFace[t]]++] = t;

        FaceNormal = new Vec3[faceCount];
        FaceArea = new double[faceCount];
        FaceCenter = new Vec3[faceCount];
        var nsum = new Vec3[faceCount];
        var csum = new Vec3[faceCount];
        for (var t = 0; t < nt; t++)
        {
            var f = _triFace[t];
            nsum[f] += triN[t] * triA[t];
            csum[f] += triC[t] * triA[t];
            FaceArea[f] += triA[t];
        }
        for (var f = 0; f < faceCount; f++)
        {
            FaceNormal[f] = Vec.Normalize(nsum[f]);
            FaceCenter[f] = FaceArea[f] > 0 ? csum[f] * (1 / FaceArea[f]) : csum[f];
        }

        // Pickable edges: open boundaries, non-manifold edges and sharp creases.
        var ea = new List<int>();
        var eb = new List<int>();
        var ef0 = new List<int>();
        var ef1 = new List<int>();
        foreach (var e in edges)
        {
            var f0 = _triFace[e.T0];
            var f1 = e.T1 >= 0 ? _triFace[e.T1] : -1;
            bool keep;
            if (e.Count != 2) keep = true;
            else if (f0 == f1) keep = false;
            else keep = Vec.Dot(triN[e.T0], triN[e.T1]) < CreaseCos;
            if (!keep) continue;
            ea.Add(e.A);
            eb.Add(e.B);
            ef0.Add(f0);
            ef1.Add(f1 != f0 ? f1 : -1);
        }
        EdgeA = ea.ToArray();
        EdgeB = eb.ToArray();
        EdgeFace0 = ef0.ToArray();
        EdgeFace1 = ef1.ToArray();
        EdgeCount = EdgeA.Length;

        // Mass properties from tetrahedra between the origin and each closed triangle.
        if (Solids > 0)
        {
            double v = 0, cxx = 0, cyy = 0, czz = 0, cxy = 0, cxz = 0, cyz = 0;
            var cm = Vec3.Zero;
            for (var t = 0; t < nt; t++)
            {
                if (!compClosed[compOfTri[t]]) continue;
                var a = Vertices[Triangles[t * 3]];
                var b = Vertices[Triangles[t * 3 + 1]];
                var c = Vertices[Triangles[t * 3 + 2]];
                var vol = Vec.Dot(a, Vec.Cross(b, c)) / 6.0;
                if (vol == 0) continue;
                v += vol;
                cm += (a + b + c) * (vol * 0.25);
                cxx += vol * (a.X * a.X + b.X * b.X + c.X * c.X + a.X * b.X + a.X * c.X + b.X * c.X) / 10.0;
                cyy += vol * (a.Y * a.Y + b.Y * b.Y + c.Y * c.Y + a.Y * b.Y + a.Y * c.Y + b.Y * c.Y) / 10.0;
                czz += vol * (a.Z * a.Z + b.Z * b.Z + c.Z * c.Z + a.Z * b.Z + a.Z * c.Z + b.Z * c.Z) / 10.0;
                cxy += vol * (2 * (a.X * a.Y + b.X * b.Y + c.X * c.Y)
                    + a.X * b.Y + a.Y * b.X + a.X * c.Y + a.Y * c.X + b.X * c.Y + b.Y * c.X) / 20.0;
                cxz += vol * (2 * (a.X * a.Z + b.X * b.Z + c.X * c.Z)
                    + a.X * b.Z + a.Z * b.X + a.X * c.Z + a.Z * c.X + b.X * c.Z + b.Z * c.X) / 20.0;
                cyz += vol * (2 * (a.Y * a.Z + b.Y * b.Z + c.Y * c.Z)
                    + a.Y * b.Z + a.Z * b.Y + a.Y * c.Z + a.Z * c.Y + b.Y * c.Z + b.Z * c.Y) / 20.0;
            }
            var solid = v > Math.Pow(diag, 3) * 1e-12;
            if (solid)
            {
                HasVolume = true;
                Volume = v;
                Center = cm * (1 / v);
                var cx = Center.X; var cy = Center.Y; var cz = Center.Z;
                var ixx = (cyy + czz) - v * (cy * cy + cz * cz);
                var iyy = (cxx + czz) - v * (cx * cx + cz * cz);
                var izz = (cxx + cyy) - v * (cx * cx + cy * cy);
                var ixy = -cxy + v * cx * cy;
                var ixz = -cxz + v * cx * cz;
                var iyz = -cyz + v * cy * cz;
                Inertia = new[] { ixx, ixy, ixz, ixy, iyy, iyz, ixz, iyz, izz };
            }
        }
    }

    // ---------- output ----------

    public MeshData BuildRenderMesh(string featureId, out List<FaceInfo> faces, out List<EdgeInfo> edges)
    {
        var nt = TriangleCount;
        var triN = new Vec3[nt];
        var triA = new double[nt];
        var incident = new List<int>[Vertices.Length];
        for (var i = 0; i < incident.Length; i++) incident[i] = new List<int>();
        for (var t = 0; t < nt; t++)
        {
            var i0 = Triangles[t * 3];
            var i1 = Triangles[t * 3 + 1];
            var i2 = Triangles[t * 3 + 2];
            var a = Vertices[i0];
            var b = Vertices[i1];
            var c = Vertices[i2];
            var cr = Vec.Cross(b - a, c - a);
            var len = Vec.Len(cr);
            triA[t] = len * 0.5;
            triN[t] = len > 0 ? cr * (1 / len) : new Vec3(0, 0, 1);
            incident[i0].Add(t);
            incident[i1].Add(t);
            incident[i2].Add(t);
        }

        var positions = new float[nt * 9];
        var normals = new float[nt * 9];
        var indices = new uint[nt * 3];
        var vertexFace = new float[nt * 3];
        for (var t = 0; t < nt; t++)
        {
            var n = triN[t];
            for (var k = 0; k < 3; k++)
            {
                var vi = Triangles[t * 3 + k];
                var p = Vertices[vi];
                var o = (t * 3 + k) * 3;
                positions[o] = (float)p.X;
                positions[o + 1] = (float)p.Y;
                positions[o + 2] = (float)p.Z;
                // Smooth shading across gentle facets, keeping hard edges crisp.
                var sum = Vec3.Zero;
                foreach (var q in incident[vi])
                    if (Vec.Dot(triN[q], n) >= SmoothCos) sum += triN[q] * triA[q];
                var sn = Vec.Len(sum) > 1e-30 ? Vec.Normalize(sum) : n;
                normals[o] = (float)sn.X;
                normals[o + 1] = (float)sn.Y;
                normals[o + 2] = (float)sn.Z;
                indices[t * 3 + k] = (uint)(t * 3 + k);
                vertexFace[t * 3 + k] = _triFace[t];
            }
        }

        var edgePos = new float[EdgeCount * 6];
        var edgeIds = new float[EdgeCount * 2];
        for (var e = 0; e < EdgeCount; e++)
        {
            var a = Vertices[EdgeA[e]];
            var b = Vertices[EdgeB[e]];
            var o = e * 6;
            edgePos[o] = (float)a.X; edgePos[o + 1] = (float)a.Y; edgePos[o + 2] = (float)a.Z;
            edgePos[o + 3] = (float)b.X; edgePos[o + 4] = (float)b.Y; edgePos[o + 5] = (float)b.Z;
            edgeIds[e * 2] = e;
            edgeIds[e * 2 + 1] = e;
        }

        var vertices = new float[Vertices.Length * 3];
        for (var i = 0; i < Vertices.Length; i++)
        {
            vertices[i * 3] = (float)Vertices[i].X;
            vertices[i * 3 + 1] = (float)Vertices[i].Y;
            vertices[i * 3 + 2] = (float)Vertices[i].Z;
        }

        faces = new List<FaceInfo>(FaceCount);
        for (var f = 0; f < FaceCount; f++)
        {
            var normal = FaceNormal[f];
            faces.Add(new FaceInfo
            {
                Name = $"{featureId}:i{f}",
                Type = "plane",
                Center = FaceCenter[f],
                Area = FaceArea[f],
                Normal = normal,
                Frame = Planes.PlaneFrame(FaceCenter[f], normal),
                Feature = featureId,
            });
        }

        edges = new List<EdgeInfo>(EdgeCount);
        for (var e = 0; e < EdgeCount; e++)
        {
            var a = Vertices[EdgeA[e]];
            var b = Vertices[EdgeB[e]];
            var dir = b - a;
            var len = Vec.Len(dir);
            var adj = new List<int>();
            if (EdgeFace0[e] >= 0) adj.Add(EdgeFace0[e]);
            if (EdgeFace1[e] >= 0 && EdgeFace1[e] != EdgeFace0[e]) adj.Add(EdgeFace1[e]);
            edges.Add(new EdgeInfo
            {
                Name = $"{featureId}:e{e}",
                Type = "line",
                A = a,
                B = b,
                Mid = (a + b) * 0.5,
                Length = len,
                Faces = adj,
                Dir = len > 0 ? dir * (1 / len) : new Vec3(0, 0, 1),
            });
        }

        return new MeshData
        {
            Positions = positions,
            Normals = normals,
            Indices = indices,
            VertexFace = vertexFace,
            EdgePositions = edgePos,
            EdgeIds = edgeIds,
            Vertices = vertices,
        };
    }

    public MassProperties MassProperties()
    {
        return new MassProperties
        {
            Solid = HasVolume,
            Volume = HasVolume ? Volume : 0,
            Area = TotalArea,
            Center = HasVolume ? Center : Vec3.Zero,
            Inertia = HasVolume ? (double[])Inertia.Clone() : new double[9],
            Principal = HasVolume ? ModelBuilder.EigenSym3(Inertia) : new PrincipalProps(),
        };
    }

    public byte[] ExportStl()
    {
        var nt = TriangleCount;
        var buf = new byte[84 + nt * 50];
        var header = Encoding.ASCII.GetBytes("3D binary STL");
        Array.Copy(header, 0, buf, 0, header.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(80), (uint)nt);
        var o = 84;
        for (var t = 0; t < nt; t++)
        {
            var a = Vertices[Triangles[t * 3]];
            var b = Vertices[Triangles[t * 3 + 1]];
            var c = Vertices[Triangles[t * 3 + 2]];
            var n = Vec.Cross(b - a, c - a);
            var l = Vec.Len(n);
            if (l == 0) l = 1;
            n = n * (1 / l);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), (float)n.X);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 4), (float)n.Y);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 8), (float)n.Z);
            o += 12;
            foreach (var p in new[] { a, b, c })
            {
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), (float)p.X);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 4), (float)p.Y);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o + 8), (float)p.Z);
                o += 12;
            }
            o += 2;
        }
        return buf;
    }

    // ---------- measurement ----------

    private readonly struct Hit
    {
        public readonly double D;
        public readonly Vec3 P1, P2;
        public Hit(double d, Vec3 p1, Vec3 p2) { D = d; P1 = p1; P2 = p2; }
    }

    private static Hit Best(Hit cur, double d, Vec3 p1, Vec3 p2) => d < cur.D ? new Hit(d, p1, p2) : cur;

    public MeasureResult Measure(MeasureTarget a, MeasureTarget b)
    {
        var h = Distance(a, b);
        return new MeasureResult { Distance = h.D, P1 = h.P1, P2 = h.P2 };
    }

    private Hit Distance(MeasureTarget a, MeasureTarget b)
    {
        if (a.Kind == "vertex" && b.Kind == "vertex")
            return new Hit(Vec.Dist(a.P, b.P), a.P, b.P);

        if (a.Kind == "vertex")
        {
            var h = PointTo(b, a.P);
            return new Hit(h.D, a.P, h.P2);
        }
        if (b.Kind == "vertex")
        {
            var h = PointTo(a, b.P);
            return new Hit(h.D, h.P2, b.P);
        }

        if (a.Kind == "edge" && b.Kind == "edge")
        {
            EdgeSegment(a.Index, out var a0, out var a1);
            EdgeSegment(b.Index, out var b0, out var b1);
            var (c1, c2, d) = SegmentSegment(a0, a1, b0, b1);
            return new Hit(d, c1, c2);
        }
        if (a.Kind == "face" && b.Kind == "face")
            return FaceFace(a.Index, b.Index);
        if (a.Kind == "edge" && b.Kind == "face")
            return EdgeFace(a.Index, b.Index, false);
        if (a.Kind == "face" && b.Kind == "edge")
            return EdgeFace(b.Index, a.Index, true);

        throw new FeatureError("Face not found");
    }

    /// <summary>Closest point of a vertex, edge or face; P2 is that closest point.</summary>
    private Hit PointTo(MeasureTarget t, Vec3 p)
    {
        if (t.Kind == "edge")
        {
            EdgeSegment(t.Index, out var a, out var b);
            var q = ClosestPointSegment(p, a, b);
            return new Hit(Vec.Dist(p, q), p, q);
        }
        if (t.Kind == "face")
        {
            FaceRange(t.Index, out var start, out var end);
            var best = new Hit(double.PositiveInfinity, p, p);
            for (var k = start; k < end; k++)
            {
                TriVerts(FaceTris[k], out var a, out var b, out var c);
                var q = ClosestPointTriangle(p, a, b, c);
                best = Best(best, Vec.Dist(p, q), p, q);
                if (best.D <= 0) break;
            }
            return best;
        }
        return new Hit(0, p, p);
    }

    private void EdgeSegment(int index, out Vec3 a, out Vec3 b)
    {
        if (index < 0 || index >= EdgeCount) throw new FeatureError("Edge not found");
        a = Vertices[EdgeA[index]];
        b = Vertices[EdgeB[index]];
    }

    private void FaceRange(int index, out int start, out int end)
    {
        if (index < 0 || index >= FaceCount) throw new FeatureError("Face not found");
        start = FaceTriOffset[index];
        end = FaceTriOffset[index + 1];
    }

    private void TriVerts(int t, out Vec3 a, out Vec3 b, out Vec3 c)
    {
        a = Vertices[Triangles[t * 3]];
        b = Vertices[Triangles[t * 3 + 1]];
        c = Vertices[Triangles[t * 3 + 2]];
    }

    private Hit EdgeFace(int edgeIndex, int faceIndex, bool swap)
    {
        EdgeSegment(edgeIndex, out var s0, out var s1);
        FaceRange(faceIndex, out var start, out var end);
        var best = new Hit(double.PositiveInfinity, s0, s0);
        for (var k = start; k < end; k++)
        {
            TriVerts(FaceTris[k], out var a, out var b, out var c);
            var h = SegmentTriangle(s0, s1, a, b, c);
            if (h.D < best.D) best = h;
            if (best.D <= 0) break;
        }
        return swap ? new Hit(best.D, best.P2, best.P1) : best;
    }

    private Hit FaceFace(int fa, int fb)
    {
        FaceRange(fa, out var sa, out var ea);
        FaceRange(fb, out var sb, out var eb);
        var na = ea - sa;
        var nb = eb - sb;
        var minA = new Vec3[na]; var maxA = new Vec3[na];
        var minB = new Vec3[nb]; var maxB = new Vec3[nb];
        for (var i = 0; i < na; i++)
        {
            TriVerts(FaceTris[sa + i], out var a, out var b, out var c);
            minA[i] = new Vec3(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)), Math.Min(a.Z, Math.Min(b.Z, c.Z)));
            maxA[i] = new Vec3(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)), Math.Max(a.Z, Math.Max(b.Z, c.Z)));
        }
        for (var j = 0; j < nb; j++)
        {
            TriVerts(FaceTris[sb + j], out var a, out var b, out var c);
            minB[j] = new Vec3(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)), Math.Min(a.Z, Math.Min(b.Z, c.Z)));
            maxB[j] = new Vec3(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)), Math.Max(a.Z, Math.Max(b.Z, c.Z)));
        }
        var best = new Hit(double.PositiveInfinity, Vec3.Zero, Vec3.Zero);
        for (var i = 0; i < na; i++)
        {
            TriVerts(FaceTris[sa + i], out var a0, out var a1, out var a2);
            for (var j = 0; j < nb; j++)
            {
                if (BoxDistanceSq(minA[i], maxA[i], minB[j], maxB[j]) >= best.D * best.D) continue;
                TriVerts(FaceTris[sb + j], out var b0, out var b1, out var b2);
                var h = TriangleTriangle(a0, a1, a2, b0, b1, b2);
                if (h.D < best.D) best = h;
                if (best.D <= 0) return best;
            }
        }
        return best;
    }

    private static double BoxDistanceSq(Vec3 aMin, Vec3 aMax, Vec3 bMin, Vec3 bMax)
    {
        var dx = Math.Max(0, Math.Max(aMin.X - bMax.X, bMin.X - aMax.X));
        var dy = Math.Max(0, Math.Max(aMin.Y - bMax.Y, bMin.Y - aMax.Y));
        var dz = Math.Max(0, Math.Max(aMin.Z - bMax.Z, bMin.Z - aMax.Z));
        return dx * dx + dy * dy + dz * dz;
    }

    private static Vec3 ClosestPointSegment(Vec3 p, Vec3 a, Vec3 b)
    {
        var ab = b - a;
        var l2 = Vec.Dot(ab, ab);
        if (l2 <= 1e-30) return a;
        var t = Math.Clamp(Vec.Dot(p - a, ab) / l2, 0.0, 1.0);
        return a + ab * t;
    }

    private static Vec3 ClosestPointTriangle(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        var d1 = Vec.Dot(ab, ap);
        var d2 = Vec.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        var d3 = Vec.Dot(ab, bp);
        var d4 = Vec.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            var v = d1 / (d1 - d3);
            return a + ab * v;
        }
        var cp = p - c;
        var d5 = Vec.Dot(ab, cp);
        var d6 = Vec.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            var w = d2 / (d2 - d6);
            return a + ac * w;
        }
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return b + (c - b) * w;
        }
        var denom = 1.0 / (va + vb + vc);
        var vv = vb * denom;
        var ww = vc * denom;
        return a + ab * vv + ac * ww;
    }

    private static (Vec3 C1, Vec3 C2, double D) SegmentSegment(Vec3 p1, Vec3 q1, Vec3 p2, Vec3 q2)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        var a = Vec.Dot(d1, d1);
        var e = Vec.Dot(d2, d2);
        var f = Vec.Dot(d2, r);
        double s, t;
        const double eps = 1e-30;
        if (a <= eps && e <= eps) { s = 0; t = 0; }
        else if (a <= eps) { s = 0; t = Math.Clamp(f / e, 0.0, 1.0); }
        else
        {
            var c = Vec.Dot(d1, r);
            if (e <= eps) { t = 0; s = Math.Clamp(-c / a, 0.0, 1.0); }
            else
            {
                var b = Vec.Dot(d1, d2);
                var denom = a * e - b * b;
                s = denom > eps ? Math.Clamp((b * f - c * e) / denom, 0.0, 1.0) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0.0, 1.0); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0.0, 1.0); }
            }
        }
        var c1 = p1 + d1 * s;
        var c2 = p2 + d2 * t;
        return (c1, c2, Vec.Dist(c1, c2));
    }

    private static bool SegmentIntersectsTriangle(Vec3 p, Vec3 q, Vec3 a, Vec3 b, Vec3 c, out Vec3 hit)
    {
        hit = default;
        var dir = q - p;
        var e1 = b - a;
        var e2 = c - a;
        var h = Vec.Cross(dir, e2);
        var det = Vec.Dot(e1, h);
        if (Math.Abs(det) < 1e-18) return false;
        var inv = 1.0 / det;
        var s = p - a;
        var u = Vec.Dot(s, h) * inv;
        if (u < -1e-12 || u > 1 + 1e-12) return false;
        var qq = Vec.Cross(s, e1);
        var v = Vec.Dot(dir, qq) * inv;
        if (v < -1e-12 || u + v > 1 + 1e-12) return false;
        var t = Vec.Dot(e2, qq) * inv;
        if (t < -1e-12 || t > 1 + 1e-12) return false;
        hit = p + dir * Math.Clamp(t, 0.0, 1.0);
        return true;
    }

    private static Hit SegmentTriangle(Vec3 p, Vec3 q, Vec3 a, Vec3 b, Vec3 c)
    {
        if (SegmentIntersectsTriangle(p, q, a, b, c, out var hit))
            return new Hit(0, hit, hit);
        var cc = ClosestPointTriangle(p, a, b, c);
        var best = new Hit(Vec.Dist(p, cc), p, cc);
        cc = ClosestPointTriangle(q, a, b, c);
        best = Best(best, Vec.Dist(q, cc), q, cc);
        foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
        {
            var (cu, cp, d) = SegmentSegment(p, q, u, v);
            best = Best(best, d, cu, cp);
        }
        return best;
    }

    private static Hit TriangleTriangle(Vec3 a0, Vec3 a1, Vec3 a2, Vec3 b0, Vec3 b1, Vec3 b2)
    {
        var best = new Hit(double.PositiveInfinity, a0, b0);
        foreach (var (p, q) in new[] { (a0, a1), (a1, a2), (a2, a0) })
        {
            var h = SegmentTriangle(p, q, b0, b1, b2);
            if (h.D < best.D) best = h;
            if (best.D <= 0) return best;
        }
        foreach (var (p, q) in new[] { (b0, b1), (b1, b2), (b2, b0) })
        {
            var h = SegmentTriangle(p, q, a0, a1, a2);
            if (h.D < best.D) best = new Hit(h.D, h.P2, h.P1);
            if (best.D <= 0) return best;
        }
        return best;
    }
}
