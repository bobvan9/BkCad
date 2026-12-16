// Ported from reference/everything/src/cad/tests/tessellate.test.js.
// Display-list emission: ByLayer/ByBlock style resolution, linetype scales,
// blocks, construction lines, hatches, text and dimensions, wide polylines,
// the bounds sink and the view-dependent tessellation of very large curves
// (core/tessellate.js, core/geom/tessellate.js).

using BkCad.Core;
using BkCad.Geometry;

namespace BkCad.Tests;

public class TessellateTests
{
    private static void Close(double a, double b, double eps = 1e-9) =>
        Assert.True(Math.Abs(a - b) <= eps, $"{a} should be {b} (eps {eps})");

    private static Drawing MakeDrawing()
    {
        var d = new Drawing();
        foreach (var lt in Linetype.Standard) d.Linetypes[lt.Name] = lt.Clone();
        d.Layers["Red"] = new Layer { Name = "Red", Color = 1, Linetype = "Dashed", Lineweight = 50 };
        d.Layers["Off"] = new Layer { Name = "Off", On = false };
        d.Layers["NoPlot"] = new Layer { Name = "NoPlot", Plot = false };
        return d;
    }

    private static List<DisplayItem> EmitOne(Drawing d, Entity ent, Action<EmitContext>? opts = null)
    {
        var sink = new RecordingSink();
        var ctx = EmitContext.Make(d);
        ctx.Fg = new Rgb(9, 9, 9);
        ctx.Tol = 0.01;
        opts?.Invoke(ctx);
        Emit.EmitEntity(ent, sink, ctx);
        return sink.Items;
    }

    private static bool InRing(double x, double y, double[] r)
    {
        var inside = false;
        for (int i = 0, j = r.Length - 2; i < r.Length; j = i, i += 2)
        {
            if ((r[i + 1] > y) != (r[j + 1] > y) &&
                x < (r[j] - r[i]) * (y - r[i + 1]) / (r[j + 1] - r[i + 1]) + r[i])
                inside = !inside;
        }
        return inside;
    }

    private static int Cover(List<DisplayItem> items, double x, double y) =>
        items.Count(i => i is FillItem f && InRing(x, y, f.Rings[0]));

    [Fact]
    public void ResolvesByLayerColorLinetypeAndLineweight()
    {
        var d = MakeDrawing();
        var it = Assert.IsType<LineItem>(Assert.Single(
            EmitOne(d, new LineEntity { Layer = "Red", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 })));
        Assert.Equal(Colors.Palette[1], it.Style.Rgb);
        Assert.Equal(50, it.Style.Lw);
        Assert.Same(d.Linetypes["Dashed"].Pattern, it.Style.BasePattern);
        Assert.Equal([12.0, -6], it.Style.Pattern);
    }

    [Fact]
    public void AppliesGlobalAndEntityLinetypeScales()
    {
        var d = MakeDrawing();
        d.Header.Ltscale = 2;
        var it = Assert.IsType<LineItem>(Assert.Single(
            EmitOne(d, new LineEntity { Linetype = "Dashed", Ltscale = 0.5, X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 })));
        Assert.Equal([12.0, -6], it.Style.Pattern);
        Assert.Equal(1, it.Style.Ltscale);
    }

    [Fact]
    public void MapsIndex7ToTheForegroundColor()
    {
        var d = MakeDrawing();
        var it = Assert.IsType<LineItem>(Assert.Single(
            EmitOne(d, new LineEntity { X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 })));
        Assert.Equal(new Rgb(9, 9, 9), it.Style.Rgb);
        Assert.True(it.Style.Aci7);
    }

    [Fact]
    public void UsesTrueColors()
    {
        var d = MakeDrawing();
        var it = Assert.IsType<LineItem>(Assert.Single(
            EmitOne(d, new LineEntity { TrueColor = 0x336699, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 })));
        Assert.Equal(new Rgb(0x33, 0x66, 0x99), it.Style.Rgb);
    }

