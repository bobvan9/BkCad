// Which triangles a pick region can see, answered before transforming a single vertex.
//
// The pick passes draw a 13×13 pixel box, yet they still walk every triangle of the body: the reject
// inside RasterTri happens after the world and view transforms, so a hover costs the same order of
// work as a frame and grows with the model — measured at 30 ms for 640k triangles, on either backend,
// which is more than a whole GPU frame costs. This tree answers "which triangles can put a fragment
// inside this slice of view", which is the question the rasteriser was about to ask anyway.
//
// A world-space bounding-volume hierarchy over the triangle boxes, built once per model because it
// does not depend on where the camera is. The region is queried as four side planes rather than as a
// box on purpose: a pick ray runs diagonally through the scene, and the axis-aligned box around that
// corridor contains most of the scene, which is what a uniform grid over boxes ran into.
//
// Conservative by construction. A node is skipped only when one of the planes leaves its box wholly
// outside, so every triangle that could cover a pixel of the region is reported, and the rasteriser
// then does with them exactly what it did before. A triangle lives in one leaf, so it is reported
// once, and the report is sorted into triangle order, so a pass feeds RasterTri the sequence the
// index buffer would have handed it. That ordering is not cosmetic: the cap pass XORs a stencil bit
// per fragment and the depth test breaks ties by arrival order.
//
// Building costs a few tens of milliseconds on a large body and lands on that body's first pick,
// since positions do not change after an import; SetModel handing over another mesh drops it. When
// the region is broad enough that the report would be most of the body, the tree says so and the pass
// walks the index buffer as it always has.

using System.Numerics;
using BkCad.ThreeD.Kernel;

namespace BkCad.ThreeD.Render;

internal sealed class TriTree
{
    /// <summary>Triangles per leaf: small enough that a pick reads few extras, large enough that the
    /// tree stays shallow and cheap to build.</summary>
    private const int OrderedLeafTris = 64;
    private bool _ordered;
    private const int LeafTris = 8;
    /// <summary>Below this many triangles the walk is cheaper than any tree.</summary>
    private const int MinTris = 2048;
    private const int MaxDepth = 24;

    private int[] _tri = Array.Empty<int>();
    private float[] _cen = Array.Empty<float>();
    private double[] _lo = Array.Empty<double>();
    private double[] _hi = Array.Empty<double>();
    private int[] _left = Array.Empty<int>();
    private int[] _count = Array.Empty<int>();
    private int[] _out = Array.Empty<int>();
    private int _nodes;
    private int _root = -1;
    private int _tris;
    private MeshData? _skipped;

    /// <summary>Triangles the last query reported, zero when it declined to answer. The test that
    /// proves the tree is used, not just available, reads this.</summary>
    internal int LastCandidates { get; private set; }

    /// <summary>Whether the tree already holds this mesh's triangles.</summary>
    public bool Ready(MeshData m) => _root >= 0 && ReferenceEquals(_mesh, m);

    private MeshData? _mesh;

