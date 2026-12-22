// DXF/DWG interchange through ACadSharp (MIT), the package chosen in place of
// the reference's own io/dxf and io/dwg stacks.
//
// The mapping keeps what both models share: layers, linetypes, text styles,
// blocks, the entity geometry, color/linetype/lineweight/ltscale and block
// references. Values the other model has no slot for take their defaults:
// hatch loops become plain boundary polylines (bulged segments are sampled),
// and annotation rotation survives only for single-line text.

using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using BkCad.Core;
using GeomSpline = BkCad.Geometry.Spline;
using Block = BkCad.Core.Block;
using CadColor = ACadSharp.Color;
using CadDimension = ACadSharp.Entities.Dimension;
using CadEntity = ACadSharp.Entities.Entity;
using CadHatchPattern = ACadSharp.Entities.HatchPattern;
using CadLayer = ACadSharp.Tables.Layer;
using CadBlockRecord = ACadSharp.Tables.BlockRecord;
using CadLine = ACadSharp.Entities.Line;
using CadLinetype = ACadSharp.Tables.LineType;
using CadText = ACadSharp.Entities.TextEntity;
using CadTextStyle = ACadSharp.Tables.TextStyle;
using CoreEntity = BkCad.Core.Entity;
using CoreText = BkCad.Core.TextEntity;
using LineEntity = BkCad.Core.LineEntity;
using Linetype = BkCad.Core.Linetype;
using TextStyle = BkCad.Core.TextStyle;

namespace BkCad.Io;

public static class Dxf
{
    // Reading ------------------------------------------------------------

