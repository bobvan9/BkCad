// Graphical PMI from STEP AP242: annotation curves and filled areas (via the XCAF
// GDT presentations OpenCascade extracts) plus standalone annotation text read
// from the STEP model itself.

using System.Text;
using BkCad.Core;
using BkCad.ThreeD.Model;
using OCC.Core.IFSelect;
using OCC.Core.STEPCAFControl;
using OCC.Core.STEPControl;
using OCC.Core.Standard;
using OCC.Core.StepGeom;
using OCC.Core.StepRepr;
using OCC.Core.StepVisual;
using OCC.Core.TDocStd;
using OCC.Core.XCAFApp;
using OCC.Core.XCAFDoc;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace BkCad.ThreeD.Kernel;

/// <summary>One text annotation anchored in model coordinates.</summary>
public sealed class PmiText
{
    public string Text { get; init; } = "";
    public Vec3 Position { get; init; }
    public Vec3 X { get; init; } = new(1, 0, 0);
    public Vec3 Y { get; init; } = new(0, 1, 0);
    /// <summary>"left", "center" or "right".</summary>
    public string Align { get; init; } = "left";
}

/// <summary>Graphical PMI geometry and text in the imported model's coordinates.</summary>
public sealed class PmiModel
{
    public static readonly PmiModel Empty = new();

    /// <summary>Line segments as endpoint pairs (x1, y1, z1, x2, y2, z2).</summary>
    public float[] Lines { get; init; } = Array.Empty<float>();
    /// <summary>Filled annotation triangles, three vertices per triangle.</summary>
    public float[] Tris { get; init; } = Array.Empty<float>();
    public IReadOnlyList<PmiText> Texts { get; init; } = Array.Empty<PmiText>();

    public bool IsEmpty => Lines.Length == 0 && Tris.Length == 0 && Texts.Count == 0;

    /// <summary>The PMI moved with its imported body: p -> R * (scale * p) + offset.</summary>
    public PmiModel Transformed(Quat rotation, Vec3 offset, double scale)
    {
        if (IsEmpty) return Empty;
        var r = PartTransform.IsIdentity(rotation) ? Quat.Identity : Vec.QNormalize(rotation);
        var s = double.IsFinite(scale) && scale > 0 ? scale : 1;
        if (PartTransform.IsIdentity(r) && offset.X == 0 && offset.Y == 0 && offset.Z == 0 && PartTransform.IsUnitScale(s))
            return this;
        Vec3 Map(Vec3 p) => Vec.Add(Vec.QRotate(r, p * s), offset);
        var lines = Lines;
        var movedLines = new float[lines.Length];
        for (var i = 0; i + 2 < lines.Length; i += 3)
        {
            var q = Map(new Vec3(lines[i], lines[i + 1], lines[i + 2]));
            movedLines[i] = (float)q.X;
            movedLines[i + 1] = (float)q.Y;
            movedLines[i + 2] = (float)q.Z;
        }
        var tris = Tris;
        var movedTris = new float[tris.Length];
        for (var i = 0; i + 2 < tris.Length; i += 3)
        {
            var q = Map(new Vec3(tris[i], tris[i + 1], tris[i + 2]));
            movedTris[i] = (float)q.X;
            movedTris[i + 1] = (float)q.Y;
            movedTris[i + 2] = (float)q.Z;
        }
        var texts = new List<PmiText>(Texts.Count);
        foreach (var t in Texts)
        {
            var x = Vec.QRotate(r, t.X);
            var y = Vec.QRotate(r, t.Y);
            texts.Add(new PmiText
            {
                Text = t.Text,
                Position = Map(t.Position),
                X = Vec.Len(x) > 1e-6 ? Vec.Normalize(x) : t.X,
                Y = Vec.Len(y) > 1e-6 ? Vec.Normalize(y) : t.Y,
                Align = t.Align,
            });
        }
        return new PmiModel { Lines = movedLines, Tris = movedTris, Texts = texts };
    }
}

public static class StepPmi
{
    private static readonly string[] Markers =
    {
        "ANNOTATION_TEXT_OCCURRENCE",
        "ANNOTATION_CURVE_OCCURRENCE",
        "TESSELLATED_ANNOTATION_OCCURRENCE",
        "ANNOTATION_SYMBOL_OCCURRENCE",
        "ANNOTATION_FILL_AREA_OCCURRENCE",
    };
    private static readonly int LongestMarker = Markers.Max(m => m.Length);
    private static readonly Mat4 Identity = IdentityMatrix();