    [Fact]
    public void SkipsHiddenLayersAndNonPlottingLayersWhenPlotting()
    {
        var d = MakeDrawing();
        Assert.Empty(EmitOne(d, new LineEntity { Layer = "Off", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }));
        Assert.Single(EmitOne(d, new LineEntity { Layer = "NoPlot", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }));
        Assert.Empty(EmitOne(d, new LineEntity { Layer = "NoPlot", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 },
            c => c.Plot = true));
    }

    [Fact]
    public void DrawsBlockContentsTransformedWithByBlockAndLayer0Inheritance()
    {
        var d = MakeDrawing();
        d.Blocks["B"] = new Block
        {
            Name = "B", Bx = 1, By = 0,
            Entities =
            [
                new LineEntity { Id = 1, Color = 0, X1 = 1, Y1 = 0, X2 = 2, Y2 = 0 },
                new LineEntity { Id = 2, Layer = "Red", X1 = 1, Y1 = 0, X2 = 1, Y2 = 1 },
            ],
        };
        var items = EmitOne(d, new InsertEntity
        {
            Id = 99, Color = 3, Layer = "Red", Name = "B", X = 10, Y = 10, Sx = 2, Sy = 2, Rot = Math.PI / 2,
        });
        Assert.Equal(2, items.Count);
        // ByBlock takes the reference's color; layer 0 takes its layer.
        var a = Assert.IsType<LineItem>(items[0]);
        Assert.Equal(Colors.Palette[3], a.Style.Rgb);
        Assert.Equal(99, a.Style.Id);
        // Base point (1,0) lands on the insertion point; +x becomes +y after rotation, scaled by 2.
        Close(a.Pts[0], 10);
        Close(a.Pts[1], 10);
        Close(a.Pts[2], 10);
        Close(a.Pts[3], 12);
        Assert.Equal(Colors.Palette[1], items[1].Style.Rgb);
    }

    [Fact]
    public void RecolorsExplicitAndByBlockBlockContentWithAnExplicitReferenceColor()
    {
        var d = MakeDrawing();
        d.Blocks["B"] = new Block
        {
            Name = "B",
            Entities =
            [
                new LineEntity { Id = 1, Color = 2, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 },
                new LineEntity { Id = 2, Color = 0, X1 = 0, Y1 = 0, X2 = 0, Y2 = 1 },
                new LineEntity { Id = 3, Layer = "Red", X1 = 0, Y1 = 0, X2 = 1, Y2 = 1 },
            ],
        };
        // A reference with an explicit color draws content that carries its own color
        // (or ByBlock) in the reference's color; ByLayer content keeps its layer's.
        var items = EmitOne(d, new InsertEntity { Id = 99, Color = 3, Name = "B", Sx = 1, Sy = 1, Rot = 0 });
        Assert.Equal(3, items.Count);
        Assert.Equal(Colors.Palette[3], items[0].Style.Rgb);
        Assert.Equal(Colors.Palette[3], items[1].Style.Rgb);
        Assert.Equal(Colors.Palette[1], items[2].Style.Rgb);
    }