    public void Build(MeshData m)
    {
        // A mesh this tree declined stays declined, so a pick on it does not retry the build, and the
        // reference is dropped as soon as another mesh arrives: it pins the arrays it read.
        if (ReferenceEquals(_skipped, m)) return;
        _skipped = null;
        _root = -1;
        _mesh = null;
        var P = m.Positions;
        var I = m.Indices;
        var n = I.Length / 3;
        if (n < MinTris || P.Length < 9 || I.Length < 3) { _skipped = m; return; }

        _tris = n;
        // CAD triangles arrive grouped by face; contiguous ranges avoid a blocking median sort on first pick.
        _ordered = n >= 100_000;
        if (!_ordered && _tri.Length < n) _tri = new int[n];
        if (!_ordered && _cen.Length < n * 3) _cen = new float[n * 3];
        for (var t = 0; !_ordered && t < n; t++)
        {
            _tri[t] = t;
            var k = t * 3;
            var o0 = (int)I[k] * 3;
            var o1 = (int)I[k + 1] * 3;
            var o2 = (int)I[k + 2] * 3;
            var c = t * 3;
            _cen[c] = (P[o0] + P[o1] + P[o2]) * 0.33333333f;
            _cen[c + 1] = (P[o0 + 1] + P[o1 + 1] + P[o2 + 1]) * 0.33333333f;
            _cen[c + 2] = (P[o0 + 2] + P[o1 + 2] + P[o2 + 2]) * 0.33333333f;
        }
        if (_out.Length < 4096) _out = new int[4096];

        var leafSize = _ordered ? OrderedLeafTris : LeafTris;
        var cap = Math.Max(16, 2 * (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)((n + leafSize - 1) / leafSize)));
        if (_lo.Length < cap * 3)
        {
            _lo = new double[cap * 3];
            _hi = new double[cap * 3];
            _left = new int[cap];
            _count = new int[cap];
        }
        _nodes = 0;
        _root = BuildNode(I, P, 0, n, 0);
        _cen = Array.Empty<float>();
        _mesh = m;
    }

    private int BuildNode(uint[] I, float[] P, int l, int r, int depth)
    {
        var idx = NewNode();
        if (r - l <= (_ordered ? OrderedLeafTris : LeafTris) || depth >= MaxDepth)
        {
            Box(I, P, l, r, idx);
            _left[idx] = l;
            _count[idx] = -(r - l) - 1; // negative marks a leaf, and keeps a zero-length one readable
            return idx;
        }
        var m = (l + r) / 2;
        if (!_ordered) NthElement(l, r, m, WidestAxis(l, r));
        var a = BuildNode(I, P, l, m, depth + 1);
        var b = BuildNode(I, P, m, r, depth + 1);
        var o = idx * 3;
        var p = a * 3;
        var q = b * 3;
        for (var i = 0; i < 3; i++)
        {
            _lo[o + i] = Math.Min(_lo[p + i], _lo[q + i]);
            _hi[o + i] = Math.Max(_hi[p + i], _hi[q + i]);
        }
        _left[idx] = a;
        _count[idx] = b; // non-negative marks an internal node, holding its right child
        return idx;
    }

    private int NewNode()
    {
        if (_nodes == _left.Length)
        {
            var cap = _left.Length * 2;
            var lo = new double[cap * 3];
            var hi = new double[cap * 3];
            var left = new int[cap];
            var count = new int[cap];
            Array.Copy(_lo, lo, _nodes * 3);
            Array.Copy(_hi, hi, _nodes * 3);
            Array.Copy(_left, left, _nodes);
            Array.Copy(_count, count, _nodes);
            _lo = lo; _hi = hi; _left = left; _count = count;
        }
        return _nodes++;
    }

    /// <summary>The axis the centroids spread furthest along, which is where a split removes most
    /// overlap between the halves.</summary>
    private int WidestAxis(int l, int r)
    {
        var a0 = float.MaxValue; var a1 = float.MinValue;
        var b0 = float.MaxValue; var b1 = float.MinValue;
        var c0 = float.MaxValue; var c1 = float.MinValue;
        for (var t = l; t < r; t++)
        {
            var o = t * 3;
            var x = _cen[o]; var y = _cen[o + 1]; var z = _cen[o + 2];
            if (x < a0) a0 = x; if (x > a1) a1 = x;
            if (y < b0) b0 = y; if (y > b1) b1 = y;
            if (z < c0) c0 = z; if (z > c1) c1 = z;
        }
        var ax = a1 - a0; var ay = b1 - b0; var az = c1 - c0;
        return ax >= ay && ax >= az ? 0 : ay >= az ? 1 : 2;
    }

    /// <summary>Partitions [l,r) so the k-th centroid lands where it would be sorted, which is all a
    /// median split needs. Three-way so a run of identical centroids, which a flat face has by the
    /// thousand, cannot stall it.</summary>
    private void NthElement(int l, int r, int k, int axis)
    {
        while (r - l > 2)
        {
            var mid = (l + r) / 2;
            var pivot = Math.Max(Math.Min(_cen[l * 3 + axis], _cen[(r - 1) * 3 + axis]),
                Math.Min(Math.Max(_cen[l * 3 + axis], _cen[(r - 1) * 3 + axis]), _cen[mid * 3 + axis]));
            var i = l; var same = l; var j = r - 1;
            while (i <= j)
            {
                var v = _cen[i * 3 + axis];
                if (v < pivot) { Swap(i, same); same++; i++; }
                else if (v > pivot) { Swap(i, j); j--; }
                else i++;
            }
            if (k < same) r = same;
            else if (k > j) l = j + 1;
            else return;
        }
    }

    private void Swap(int a, int b)
    {
        if (a == b) return;
        var t = _tri[a]; _tri[a] = _tri[b]; _tri[b] = t;
        var x = a * 3; var y = b * 3;
        for (var i = 0; i < 3; i++)
        {
            var c = _cen[x + i]; _cen[x + i] = _cen[y + i]; _cen[y + i] = c;
        }
    }

    private void Box(uint[] I, float[] P, int l, int r, int idx)
    {
        var o = idx * 3;
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (var t = l; t < r; t++)
        {
            var k = (_ordered ? t : _tri[t]) * 3;
            for (var v = 0; v < 3; v++)
            {
                var p = (int)I[k + v] * 3;
                var point = new Vector3(P[p], P[p + 1], P[p + 2]);
                lo = Vector3.Min(lo, point);
                hi = Vector3.Max(hi, point);
            }
        }
        _lo[o] = lo.X; _lo[o + 1] = lo.Y; _lo[o + 2] = lo.Z;
        _hi[o] = hi.X; _hi[o + 1] = hi.Y; _hi[o + 2] = hi.Z;
    }

    /// <summary>The triangles that can cover a pixel inside the region these four planes bound, in
    /// triangle order, or false when the region is broad enough that walking is cheaper. A plane is
    /// inward-facing as dot(n, p) + d >= 0, and an empty plane set reports nothing to reject.</summary>
    public bool Query(double[] pl, int planes, out ArraySegment<int> tris)
    {
        tris = default;
        LastCandidates = 0;
        if (_root < 0) return false;
        var n = 0;
        Visit(_root, pl, planes, ref n);
        if (n > _tris / 4) return false;
        if (!_ordered && n > 1) Array.Sort(_out, 0, n);
        LastCandidates = n;
        tris = new ArraySegment<int>(_out, 0, n);
        return true;
    }

    private void Visit(int idx, double[] pl, int planes, ref int n)
    {
        var o = idx * 3;
        var x0 = _lo[o]; var y0 = _lo[o + 1]; var z0 = _lo[o + 2];
        var x1 = _hi[o]; var y1 = _hi[o + 1]; var z1 = _hi[o + 2];
        for (var i = 0; i < planes; i++)
        {
            var p = i * 4;
            var nx = pl[p]; var ny = pl[p + 1]; var nz = pl[p + 2];
            // The corner furthest along the normal is the last one the plane could still reach.
            if (nx * (nx > 0 ? x1 : x0) + ny * (ny > 0 ? y1 : y0) + nz * (nz > 0 ? z1 : z0) + pl[p + 3] < 0) return;
        }
        var c = _count[idx];
        if (c < 0)
        {
            c = -c - 1;
            if (n + c > _out.Length)
            {
                var b = new int[Math.Max((n + c) * 2, 4096)];
                Array.Copy(_out, b, n);
                _out = b;
            }
            var at = _left[idx];
            for (var i = 0; i < c; i++) _out[n++] = _ordered ? at + i : _tri[at + i];
            return;
        }
        Visit(_left[idx], pl, planes, ref n);
        Visit(c, pl, planes, ref n);
    }
}