    /// <summary>A cheap test before parsing: true when the STEP text has graphical annotation entities.</summary>
    public static bool MayContainPmi(string? stepText)
    {
        if (string.IsNullOrWhiteSpace(stepText)) return false;
        foreach (var marker in Markers)
            if (stepText.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The same marker test over a file on disk, without loading the whole file.</summary>
    public static bool MayContainPmiFile(string path, CancellationToken cancel = default)
    {
        const int chunk = 64 * 1024;
        var buf = new byte[chunk + LongestMarker - 1];
        var carry = 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, chunk, FileOptions.SequentialScan);
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var read = stream.Read(buf, carry, chunk);
            if (read <= 0) return false;
            var total = carry + read;
            foreach (var marker in Markers)
            {
                for (var i = 0; i + marker.Length <= total; i++)
                {
                    var first = buf[i];
                    if (first >= (byte)'a' && first <= (byte)'z') first -= 32;
                    if (first != marker[0]) continue;
                    var match = true;
                    for (var k = 1; k < marker.Length; k++)
                    {
                        var c = buf[i + k];
                        if (c >= (byte)'a' && c <= (byte)'z') c -= 32;
                        if (c != marker[k]) { match = false; break; }
                    }
                    if (match) return true;
                }
            }
            carry = Math.Min(LongestMarker - 1, total);
            Buffer.BlockCopy(buf, total - carry, buf, 0, carry);
        }
    }