    [Fact]
    public void AByLayerBlockReferenceLeavesExplicitContentColorsAlone()
    {
        var d = MakeDrawing();
        d.Blocks["B"] = new Block
        {
            Name = "B",
            Entities = [new LineEntity { Id = 1, Color = 2, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
        };
        var items = EmitOne(d, new InsertEntity { Id = 99, Layer = "Red", Name = "B", Sx = 1, Sy = 1, Rot = 0 });
        Assert.Equal(Colors.Palette[2], Assert.Single(items).Style.Rgb);
    }

    [Fact]
    public void ATrueColorBlockReferenceRecolorsItsContent()
    {
        var d = MakeDrawing();
        d.Blocks["B"] = new Block
        {
            Name = "B",
            Entities = [new LineEntity { Id = 1, Color = 2, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
        };
        var items = EmitOne(d, new InsertEntity { Id = 99, TrueColor = 0x336699, Name = "B", Sx = 1, Sy = 1, Rot = 0 });
        Assert.Equal(new Rgb(0x33, 0x66, 0x99), Assert.Single(items).Style.Rgb);
    }

    [Fact]
    public void AnExplicitReferenceColorReachesNestedBlockContent()
    {
        var d = MakeDrawing();
        d.Blocks["Inner"] = new Block
        {
            Name = "Inner",
            Entities = [new LineEntity { Id = 1, Color = 2, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 }],
        };
        d.Blocks["Outer"] = new Block
        {
            Name = "Outer",
            // The nested reference carries an explicit color of its own, so the
            // outer reference's explicit color re-tints it and its content.
            Entities = [new InsertEntity { Id = 2, Color = 2, Name = "Inner", Sx = 1, Sy = 1, Rot = 0 }],
        };
        var items = EmitOne(d, new InsertEntity { Id = 99, Color = 4, Name = "Outer", Sx = 1, Sy = 1, Rot = 0 });
        Assert.Equal(Colors.Palette[4], Assert.Single(items).Style.Rgb);
    }

    [Fact]
    public void StopsRunawayRecursionInSelfReferencingBlocks()
    {
        var d = MakeDrawing();
        d.Blocks["Loop"] = new Block
        {
            Name = "Loop",
            Entities = [new InsertEntity { Id = 1, Name = "Loop", X = 1, Sx = 1, Sy = 1, Rot = 0 }],
        };
        var ex = Record.Exception(() => EmitOne(d, new InsertEntity { Name = "Loop", Sx = 1, Sy = 1, Rot = 0 }));
        Assert.Null(ex);
    }

    [Fact]
    public void DrawsASelfReferencingBlockOnlyOncePerLevel()
    {
        var d = MakeDrawing();
        d.Blocks["A"] = new Block
        {
            Name = "A",
            Entities =
            [
                new LineEntity { Id = 1, X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 },
                new InsertEntity { Id = 2, Name = "A", X = 1, Sx = 1, Sy = 1, Rot = 0 },
                new InsertEntity { Id = 3, Name = "A", X = 2, Sx = 1, Sy = 1, Rot = 0 },
            ],
        };
        Assert.Single(EmitOne(d, new InsertEntity { Name = "A", Sx = 1, Sy = 1, Rot = 0 }));
    }

    [Fact]
    public void KeepsConstructionLinesOutOfBlockBounds()
    {
        var d = MakeDrawing();
        d.Blocks["X"] = new Block
        {
            Name = "X",
            Entities =
            [
                new XLineEntity { Id = 1, X = 0, Y = 0, Dx = 1, Dy = 0 },
                new LineEntity { Id = 2, X1 = 0, Y1 = 0, X2 = 5, Y2 = 5 },
            ],
        };
        var sink = new BoundsSink();
        var ctx = EmitContext.Make(d);
        ctx.Bounds = true;
        Emit.EmitEntity(new InsertEntity { Name = "X", X = 10, Y = 10, Sx = 1, Sy = 1, Rot = 0 }, sink, ctx);
        Assert.Equal([10.0, 10, 15, 15], sink.Bounds!);
    }

    [Fact]
    public void KeepsConstructionLineEndsNearTheView()
    {
        var d = MakeDrawing();
        var it = Assert.IsType<LineItem>(Assert.Single(EmitOne(d,
            new XLineEntity { X = 0, Y = 0, Dx = Math.Sqrt(0.5), Dy = Math.Sqrt(0.5) },
            c => c.View = [59990, 59990, 60010, 60010])));
        foreach (var v in it.Pts) Assert.True(Math.Abs(v - 60000) < 60);
    }

    [Fact]
    public void SkipsRaysThatPointAwayFromTheView()
    {
        var d = MakeDrawing();
        Assert.Empty(EmitOne(d, new RayEntity { X = 0, Y = 0, Dx = -1, Dy = 0 },
            c => c.View = [100, -10, 120, 10]));
    }

    [Fact]
    public void EmitsSolidHatchFillsAndPatternLines()
    {
        var d = MakeDrawing();
        List<double> sq = [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0];
        var solid = EmitOne(d, new HatchEntity { Loops = [sq], Pattern = "SOLID", Scale = 1, Angle = 0 });
        Assert.IsType<FillItem>(Assert.Single(solid));
        var lines = EmitOne(d, new HatchEntity { Loops = [sq], Pattern = "LINES", Scale = 1, Angle = 0 });
        Assert.True(lines.Count > 1);
        Assert.All(lines, i => Assert.IsType<LineItem>(i));
    }

    [Fact]
    public void TintsTheWholeAreaOfAHatchTooDenseToGenerateAndWarns()
    {
        var d = MakeDrawing();
        List<double> big = [0, 0, 0, 3000, 0, 0, 3000, 3000, 0, 0, 3000, 0];
        foreach (var pattern in new[] { "CROSS", "DASH" })
        {
            foreach (var plot in new[] { false, true })
            {
                var warnings = new HashSet<string>();
                var items = EmitOne(d, new HatchEntity { Loops = [big], Pattern = pattern, Scale = 1, Angle = 0 },
                    c =>
                    {
                        c.HatchLimit = 1000;
                        c.Warnings = warnings;
                        c.Plot = plot;
                    });
                var fill = Assert.IsType<FillItem>(Assert.Single(items));
                Assert.Equal(8, fill.Rings[0].Length);
                Close(fill.Style.Alpha, 0.35);
                Assert.Equal(["hatch-dense"], warnings);
            }
        }
    }

    [Fact]
    public void ClipsConstructionLinesToTheView()
    {
        var d = MakeDrawing();
        var it = Assert.IsType<LineItem>(Assert.Single(EmitOne(d,
            new XLineEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }, c => c.View = [-10, -10, 10, 10])));
        Assert.True(it.Pts[0] < -10);
        Assert.True(it.Pts[2] > 10);
        var ray = Assert.IsType<LineItem>(Assert.Single(EmitOne(d,
            new RayEntity { X = 0, Y = 0, Dx = 1, Dy = 0 }, c => c.View = [-10, -10, 10, 10])));
        Assert.Equal(0, ray.Pts[0]);
    }

    [Fact]
    public void StartsDashedConstructionLinesOnAWholePatternFromTheirBasePoint()
    {
        var d = MakeDrawing();
        // Dashed: 12 + 6 = 18 units per pattern; the start must not follow the view.
        foreach (var cx in new[] { 0.0, 0.37, 1.1, 2.9, -500.3 })
        {
            var x = Assert.IsType<LineItem>(Assert.Single(EmitOne(d,
                new XLineEntity { X = 3, Y = 0, Dx = 1, Dy = 0, Linetype = "Dashed" },
                c => c.View = [cx - 10, -10, cx + 10, 10])));
            var phase = ((x.Pts[0] - 3) % 18 + 18) % 18;
            Assert.True(Math.Min(phase, 18 - phase) < 1e-9);
            Assert.True(x.Pts[0] < cx - 10);
            Assert.True(x.Pts[2] > cx + 10);
        }
        var ray = Assert.IsType<LineItem>(Assert.Single(EmitOne(d,
            new RayEntity { X = 3, Y = 0, Dx = 1, Dy = 0, Linetype = "Dashed" },
            c => c.View = [90, -10, 110, 10])));
        Close((ray.Pts[0] - 3) % 18, 0, 1e-9);
        Assert.True(ray.Pts[0] >= 3);
    }

    [Fact]
    public void DrawsTextAndDimensionsAsStrokes()
    {
        var d = MakeDrawing();
        var t = EmitOne(d, new TextEntity { X = 0, Y = 0, H = 2, Rot = 0, Value = "AB" });
        Assert.True(t.Count > 2);
        var dim = EmitOne(d, new DimensionEntity
        {
            DimType = "linear", X1 = 0, Y1 = 0, X2 = 100, Y2 = 0, Lx = 50, Ly = -10, Rot = 0,
            Text = "", Style = "Standard",
        });
        Assert.Contains(dim, i => i is FillItem);
        Assert.True(dim.Count(i => i is LineItem) > 3);
    }

    [Fact]
    public void PlacesDimensionTextByTheWidthOfItsTextStyleFont()
    {
        var d = MakeDrawing();
        d.TextStyles["Mono"] = new TextStyle { Name = "Mono", Font = "mono" };
        d.DimStyles["Standard"].TextStyle = "Mono";
        // Radius text sits beyond the end of the leader at x = 20.
        var items = EmitOne(d, new DimensionEntity
        {
            DimType = "radius", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0, Lx = 20, Ly = 0, Rot = 0,
            Text = "iiiiiiii", Style = "Standard",
        });
        var leader = items.FindIndex(i => i is LineItem l && l.Pts[2] == 20);
        Assert.True(leader >= 0);
        var xs = items.Skip(leader + 1).OfType<LineItem>()
            .SelectMany(l => l.Pts.Where((_, k) => k % 2 == 0)).ToList();
        Assert.True(xs.Min() > 20.5);
    }

    [Fact]
    public void GivesWidthsToWidePolylinesAsFills()
    {
        var d = MakeDrawing();
        var items = EmitOne(d, new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0], Closed = false, Width = 2 });
        var fill = Assert.IsType<FillItem>(Assert.Single(items));
        var ys = fill.Rings[0].Where((_, i) => i % 2 == 1).ToList();
        Close(ys.Max(), 1);
        Close(ys.Min(), -1);
    }

    [Fact]
    public void WidePolylineFillsTheOutsideOfACornerWithoutOverlappingInside()
    {
        var d = MakeDrawing();
        var items = EmitOne(d, new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0, 10, 10, 0], Closed = false, Width = 2 });
        Assert.Equal(2, items.Count);
        // The outer corner of the band is at (11, -1), the inner one at (9, 1).
        Assert.Equal(1, Cover(items, 10.9, -0.9));
        Assert.Equal(1, Cover(items, 10.5, -0.2));
        Assert.Equal(1, Cover(items, 9.3, 0.6));
        Assert.Equal(1, Cover(items, 9.6, 0.3));
        Assert.Equal(0, Cover(items, 11.1, -1.1));
        // The ends stay square.
        Assert.Equal(0, Cover(items, -0.1, 0));
        Assert.Equal(0, Cover(items, 10, 10.1));
    }

    [Fact]
    public void WidePolylineCoversAFilledDonutWithoutSlitsOrOverlaps()
    {
        var d = MakeDrawing();
        // Inner radius 0, outer radius 10.
        var items = EmitOne(d, new PolylineEntity { Pts = [-5, 0, 1, 5, 0, 1], Closed = true, Width = 10 });
        var holes = 0;
        var doubled = 0;
        // Angles that never fall on the edge between two quads.
        for (var a = 0.41; a < 360; a += 1.9)
        {
            foreach (var r in new[] { 0.5, 3.0, 5, 7, 9, 9.9 })
            {
                var c = Cover(items, r * Math.Cos(a * Math.PI / 180), r * Math.Sin(a * Math.PI / 180));
                if (c == 0) holes++;
                if (c > 1) doubled++;
            }
        }
        Assert.Equal(0, holes);
        Assert.Equal(0, doubled);
        Assert.Equal(0, Cover(items, 10.2, 0.3));
    }

    [Fact]
    public void WidePolylineCutsOffAverySharpTurnInsteadOfDrawingALongSpike()
    {
        var d = MakeDrawing();
        var items = EmitOne(d, new PolylineEntity { Pts = [0, 0, 0, 10, 0, 0, 0, 0.5, 0], Closed = false, Width = 1 });
        // Two bands and the triangle that closes the notch between their ends.
        Assert.Equal(3, items.Count);
        var xs = items.SelectMany(i => ((FillItem)i).Rings[0].Where((_, k) => k % 2 == 0)).ToList();
        Assert.True(xs.Max() < 10.1);
        Assert.True(Cover(items, 10.004, -0.2) > 0);
    }

    [Fact]
    public void BoundsSinkAccumulatesBounds()
    {
        var s = new BoundsSink();
        s.Line([0, 0, 5, -2], false, new DisplayStyle());
        s.Fill([[1, 1, 7, 1, 7, 3]], new DisplayStyle());
        Assert.Equal([0.0, -2, 7, 3], s.Bounds!);
    }

    [Fact]
    public void BuildsTheReferenceMatrixAroundTheBlockBasePoint()
    {
        var m = Emit.InsertMatrix(
            new InsertEntity { X = 10, Y = 20, Sx = 2, Sy = 3, Rot = 0 },
            new Block { Bx = 1, By = 1 });
        // (1,1) -> (10,20); (2,2) -> (12,23).
        Close(m.A * 1 + m.C * 1 + m.E, 10);
        Close(m.B * 1 + m.D * 1 + m.F, 20);
        Close(m.A * 2 + m.C * 2 + m.E, 12);
        Close(m.B * 2 + m.D * 2 + m.F, 23);
    }

    // ---- View-dependent tessellation of very large curves ----

    private const double Tol = 2.5e-4;

    private static Tessellate.FineClip ClipAt(double x, double y, double half = 500) =>
        new() { Box = () => [x - half, y - half, x + half, y + half] };

    /// <summary>Largest distance from the curve to the chords that cross the box.</summary>
    private static (double Worst, int Seen) WorstIn(IReadOnlyList<double> pts, bool closed, double[] box,
        Func<double, double, double> dist)
    {
        var n = pts.Count >> 1;
        double worst = 0;
        var seen = 0;
        for (int i = 0, m = closed ? n : n - 1; i < m; i++)
        {
            var j = (i + 1) % n;
            double x1 = pts[i * 2], y1 = pts[i * 2 + 1], x2 = pts[j * 2], y2 = pts[j * 2 + 1];
            if (Math.Min(x1, x2) > box[2] || Math.Max(x1, x2) < box[0] ||
                Math.Min(y1, y2) > box[3] || Math.Max(y1, y2) < box[1]) continue;
            seen++;
            worst = Math.Max(worst, dist((x1 + x2) / 2, (y1 + y2) / 2));
        }
        return (worst, seen);
    }

    [Fact]
    public void KeepsCirclesArcsAndPolylineArcsWithinToleranceInsideTheClipBox()
    {
        const double R = 1e5;
        var a = 1 + Math.PI / 4096;
        var px = R * Math.Cos(a);
        var py = R * Math.Sin(a);
        double[] view = [px - 1, py - 1, px + 1, py + 1];
        double OnCircle(double x, double y) => Math.Abs(R - Math.Sqrt(x * x + y * y));
        var circ = new CircleEntity { Cx = 0, Cy = 0, R = R };
        var plain = Tessellate.TessellateEntity(circ, Tol)[0];
        Assert.True(WorstIn(plain.Pts, true, view, OnCircle).Worst > Tol * 10);
        var clip = ClipAt(px, py);
        var fine = Tessellate.TessellateEntity(circ, Tol, clip)[0];
        Assert.True(clip.State.Used);
        var r = WorstIn(fine.Pts, true, clip.Box(), OnCircle);
        Assert.True(r.Seen > 10);
        Assert.True(r.Worst <= Tol * 1.001);
        // The plain points are all still there, in order.
        var k = 0;
        for (var i = 0; i < fine.Pts.Count && k < plain.Pts.Count; i += 2)
            if (fine.Pts[i] == plain.Pts[k] && fine.Pts[i + 1] == plain.Pts[k + 1]) k += 2;
        Assert.Equal(plain.Pts.Count, k);
        Assert.True(fine.Pts.Count / 2 < 4096 + 2000);

        var arc = new ArcEntity { Cx = 0, Cy = 0, R = R, Start = 0.2, End = 3 };
        var plainArc = Tessellate.TessellateEntity(arc, Tol)[0];
        var fa = Tessellate.TessellateEntity(arc, Tol, ClipAt(px, py))[0];
        Assert.True(WorstIn(fa.Pts, false, view, OnCircle).Worst <= Tol * 1.001);
        Assert.Equal(plainArc.Pts[0], fa.Pts[0]);
        Assert.Equal(plainArc.Pts[1], fa.Pts[1]);
        Assert.Equal(plainArc.Pts[^2], fa.Pts[^2]);
        Assert.Equal(plainArc.Pts[^1], fa.Pts[^1]);

        // A half circle as a polyline arc segment, both directions.
        foreach (var bulge in new[] { 1.0, -1 })
        {
            var pl = new PolylineEntity { Pts = [R, 0, bulge, -R, 0, 0], Closed = false, Width = 0 };
            var y = bulge > 0 ? py : -py;
            var fp = Tessellate.TessellateEntity(pl, Tol, ClipAt(px, y))[0];
            var res = WorstIn(fp.Pts, false, [px - 1, y - 1, px + 1, y + 1], OnCircle);
            Assert.True(res.Seen > 0);
            Assert.True(res.Worst <= Tol * 1.001);
            Assert.Equal(R, fp.Pts[0]);
            Assert.Equal(0, fp.Pts[1]);
            Assert.Equal(-R, fp.Pts[^2]);
            Assert.Equal(0, fp.Pts[^1]);
        }
    }

    [Fact]
    public void KeepsEllipsesWithinToleranceInsideTheClipBox()
    {
        const double R = 1e5;
        var e = new EllipseEntity
        {
            Cx = 10, Cy = -5, Mx = R * Math.Cos(0.3), My = R * Math.Sin(0.3), Ratio = 0.4, Start = 0,
            End = Math.PI * 2,
        };
        var t = 0.7 + Math.PI / 4096;
        var ex = e.Cx + e.Mx * Math.Cos(t) - e.Ratio * e.My * Math.Sin(t);
        var ey = e.Cy + e.My * Math.Cos(t) + e.Ratio * e.Mx * Math.Sin(t);
        // Distance to the ellipse, by its implicit equation scaled to length.
        double Dist(double x, double y)
        {
            var c = Math.Cos(0.3);
            var s = Math.Sin(0.3);
            var u = ((x - e.Cx) * c + (y - e.Cy) * s) / R;
            var v = (-(x - e.Cx) * s + (y - e.Cy) * c) / (R * 0.4);
            var f = u * u + v * v - 1;
            var gx = u / R;
            var gy = v / (R * 0.4);
            return Math.Abs(f) / (2 * Math.Sqrt(gx * gx + gy * gy));
        }
        double[] box = [ex - 1, ey - 1, ex + 1, ey + 1];
        Assert.True(WorstIn(Tessellate.TessellateEntity(e, Tol)[0].Pts, true, box, Dist).Worst > Tol * 5);
        var clip = ClipAt(ex, ey);
        var fine = Tessellate.TessellateEntity(e, Tol, clip)[0];
        Assert.True(clip.State.Used);
        Assert.True(WorstIn(fine.Pts, true, box, Dist).Worst <= Tol * 1.001);
    }

    [Fact]
    public void DoesNothingForCurvesTheChordLimitIsFineEnoughFor()
    {
        var clip = ClipAt(100, 0);
        var c = new CircleEntity { Cx = 0, Cy = 0, R = 100 };
        Assert.Equal<double>(Tessellate.TessellateEntity(c, 0.01, clip)[0].Pts, Tessellate.TessellateEntity(c, 0.01)[0].Pts);
        Assert.False(clip.State.Used);
    }
}