    public static Drawing ImportFile(string path, ImportReport? report = null)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".dwg" && Dwg12.TryImportFile(path, out var drawing, report))
            return drawing!;
        CadDocument doc;
        lock (AcadSharpLegacyMaps.Gate)
        {
            using var reader = extension switch
            {
                ".dwg" => new DwgReader(path, null),
                ".dxf" => new DxfReader(path, null),
                _ => CadReaderFactory.CreateReader(path),
            };
            if (extension == ".dxf") AcadSharpLegacyMaps.Patch();
            try
            {
                doc = reader.Read() ?? throw new InvalidDataException("The file could not be read.");
            }
            finally
            {
                if (extension == ".dxf") AcadSharpLegacyMaps.Restore();
            }
        }
        return Import(doc, report, Path.GetDirectoryName(Path.GetFullPath(path)));
    }

    public static Drawing Import(CadDocument doc, ImportReport? report = null, string? drawingDirectory = null)
    {
        var d = new Drawing();
        d.Transaction("DXF import", () =>
        {
            foreach (var lt in doc.LineTypes)
            {
                if (lt.Name is "ByLayer" or "ByBlock") continue;
                var pattern = new List<double>();
                foreach (var seg in lt.Segments) pattern.Add(seg.Length);
                d.SetTable(TableKind.Linetypes, lt.Name, new Linetype
                {
                    Name = lt.Name,
                    Description = lt.Description ?? "",
                    Pattern = pattern.ToArray(),
                });
            }
            foreach (var ts in doc.TextStyles)
            {
                var font = (ts.Filename ?? "").Contains("mono", StringComparison.OrdinalIgnoreCase) ||
                           (ts.Filename ?? "").Contains("consol", StringComparison.OrdinalIgnoreCase)
                    ? "mono"
                    : "sans";
                d.SetTable(TableKind.TextStyles, ts.Name, new TextStyle
                {
                    Name = ts.Name,
                    Font = font,
                    Height = ts.Height,
                    WidthFactor = ts.Width != 0 ? ts.Width : 1,
                    Oblique = ts.ObliqueAngle,
                });
            }
            foreach (var ds in doc.DimensionStyles)
            {
                d.SetTable(TableKind.DimStyles, ds.Name, new DimStyle
                {
                    Name = ds.Name,
                    TextHeight = ds.TextHeight > 0 ? ds.TextHeight : 2.5,
                    ArrowSize = ds.ArrowSize,
                    Scale = ds.ScaleFactor != 0 ? ds.ScaleFactor : 1,
                    Precision = Math.Max(0, (int)ds.DecimalPlaces),
                });
            }
            foreach (var layer in doc.Layers)
            {
                var l = BkCad.Core.Layer.Default(layer.Name);
                ReadColor(layer.Color, out var color, out var trueColor);
                l.Color = color;
                l.TrueColor = trueColor;
                l.Linetype = layer.LineType?.Name ?? "Continuous";
                l.Lineweight = (int)layer.LineWeight;
                l.On = layer.IsOn;
                l.Frozen = layer.Flags.HasFlag(LayerFlags.Frozen);
                l.Locked = layer.Flags.HasFlag(LayerFlags.Locked);
                l.Plot = layer.PlotFlag;
                d.SetTable(TableKind.Layers, l.Name, l);
            }

            foreach (var record in doc.BlockRecords)
            {
                // Layout blocks hold model/paper space itself; anonymous blocks
                // (tables *T0, dynamic *U, ...) are what inserts point at.
                if (record.Layout != null)
                {
                    // Layouts always carry a viewport framing model space; only
                    // actual drawing content in paper space is worth reporting.
                    if (record.Layout.IsPaperSpace)
                    {
                        var count = record.Entities.Count(e => e is not Viewport);
                        if (count > 0) report?.AddSkipped("Paper space objects", count);
                    }
                    continue;
                }
                var block = new Block { Name = record.Name };
                if (record.BlockEntity is { } be)
                {
                    block.Bx = be.BasePoint.X;
                    block.By = be.BasePoint.Y;
                }
                foreach (var e in record.Entities) ImportInto(e, block.Entities, report);
                d.SetBlock(block.Name, block);
            }

            foreach (var e in doc.Entities)
                foreach (var ent in ImportEntities(e, report))
                    d.Add(ent);
        });
        d.ClearHistory();
        d.MarkSaved();
        if (report != null)
            ImportFonts.ReportMissingFonts(report, d, drawingDirectory,
                doc.TextStyles.Select(ts => (ts.Name, (string?)ts.Filename, (string?)ts.BigFontFilename)));
        return d;
    }

    private static void ImportInto(CadEntity e, List<CoreEntity> target, ImportReport? report)
    {
        foreach (var ent in ImportEntities(e, report)) target.Add(ent);
    }

    private static IEnumerable<CoreEntity> ImportEntities(CadEntity e, ImportReport? report)
    {
        if (ImportEntity(e, report) is { } ent) yield return ent;
        if (e is not Insert ins) yield break;
        // Attribute values belong to the insert and are drawn at their own
        // positions; keep them as text so title-block values are not lost.
        foreach (var attribute in ins.Attributes)
        {
            var text = ImportText(attribute);
            ApplyCommon(attribute, text);
            yield return text;
        }
    }

    private static CoreEntity? ImportEntity(CadEntity e, ImportReport? report)
    {
        // Attribute definitions are templates inside block records, not geometry.
        if (e is AttributeDefinition) return null;
        CoreEntity? ent = null;
        switch (e)
        {
            case CadLine l:
                ent = new LineEntity { X1 = l.StartPoint.X, Y1 = l.StartPoint.Y, X2 = l.EndPoint.X, Y2 = l.EndPoint.Y };
                break;
            case Ray r:
                ent = new RayEntity { X = r.StartPoint.X, Y = r.StartPoint.Y, Dx = r.Direction.X, Dy = r.Direction.Y };
                break;
            case XLine x:
                ent = new XLineEntity { X = x.FirstPoint.X, Y = x.FirstPoint.Y, Dx = x.Direction.X, Dy = x.Direction.Y };
                break;
            case Arc a:
                ent = new ArcEntity
                {
                    Cx = a.Center.X, Cy = a.Center.Y, R = a.Radius,
                    Start = a.StartAngle, End = a.EndAngle,
                };
                break;
            case Circle c:
                ent = new CircleEntity { Cx = c.Center.X, Cy = c.Center.Y, R = c.Radius };
                break;
            case Ellipse el:
                ent = new EllipseEntity
                {
                    Cx = el.Center.X, Cy = el.Center.Y,
                    Mx = el.MajorAxisEndPoint.X, My = el.MajorAxisEndPoint.Y,
                    Ratio = el.RadiusRatio,
                    Start = el.StartParameter, End = el.EndParameter,
                };
                break;
            case LwPolyline pl:
                var poly = new PolylineEntity { Closed = pl.IsClosed, Width = pl.ConstantWidth };
                foreach (var v in pl.Vertices)
                {
                    poly.Pts.Add(v.Location.X);
                    poly.Pts.Add(v.Location.Y);
                    poly.Pts.Add(v.Bulge);
                }
                ent = poly;
                break;
            case Polyline2D pl2:
                var poly2 = new PolylineEntity
                {
                    Closed = pl2.IsClosed,
                    Width = pl2.StartWidth != 0 ? pl2.StartWidth : pl2.EndWidth,
                };
                foreach (var v in pl2.Vertices)
                {
                    poly2.Pts.Add(v.Location.X);
                    poly2.Pts.Add(v.Location.Y);
                    poly2.Pts.Add(v.Bulge);
                }
                ent = poly2;
                break;
            case Spline sp:
                ent = ImportSpline(sp);
                break;
            case Point p:
                ent = new PointEntity { X = p.Location.X, Y = p.Location.Y };
                break;
            case CadText t:
                ent = ImportText(t);
                break;
            case MText mt:
                ent = new MTextEntity
                {
                    X = mt.InsertPoint.X, Y = mt.InsertPoint.Y, H = mt.Height, Rot = mt.Rotation,
                    Value = (mt.Value ?? "").Replace("\\P", "\n"),
                    Style = mt.Style?.Name ?? "Standard",
                    Width = mt.RectangleWidth,
                    Attach = AttachName(mt.AttachmentPoint),
                    LineSpacing = mt.LineSpacing > 0 ? mt.LineSpacing : 1,
                };
                break;
            case ACadSharp.Entities.Hatch h:
                ent = ImportHatch(h);
                break;
            case Insert ins:
                ent = new InsertEntity
                {
                    Name = ins.Block?.Name ?? "",
                    X = ins.InsertPoint.X, Y = ins.InsertPoint.Y,
                    Sx = ins.XScale != 0 ? ins.XScale : 1,
                    Sy = ins.YScale != 0 ? ins.YScale : 1,
                    Rot = ins.Rotation,
                };
                break;
            case Leader ld:
                var leader = new LeaderEntity { Text = "", H = ld.TextHeight > 0 ? ld.TextHeight : 2.5 };
                foreach (var v in ld.Vertices)
                {
                    leader.Pts.Add(v.X);
                    leader.Pts.Add(v.Y);
                }
                ent = leader;
                break;
            case CadDimension dm:
                ent = ImportDimension(dm);
                break;
        }
        if (ent == null)
        {
            if (e is CadDimension dim)
                report?.AddSkipped(dim switch
                {
                    DimensionAngular3Pt => "DIMENSION (angular, 3 points)",
                    DimensionArc => "DIMENSION (arc length)",
                    _ => "DIMENSION",
                });
            else
                report?.AddSkipped(UnsupportedEntityName(e));
            return null;
        }
        ApplyCommon(e, ent);
        return ent;
    }

    private static CoreText ImportText(CadText t) => new()
    {
        X = t.InsertPoint.X, Y = t.InsertPoint.Y, H = t.Height, Rot = t.Rotation,
        Value = t.Value ?? "", Style = t.Style?.Name ?? "Standard",
        Halign = t.HorizontalAlignment switch
        {
            TextHorizontalAlignment.Center => "center",
            TextHorizontalAlignment.Right => "right",
            _ => "left",
        },
        Valign = t.VerticalAlignment switch
        {
            TextVerticalAlignmentType.Bottom => "bottom",
            TextVerticalAlignmentType.Middle => "middle",
            TextVerticalAlignmentType.Top => "top",
            _ => "baseline",
        },
        WidthFactor = t.WidthFactor != 0 ? t.WidthFactor : 1,
        Oblique = t.ObliqueAngle,
    };

    private static string UnsupportedEntityName(CadEntity e)
    {
        var name = e.ObjectName;
        return string.IsNullOrWhiteSpace(name) ? e.GetType().Name : name;
    }

    private static SplineEntity ImportSpline(ACadSharp.Entities.Spline sp)
    {
        var spline = new SplineEntity { Degree = sp.Degree, Closed = sp.IsClosed };
        foreach (var fp in sp.FitPoints) { spline.Fit.Add(fp.X); spline.Fit.Add(fp.Y); }
        var degree = sp.Degree < 1 ? 1 : sp.Degree;
        if (sp.ControlPoints.Count >= degree + 1)
        {
            foreach (var cp in sp.ControlPoints) { spline.Ctrl.Add(cp.X); spline.Ctrl.Add(cp.Y); }
            foreach (var k in sp.Knots) spline.Knots.Add(k);
            return spline;
        }
        // Fit-point splines (Creo and other exporters leave the control
        // points empty) are interpolated the way the reference reader does;
        // the geometry engine evaluates control points only.
        var st = sp.StartTangent;
        var et = sp.EndTangent;
        var geom = GeomSpline.FromFitPoints(spline.Fit, sp.IsClosed,
            st.X != 0 || st.Y != 0 ? [st.X, st.Y] : null,
            et.X != 0 || et.Y != 0 ? [et.X, et.Y] : null);
        if (geom != null)
        {
            spline.Degree = geom.Degree;
            spline.Ctrl.AddRange(geom.Ctrl);
            spline.Knots.AddRange(geom.Knots);
        }
        return spline;
    }

    private static CoreEntity? ImportDimension(CadDimension dm)
    {
        var dim = new DimensionEntity
        {
            Text = dm.Text ?? "",
            Style = dm.Style?.Name ?? "Standard",
            Lx = dm.DefinitionPoint.X,
            Ly = dm.DefinitionPoint.Y,
        };
        switch (dm)
        {
            case DimensionLinear l:
                dim.DimType = "linear";
                dim.X1 = l.FirstPoint.X; dim.Y1 = l.FirstPoint.Y;
                dim.X2 = l.SecondPoint.X; dim.Y2 = l.SecondPoint.Y;
                dim.Rot = l.Rotation;
                break;
            case DimensionAligned a:
                dim.DimType = "aligned";
                dim.X1 = a.FirstPoint.X; dim.Y1 = a.FirstPoint.Y;
                dim.X2 = a.SecondPoint.X; dim.Y2 = a.SecondPoint.Y;
                break;
            case DimensionDiameter di:
                // Groups 10 and 15 are the two opposite ends of the diameter
                // on the curve; the centre is their midpoint.
                dim.DimType = "diameter";
                dim.X1 = (di.DefinitionPoint.X + di.AngleVertex.X) / 2;
                dim.Y1 = (di.DefinitionPoint.Y + di.AngleVertex.Y) / 2;
                dim.X2 = di.AngleVertex.X; dim.Y2 = di.AngleVertex.Y;
                RadialTextLocation(dim, dm);
                break;
            case DimensionRadius r:
                // Group 10 is the centre, 15 a point on the curve.
                dim.DimType = "radius";
                dim.X1 = r.DefinitionPoint.X; dim.Y1 = r.DefinitionPoint.Y;
                dim.X2 = r.AngleVertex.X; dim.Y2 = r.AngleVertex.Y;
                RadialTextLocation(dim, dm);
                break;
            case DimensionAngular2Line an:
                dim.DimType = "angular";
                dim.X3 = an.AngleVertex.X; dim.Y3 = an.AngleVertex.Y;
                dim.X1 = an.FirstPoint.X; dim.Y1 = an.FirstPoint.Y;
                dim.X2 = an.SecondPoint.X; dim.Y2 = an.SecondPoint.Y;
                break;
            case DimensionOrdinate or:
                dim.DimType = "ordinate";
                dim.X1 = or.FeatureLocation.X; dim.Y1 = or.FeatureLocation.Y;
                dim.X2 = or.LeaderEndpoint.X; dim.Y2 = or.LeaderEndpoint.Y;
                dim.OrdAxis = or.IsOrdinateTypeX ? "x" : "y";
                break;
            default:
                return null;
        }
        return dim;
    }

    /// <summary>
    /// A radial dimension's leader aims at the text, so BkCad's line location
    /// Lx/Ly is the text middle point (group 11) rather than group 10.
    /// </summary>
    private static void RadialTextLocation(DimensionEntity dim, CadDimension dm)
    {
        if (dm.TextMiddlePoint.X == 0 && dm.TextMiddlePoint.Y == 0) return;
        dim.Lx = dm.TextMiddlePoint.X;
        dim.Ly = dm.TextMiddlePoint.Y;
    }

    private static HatchEntity ImportHatch(ACadSharp.Entities.Hatch h)
    {
        var hatch = new HatchEntity
        {
            Pattern = h.IsSolid ? "SOLID" : h.Pattern?.Name ?? "SOLID",
            Scale = h.PatternScale != 0 ? h.PatternScale : 1,
            Angle = h.PatternAngle,
        };
        foreach (var path in h.Paths)
        {
            if (path.IsPolyline && path.Edges.FirstOrDefault() is { } pe
                && pe is ACadSharp.Entities.Hatch.BoundaryPath.Polyline poly && poly.Vertices.Count > 0)
            {
                var bulges = poly.Bulges.ToList();
                var loop = new List<double>();
                for (var i = 0; i < poly.Vertices.Count; i++)
                {
                    loop.Add(poly.Vertices[i].X);
                    loop.Add(poly.Vertices[i].Y);
                    loop.Add(i < bulges.Count ? bulges[i] : 0);
                }
                if (!poly.IsClosed)
                {
                    loop.Add(loop[0]);
                    loop.Add(loop[1]);
                    loop.Add(0);
                }
                hatch.Loops.Add(loop);
                continue;
            }
            // Other edge types: sample the boundary into a polygon.
            var pts = path.GetPoints(64);
            var flat = new List<double>();
            foreach (var p in pts)
            {
                flat.Add(p.X);
                flat.Add(p.Y);
                flat.Add(0);
            }
            if (flat.Count >= 6) hatch.Loops.Add(flat);
        }
        return hatch;
    }

    private static string AttachName(AttachmentPointType a) => a switch
    {
        AttachmentPointType.TopCenter => "tc",
        AttachmentPointType.TopRight => "tr",
        AttachmentPointType.MiddleLeft => "ml",
        AttachmentPointType.MiddleCenter => "mc",
        AttachmentPointType.MiddleRight => "mr",
        AttachmentPointType.BottomLeft => "bl",
        AttachmentPointType.BottomCenter => "bc",
        AttachmentPointType.BottomRight => "br",
        _ => "tl",
    };

    private static AttachmentPointType AttachType(string a) => a switch
    {
        "tc" => AttachmentPointType.TopCenter,
        "tr" => AttachmentPointType.TopRight,
        "ml" => AttachmentPointType.MiddleLeft,
        "mc" => AttachmentPointType.MiddleCenter,
        "mr" => AttachmentPointType.MiddleRight,
        "bl" => AttachmentPointType.BottomLeft,
        "bc" => AttachmentPointType.BottomCenter,
        "br" => AttachmentPointType.BottomRight,
        _ => AttachmentPointType.TopLeft,
    };

    private static void ReadColor(CadColor c, out int color, out uint? trueColor)
    {
        if (c.IsTrueColor)
        {
            color = Schema.ColorByLayer;
            trueColor = (uint)c.TrueColor & 0xFFFFFF;
            return;
        }
        trueColor = null;
        color = c.Index;
    }

    private static void ApplyCommon(CadEntity from, CoreEntity to)
    {
        to.Layer = from.Layer?.Name ?? "0";
        ReadColor(from.Color, out var color, out var trueColor);
        to.Color = color;
        to.TrueColor = trueColor;
        to.Linetype = from.LineType?.Name ?? "ByLayer";
        to.Lineweight = (int)from.LineWeight;
        to.Ltscale = from.LineTypeScale > 0 ? from.LineTypeScale : 1;
    }

    // Writing ------------------------------------------------------------

    public static void ExportFile(Drawing d, string path)
    {
        lock (AcadSharpLegacyMaps.Gate)
        {
            var doc = Export(d);
            if (path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
            {
                using var writer = new DwgWriter(path, doc);
                writer.Write();
            }
            else
            {
                using var writer = new DxfWriter(path, doc);
                writer.Write();
            }
        }
    }

    public static CadDocument Export(Drawing d)
    {
        var doc = new CadDocument();
        var linetypes = new Dictionary<string, CadLinetype>(StringComparer.OrdinalIgnoreCase);
        var textStyles = new Dictionary<string, CadTextStyle>(StringComparer.OrdinalIgnoreCase);
        var layers = new Dictionary<string, CadLayer>(StringComparer.OrdinalIgnoreCase);
        var blocks = new Dictionary<string, CadBlockRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var lt in d.Linetypes.Values)
        {
            if (lt.Name is "ByLayer" or "ByBlock") continue;
            // A new document already carries the standard linetypes; reuse them.
            if (doc.LineTypes.TryGetValue(lt.Name, out var existing))
            {
                linetypes[lt.Name] = existing;
                continue;
            }
            var cad = new CadLinetype(lt.Name) { Description = lt.Description };
            foreach (var v in lt.Pattern) cad.AddSegment(new CadLinetype.Segment { Length = v });
            doc.LineTypes.Add(cad);
            linetypes[lt.Name] = cad;
        }
        foreach (var ts in d.TextStyles.Values)
        {
            if (doc.TextStyles.TryGetValue(ts.Name, out var existing))
            {
                textStyles[ts.Name] = existing;
                continue;
            }
            var cad = new CadTextStyle(ts.Name)
            {
                Height = ts.Height,
                Width = ts.WidthFactor != 0 ? ts.WidthFactor : 1,
                ObliqueAngle = ts.Oblique,
                Filename = ts.Font == "mono" ? "consola.ttf" : "arial.ttf",
                BigFontFilename = "",
            };
            doc.TextStyles.Add(cad);
            textStyles[ts.Name] = cad;
        }
        foreach (var layer in d.Layers.Values)
        {
            if (doc.Layers.TryGetValue(layer.Name, out var existing))
            {
                existing.Color = ToCadColor(layer.Color, layer.TrueColor);
                existing.LineWeight = (LineWeightType)layer.Lineweight;
                existing.PlotFlag = layer.Plot;
                layers[layer.Name] = existing;
                continue;
            }
            var cad = new CadLayer(layer.Name)
            {
                Color = ToCadColor(layer.Color, layer.TrueColor),
                LineWeight = (LineWeightType)layer.Lineweight,
                PlotFlag = layer.Plot,
            };
            if (linetypes.TryGetValue(layer.Linetype, out var lt)) cad.LineType = lt;
            doc.Layers.Add(cad);
            layers[layer.Name] = cad;
        }

        // Create every block record before filling any of them: an insert inside
        // one block may reference a block defined later in the drawing.
        var blockRecords = new List<(Block Block, CadBlockRecord Record)>(d.Blocks.Count);
        foreach (var b in d.Blocks.Values)
        {
            var record = new CadBlockRecord(b.Name);
            record.BlockEntity.BasePoint = new XYZ(b.Bx, b.By, 0);
            doc.BlockRecords.Add(record);
            blocks[b.Name] = record;
            blockRecords.Add((b, record));
        }
        foreach (var (b, record) in blockRecords)
            foreach (var e in b.Entities)
                if (ExportEntity(e, layers, linetypes, textStyles, blocks) is { } ce)
                    record.Entities.Add(ce);
        foreach (var e in d.Entities)
            if (ExportEntity(e, layers, linetypes, textStyles, blocks) is { } ce)
                doc.Entities.Add(ce);
        return doc;
    }

    private static CadEntity? ExportEntity(CoreEntity e, Dictionary<string, CadLayer> layers,
        Dictionary<string, CadLinetype> linetypes, Dictionary<string, CadTextStyle> textStyles,
        Dictionary<string, CadBlockRecord> blocks)
    {
        CadEntity? cad = null;
        switch (e)
        {
            case LineEntity l:
                cad = new CadLine(new XYZ(l.X1, l.Y1, 0), new XYZ(l.X2, l.Y2, 0));
                break;
            case XLineEntity x:
                cad = new XLine { FirstPoint = new XYZ(x.X, x.Y, 0), Direction = new XYZ(x.Dx, x.Dy, 0) };
                break;
            case RayEntity r:
                cad = new Ray { StartPoint = new XYZ(r.X, r.Y, 0), Direction = new XYZ(r.Dx, r.Dy, 0) };
                break;
            case CircleEntity c:
                cad = new Circle { Center = new XYZ(c.Cx, c.Cy, 0), Radius = c.R };
                break;
            case ArcEntity a:
                cad = new Arc
                {
                    Center = new XYZ(a.Cx, a.Cy, 0), Radius = a.R,
                    StartAngle = a.Start, EndAngle = a.End,
                };
                break;
            case EllipseEntity el:
                cad = new Ellipse
                {
                    Center = new XYZ(el.Cx, el.Cy, 0),
                    MajorAxisEndPoint = new XYZ(el.Mx, el.My, 0),
                    RadiusRatio = el.Ratio,
                    StartParameter = el.Start, EndParameter = el.End,
                };
                break;
            case PolylineEntity p:
                var pl = new LwPolyline { IsClosed = p.Closed, ConstantWidth = p.Width };
                for (var i = 0; i + 2 < p.Pts.Count; i += 3)
                    pl.Vertices.Add(new LwPolyline.Vertex(new XY(p.Pts[i], p.Pts[i + 1])) { Bulge = p.Pts[i + 2] });
                cad = pl;
                break;
            case SplineEntity s:
                var sp = new Spline { Degree = s.Degree, IsClosed = s.Closed };
                for (var i = 0; i + 1 < s.Ctrl.Count; i += 2) sp.ControlPoints.Add(new XYZ(s.Ctrl[i], s.Ctrl[i + 1], 0));
                foreach (var k in s.Knots) sp.Knots.Add(k);
                for (var i = 0; i + 1 < s.Fit.Count; i += 2) sp.FitPoints.Add(new XYZ(s.Fit[i], s.Fit[i + 1], 0));
                cad = sp;
                break;
            case PointEntity pt:
                cad = new Point { Location = new XYZ(pt.X, pt.Y, 0) };
                break;
            case CoreText t:
                var te = new CadText
                {
                    InsertPoint = new XYZ(t.X, t.Y, 0),
                    Height = t.H,
                    Rotation = t.Rot,
                    Value = t.Value,
                    WidthFactor = t.WidthFactor != 0 ? t.WidthFactor : 1,
                    ObliqueAngle = t.Oblique,
                    HorizontalAlignment = t.Halign switch
                    {
                        "center" => TextHorizontalAlignment.Center,
                        "right" => TextHorizontalAlignment.Right,
                        _ => TextHorizontalAlignment.Left,
                    },
                    VerticalAlignment = t.Valign switch
                    {
                        "bottom" => TextVerticalAlignmentType.Bottom,
                        "middle" => TextVerticalAlignmentType.Middle,
                        "top" => TextVerticalAlignmentType.Top,
                        _ => TextVerticalAlignmentType.Baseline,
                    },
                };
                if (textStyles.TryGetValue(t.Style, out var ts)) te.Style = ts;
                cad = te;
                break;
            case MTextEntity mt:
                var mte = new MText
                {
                    InsertPoint = new XYZ(mt.X, mt.Y, 0),
                    Height = mt.H,
                    Value = mt.Value.Replace("\n", "\\P"),
                    RectangleWidth = mt.Width,
                    AttachmentPoint = AttachType(mt.Attach),
                    LineSpacing = mt.LineSpacing,
                };
                if (mt.Rot != 0) mte.ApplyRotation(new XYZ(0, 0, 1), mt.Rot);
                if (textStyles.TryGetValue(mt.Style, out var mts)) mte.Style = mts;
                cad = mte;
                break;
            case HatchEntity h:
                var hatch = new ACadSharp.Entities.Hatch
                {
                    Pattern = new CadHatchPattern(h.Pattern),
                    PatternScale = h.Scale,
                    PatternAngle = h.Angle,
                    IsSolid = h.Pattern.Equals("SOLID", StringComparison.OrdinalIgnoreCase),
                };
                foreach (var loop in h.Loops)
                {
                    var vertices = FlattenLoop(loop);
                    if (vertices.Count < 3) continue;
                    var edge = new ACadSharp.Entities.Hatch.BoundaryPath.Polyline(vertices, true);
                    var path = new ACadSharp.Entities.Hatch.BoundaryPath();
                    path.Edges.Add(edge);
                    hatch.Paths.Add(path);
                }
                cad = hatch;
                break;
            case InsertEntity ins:
                if (blocks.TryGetValue(ins.Name, out var record))
                {
                    cad = new Insert(record)
                    {
                        InsertPoint = new XYZ(ins.X, ins.Y, 0),
                        XScale = ins.Sx,
                        YScale = ins.Sy,
                        ZScale = 1,
                        Rotation = ins.Rot,
                    };
                }
                else
                {
                    // A missing definition still shows as a point at the insertion.
                    cad = new Point { Location = new XYZ(ins.X, ins.Y, 0) };
                }
                break;
            case LeaderEntity ld:
                var leader = new Leader { TextHeight = ld.H };
                for (var i = 0; i + 1 < ld.Pts.Count; i += 2) leader.Vertices.Add(new XYZ(ld.Pts[i], ld.Pts[i + 1], 0));
                cad = leader;
                break;
            case DimensionEntity dm:
                cad = ExportDimension(dm);
                break;
        }
        if (cad == null) return null;
        ApplyCommon(e, cad, layers, linetypes);
        return cad;
    }

    /// <summary>
    /// A hatch loop as polygon vertices with the bulged segments sampled; the
    /// boundary edge model has no settable bulges, so arcs are flattened.
    /// </summary>
    private static List<XYZ> FlattenLoop(List<double> loop)
    {
        var vertices = new List<XYZ>();
        var n = loop.Count / 3;
        if (n < 2) return vertices;
        for (var i = 0; i < n; i++)
        {
            var x0 = loop[i * 3];
            var y0 = loop[i * 3 + 1];
            var b = loop[i * 3 + 2];
            var j = (i + 1) % n;
            var x1 = loop[j * 3];
            var y1 = loop[j * 3 + 1];
            vertices.Add(new XYZ(x0, y0, 0));
            if (Math.Abs(b) < 1e-12) continue;
            var dx = x1 - x0;
            var dy = y1 - y0;
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1e-12) continue;
            var theta = 4 * Math.Atan(b);
            var r = d / (2 * Math.Sin(theta / 2));
            var off = r * Math.Cos(theta / 2);
            // Centre on the right of the chord for a positive (CCW) bulge.
            var cx = (x0 + x1) / 2 + off * dy / d;
            var cy = (y0 + y1) / 2 - off * dx / d;
            var a0 = Math.Atan2(y0 - cy, x0 - cx);
            var steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(theta) / (Math.PI / 12)));
            for (var k = 1; k < steps; k++)
            {
                var a = a0 + theta * k / steps;
                vertices.Add(new XYZ(cx + Math.Abs(r) * Math.Cos(a), cy + Math.Abs(r) * Math.Sin(a), 0));
            }
        }
        return vertices;
    }

    private static CadDimension? ExportDimension(DimensionEntity dm)
    {
        if (dm.DimType is "radius" or "diameter")
        {
            // A radius keeps the centre in group 10 and a curve point in 15; a
            // diameter puts the two opposite curve points in 10 and 15. Group
            // 11 is the text middle point the leader aims at.
            CadDimension radial;
            if (dm.DimType == "radius")
            {
                radial = new DimensionRadius
                {
                    AngleVertex = new XYZ(dm.X2, dm.Y2, 0),
                    DefinitionPoint = new XYZ(dm.X1, dm.Y1, 0),
                };
            }
            else
            {
                radial = new DimensionDiameter
                {
                    AngleVertex = new XYZ(dm.X2, dm.Y2, 0),
                    DefinitionPoint = new XYZ(2 * dm.X1 - dm.X2, 2 * dm.Y1 - dm.Y2, 0),
                };
            }
            radial.TextMiddlePoint = new XYZ(dm.Lx, dm.Ly, 0);
            if (dm.Text.Length > 0) radial.Text = dm.Text;
            return radial;
        }
        CadDimension dim;
        switch (dm.DimType)
        {
            case "aligned":
                dim = new DimensionAligned
                {
                    FirstPoint = new XYZ(dm.X1, dm.Y1, 0),
                    SecondPoint = new XYZ(dm.X2, dm.Y2, 0),
                };
                break;
            case "angular":
                dim = new DimensionAngular2Line
                {
                    AngleVertex = new XYZ(dm.X3, dm.Y3, 0),
                    FirstPoint = new XYZ(dm.X1, dm.Y1, 0),
                    SecondPoint = new XYZ(dm.X2, dm.Y2, 0),
                };
                break;
            case "ordinate":
                dim = new DimensionOrdinate
                {
                    FeatureLocation = new XYZ(dm.X1, dm.Y1, 0),
                    LeaderEndpoint = new XYZ(dm.X2, dm.Y2, 0),
                    IsOrdinateTypeX = dm.OrdAxis == "x",
                };
                break;
            default:
                dim = new DimensionLinear
                {
                    FirstPoint = new XYZ(dm.X1, dm.Y1, 0),
                    SecondPoint = new XYZ(dm.X2, dm.Y2, 0),
                    Rotation = dm.Rot,
                };
                break;
        }
        dim.DefinitionPoint = new XYZ(dm.Lx, dm.Ly, 0);
        if (dm.Text.Length > 0) dim.Text = dm.Text;
        return dim;
    }

    private static CadColor ToCadColor(int color, uint? trueColor)
    {
        if (trueColor is { } rgb) return CadColor.FromTrueColor(rgb);
        return color switch
        {
            Schema.ColorByLayer => CadColor.ByLayer,
            Schema.ColorByBlock => CadColor.ByBlock,
            _ => new CadColor((short)color),
        };
    }

    private static void ApplyCommon(CoreEntity from, CadEntity to, Dictionary<string, CadLayer> layers,
        Dictionary<string, CadLinetype> linetypes)
    {
        if (layers.TryGetValue(from.Layer, out var layer)) to.Layer = layer;
        to.Color = ToCadColor(from.Color, from.TrueColor);
        if (linetypes.TryGetValue(from.Linetype, out var lt)) to.LineType = lt;
        to.LineWeight = (LineWeightType)from.Lineweight;
        to.LineTypeScale = from.Ltscale;
    }
}