    /// <summary>Reads graphical PMI from a STEP file path or STEP text.</summary>
    public static PmiModel Read(string? stepText, string? sourcePath = null, CancellationToken cancel = default)
    {
        if (stepText != null && string.IsNullOrWhiteSpace(stepText)) return PmiModel.Empty;
        if (string.IsNullOrWhiteSpace(sourcePath) && string.IsNullOrWhiteSpace(stepText)) return PmiModel.Empty;
        cancel.ThrowIfCancellationRequested();
        string? temp = null;
        var path = sourcePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            temp = Path.Combine(Path.GetTempPath(), $"bkcad-pmi-{Guid.NewGuid():N}.stp");
            File.WriteAllText(temp, stepText!, new UTF8Encoding(false));
            path = temp;
        }
        try
        {
            var app = XCAFApp_Application.GetApplication();
            var doc = new TDocStd_Document("MDTV-XCAF");
            app.InitDocument(doc);
            var reader = new STEPCAFControl_Reader();
            reader.SetGDTMode(true);
            reader.SetViewMode(true);
            var status = reader.ReadFile(path!);
            cancel.ThrowIfCancellationRequested();
            if (status != IFSelect_ReturnStatus.IFSelect_RetDone) return PmiModel.Empty;
            try
            {
                if (!reader.Transfer(doc)) return PmiModel.Empty;
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            cancel.ThrowIfCancellationRequested();
            return FromDocument(doc, reader.Reader(), cancel);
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

    /// <summary>Extracts PMI from a document already transferred by a GDT-enabled XCAF reader.</summary>
    internal static PmiModel FromDocument(TDocStd_Document doc, STEPControl_Reader reader, CancellationToken cancel = default)
    {
        var lines = new List<float>();
        var tris = new List<float>();
        ExtractGeometry(doc, lines, tris, cancel);
        var texts = ExtractTexts(reader, cancel);
        if (lines.Count == 0 && tris.Count == 0 && texts.Count == 0) return PmiModel.Empty;
        return new PmiModel { Lines = lines.ToArray(), Tris = tris.ToArray(), Texts = texts };
    }

    private static void ExtractGeometry(TDocStd_Document doc, List<float> lines, List<float> tris, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        XCAFDoc_DimTolTool? tool = null;
        try { tool = XCAFDoc_DocumentTool.DimTolTool(doc.Main()); }
        catch (Exception err) when (err is not OutOfMemoryException) { Diagnostics.Report("3D: PMI tool could not be read", err); }
        if (tool == null) return;
        var map = new NCollection_IndexedDataMap_TDF_Label_TopoDS_Shape();
        try { tool.GetGDTPresentations(map); }
        catch (Exception err) when (err is not OutOfMemoryException) { Diagnostics.Report("3D: PMI presentations could not be listed", err); return; }
        var count = map.Extent();
        if (count <= 0) return;
        var shapes = new List<Sh>(count);
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        var anyBox = false;
        for (var i = 1; i <= count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            Sh shape;
            try { shape = map.FindFromIndex(i); }
            catch (Exception err) when (err is not OutOfMemoryException) { continue; }
            if (shape == null || shape.IsNull()) continue;
            shapes.Add(shape);
            var box = Occ.Bbox(shape, cancel);
            if (box is not { } b) continue;
            anyBox = true;
            minX = Math.Min(minX, b.Min.X); minY = Math.Min(minY, b.Min.Y); minZ = Math.Min(minZ, b.Min.Z);
            maxX = Math.Max(maxX, b.Max.X); maxY = Math.Max(maxY, b.Max.Y); maxZ = Math.Max(maxZ, b.Max.Z);
        }
        if (shapes.Count == 0) return;
        var diag = anyBox ? Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY) + (maxZ - minZ) * (maxZ - minZ)) : 100;
        if (!double.IsFinite(diag) || diag <= 0) diag = 100;
        var tolerance = Math.Max(diag * 2e-4, 1e-4);
        const double angular = 0.25;
        foreach (var shape in shapes)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var edges = Occ.MeshEdgesOf(shape, tolerance, angular, cancel);
                if (edges.Lines.Length > 0) lines.AddRange(edges.Lines);
                if (Occ.SubShapes(shape, TopoKind.face).Count == 0) continue;
                var mesh = Occ.MeshShape(shape, tolerance, angular, true, cancel);
                var pos = mesh.Positions;
                var index = mesh.Indices;
                for (var t = 0; t + 2 < index.Length; t += 3)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var vi = (int)index[t + k] * 3;
                        if (vi < 0 || vi + 2 >= pos.Length) continue;
                        tris.Add(pos[vi]);
                        tris.Add(pos[vi + 1]);
                        tris.Add(pos[vi + 2]);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                Diagnostics.Report("3D: a PMI presentation shape could not be meshed", err);
            }
        }
    }

    private static List<PmiText> ExtractTexts(STEPControl_Reader reader, CancellationToken cancel)
    {
        var result = new List<PmiText>();
        cancel.ThrowIfCancellationRequested();
        OCC.Core.Interface.Interface_InterfaceModel? model;
        try { model = reader.Model(); }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: PMI text model could not be read", err);
            return result;
        }
        if (model == null) return result;
        int entityCount;
        try { entityCount = model.NbEntities(); }
        catch (Exception err) when (err is not OutOfMemoryException) { return result; }
        for (var i = 1; i <= entityCount; i++)
        {
            cancel.ThrowIfCancellationRequested();
            Standard_Transient? raw;
            string type;
            try
            {
                raw = model.Value(i);
                if (raw == null) continue;
                type = (model.TypeName(raw) ?? "").ToUpperInvariant();
            }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                continue;
            }
            if (type != "ANNOTATION_TEXT_OCCURRENCE") continue;
            try
            {
                var occurrence = StepVisual_AnnotationTextOccurrence.DownCast(raw);
                if (occurrence == null) continue;
                var item = AnnotationItem(occurrence);
                if (item == null) continue;
                EmitTextItem(item, Identity, result, 0);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                Diagnostics.Report("3D: a PMI annotation text could not be read", err);
            }
        }
        return result;
    }

    private static Standard_Transient? AnnotationItem(StepVisual_StyledItem occurrence)
    {
        try
        {
            var target = occurrence.ItemAP242();
            if (target != null && !target.IsNull() && target.Value() is { } raw) return raw;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
        }
        try { return occurrence.Item(); }
        catch (Exception err) when (err is not OutOfMemoryException) { return null; }
    }

    private static void EmitTextItem(Standard_Transient item, Mat4 parent, List<PmiText> output, int depth)
    {
        if (depth > 16) return;
        var literal = StepVisual_TextLiteral.DownCast(item);
        if (literal != null)
        {
            EmitLiteral(literal, parent, output);
            return;
        }
        var composite = StepVisual_CompositeText.DownCast(item);
        if (composite != null)
        {
            var count = composite.NbCollectedText();
            for (var i = 1; i <= count; i++)
            {
                Standard_Transient? child = null;
                try
                {
                    var select = composite.CollectedTextValue(i);
                    if (select != null && !select.IsNull()) child = select.Value();
                }
                catch (Exception err) when (err is not OutOfMemoryException) { continue; }
                if (child == null) continue;
                EmitTextItem(child, parent, output, depth + 1);
            }
            return;
        }
        var mapped = StepRepr_MappedItem.DownCast(item);
        if (mapped == null) return;
        try
        {
            var source = mapped.MappingSource();
            if (source == null) return;
            var representation = source.MappedRepresentation();
            if (representation == null) return;
            var origin = source.MappingOrigin() is { } originItem ? PlacementMatrix(originItem) : Identity;
            var target = mapped.MappingTarget() is { } targetItem ? PlacementMatrix(targetItem) : Identity;
            var inverse = Vec.Invert4(origin);
            if (inverse == null) return;
            var map = Vec.Mul4(target, inverse);
            var combined = Vec.Mul4(parent, map);
            var count = representation.NbItems();
            for (var i = 1; i <= count; i++)
            {
                var child = representation.ItemsValue(i);
                if (child != null) EmitTextItem(child, combined, output, depth + 1);
            }
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: a mapped PMI text could not be read", err);
        }
    }

    private static void EmitLiteral(StepVisual_TextLiteral literal, Mat4 parent, List<PmiText> output)
    {
        string text;
        try { text = literal.Literal()?.ToCString() ?? ""; }
        catch (Exception err) when (err is not OutOfMemoryException) { return; }
        text = text.Replace("\0", "").TrimEnd();
        if (text.Length == 0) return;
        Mat4 local;
        try { local = PlacementMatrix(literal.Placement()); }
        catch (Exception err) when (err is not OutOfMemoryException) { local = Identity; }
        var m = Vec.Mul4(parent, local);
        var position = Vec.TransformPoint(m, Vec3.Zero);
        var x = Vec.Normalize(Vec.TransformDir(m, new Vec3(1, 0, 0)));
        var y = Vec.Normalize(Vec.TransformDir(m, new Vec3(0, 1, 0)));
        if (Vec.Len(x) < 0.5) x = new Vec3(1, 0, 0);
        if (Vec.Len(y) < 0.5) y = new Vec3(0, 1, 0);
        var align = "left";
        try
        {
            var a = (literal.Alignment()?.ToCString() ?? "").Trim().ToLowerInvariant();
            if (a is "left" or "center" or "right") align = a;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
        }
        output.Add(new PmiText { Text = text, Position = position, X = x, Y = y, Align = align });
    }

    private static Mat4 PlacementMatrix(StepGeom_Axis2Placement? placement)
    {
        if (placement == null || placement.IsNull()) return Identity;
        var raw = placement.Value();
        return raw == null ? Identity : PlacementMatrix(raw);
    }

    private static Mat4 PlacementMatrix(Standard_Transient item)
    {
        try
        {
            if (StepGeom_Axis2Placement3d.DownCast(item) is { } p3)
            {
                var origin = ReadPoint(p3.Location());
                var z = p3.HasAxis() ? ReadDirection(p3.Axis()) : Vec3.Zero;
                if (Vec.Len(z) < 0.5) z = new Vec3(0, 0, 1);
                var refX = p3.HasRefDirection() ? ReadDirection(p3.RefDirection()) : Vec3.Zero;
                if (Vec.Len(refX) < 0.5) refX = new Vec3(1, 0, 0);
                var frame = Vec.FrameFrom(origin, refX, z);
                return FrameMatrix(frame.O, frame.X, frame.Y, frame.N);
            }
            if (StepGeom_Axis2Placement2d.DownCast(item) is { } p2)
            {
                var origin = ReadPoint(p2.Location());
                var refX = p2.HasRefDirection() ? ReadDirection(p2.RefDirection()) : Vec3.Zero;
                if (Vec.Len(refX) < 0.5) refX = new Vec3(1, 0, 0);
                var frame = Vec.FrameFrom(origin, refX, new Vec3(0, 0, 1));
                return FrameMatrix(frame.O, frame.X, frame.Y, frame.N);
            }
            if (StepGeom_Axis1Placement.DownCast(item) is { } a1)
            {
                var origin = ReadPoint(a1.Location());
                var z = a1.HasAxis() ? ReadDirection(a1.Axis()) : new Vec3(0, 0, 1);
                if (Vec.Len(z) < 0.5) z = new Vec3(0, 0, 1);
                var frame = Vec.FrameFrom(origin, Vec.Perpendicular(z), z);
                return FrameMatrix(frame.O, frame.X, frame.Y, frame.N);
            }
            if (StepGeom_CartesianTransformationOperator3d.DownCast(item) is { } op3)
                return OperatorMatrix(op3, op3.HasAxis3() ? op3.Axis3() : null);
            if (StepGeom_CartesianTransformationOperator2d.DownCast(item) is { } op2)
                return OperatorMatrix(op2, null);
            if (StepGeom_CartesianTransformationOperator.DownCast(item) is { } op)
                return OperatorMatrix(op, null);
            if (StepGeom_CartesianPoint.DownCast(item) is { } point)
            {
                var origin = ReadPoint(point);
                return TranslationMatrix(origin);
            }
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: a PMI placement could not be read", err);
        }
        return Identity;
    }

    private static Mat4 OperatorMatrix(StepGeom_CartesianTransformationOperator op, StepGeom_Direction? axis3)
    {
        var origin = ReadPoint(op.LocalOrigin());
        var x = op.HasAxis1() ? ReadDirection(op.Axis1()) : Vec3.Zero;
        var y = op.HasAxis2() ? ReadDirection(op.Axis2()) : Vec3.Zero;
        var z = axis3 != null ? ReadDirection(axis3) : Vec3.Zero;
        if (Vec.Len(x) < 0.5 && Vec.Len(y) > 0.5 && Vec.Len(z) > 0.5) x = Vec.Normalize(Vec.Cross(y, z));
        if (Vec.Len(y) < 0.5 && Vec.Len(z) > 0.5 && Vec.Len(x) > 0.5) y = Vec.Normalize(Vec.Cross(z, x));
        if (Vec.Len(z) < 0.5 && Vec.Len(x) > 0.5 && Vec.Len(y) > 0.5) z = Vec.Normalize(Vec.Cross(x, y));
        if (Vec.Len(x) < 0.5) x = new Vec3(1, 0, 0);
        if (Vec.Len(y) < 0.5) y = new Vec3(0, 1, 0);
        if (Vec.Len(z) < 0.5) z = new Vec3(0, 0, 1);
        var scale = op.HasScale() && double.IsFinite(op.Scale()) && op.Scale() > 0 ? op.Scale() : 1;
        return FrameMatrix(origin, x * scale, y * scale, z * scale);
    }

    private static Vec3 ReadPoint(StepGeom_CartesianPoint? point)
    {
        if (point == null) return Vec3.Zero;
        try
        {
            var c = point.Coordinates();
            if (c == null || c.Length == 0) return Vec3.Zero;
            if (c.Length == 1) return new Vec3(c[0], 0, 0);
            return new Vec3(c[0], c[1], c.Length > 2 ? c[2] : 0);
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            return Vec3.Zero;
        }
    }

    private static Vec3 ReadDirection(StepGeom_Direction? direction)
    {
        if (direction == null) return Vec3.Zero;
        try
        {
            var c = direction.DirectionRatios();
            if (c == null || c.Length == 0) return Vec3.Zero;
            if (c.Length == 1) return Vec.Normalize(new Vec3(c[0], 0, 0));
            var v = new Vec3(c[0], c[1], c.Length > 2 ? c[2] : 0);
            return Vec.Len(v) < 1e-9 ? Vec3.Zero : Vec.Normalize(v);
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            return Vec3.Zero;
        }
    }

    private static Mat4 IdentityMatrix()
    {
        var m = new Mat4();
        m[0] = m[5] = m[10] = m[15] = 1;
        return m;
    }

    private static Mat4 TranslationMatrix(Vec3 origin)
    {
        var m = IdentityMatrix();
        m[12] = origin.X;
        m[13] = origin.Y;
        m[14] = origin.Z;
        return m;
    }

    private static Mat4 FrameMatrix(Vec3 origin, Vec3 x, Vec3 y, Vec3 z)
    {
        var m = new Mat4();
        m[0] = x.X; m[1] = x.Y; m[2] = x.Z; m[3] = 0;
        m[4] = y.X; m[5] = y.Y; m[6] = y.Z; m[7] = 0;
        m[8] = z.X; m[9] = z.Y; m[10] = z.Z; m[11] = 0;
        m[12] = origin.X; m[13] = origin.Y; m[14] = origin.Z; m[15] = 1;
        return m;
    }
}
