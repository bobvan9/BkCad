// Ported from reference/everything/src/parametric/tests/sheetmetal-math.test.ts (AGPL-3.0-only).
// Sheet metal without the kernel: bend allowance math, open profile layout,
// file validation and the DXF writer.

using System.Globalization;
using System.Text.Json.Nodes;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Tests;

public class SheetMetalMathTests
{
    private static readonly string NL = ((char)10).ToString();
    private static readonly string Deg = ((char)0xB0).ToString();

    private static BendParams P(Action<BendParams>? over = null)
    {
        var p = new BendParams { Thickness = 2, Radius = 1, Allowance = "kFactor", KFactor = 0.5, AllowanceValue = 0 };
        over?.Invoke(p);
        return p;
    }

    private static List<SkEntity> Chain((double X, double Y)[] pts, string prefix = "c")
    {
        var ents = new List<SkEntity>();
        for (var i = 0; i < pts.Length; i++) ents.Add(new SkPoint { Id = $"{prefix}p{i}", X = pts[i].X, Y = pts[i].Y });
        for (var i = 0; i + 1 < pts.Length; i++) ents.Add(new SkLine { Id = $"{prefix}l{i}", A = $"{prefix}p{i}", B = $"{prefix}p{i + 1}" });
        return ents;
    }

    private static SkLine Line(string id, string a, string b) => new() { Id = id, A = a, B = b };

    // ---- bend allowance ----

    [Fact]
    public void BendAllowance_UsesKFactorFormula()
    {
        H.CloseTo(Math.PI / 180 * 90 * (1 + 0.5 * 2), SheetMetal.BendAllowance(90, 1, P()), 12);
        H.CloseTo(Math.PI / 180 * 45 * (3 + 0.33 * 2), SheetMetal.BendAllowance(45, 3, P(p => p.KFactor = 0.33)), 12);
        Assert.Equal(0, SheetMetal.BendAllowance(120, 0, P(p => p.KFactor = 0)));
    }

    [Fact]
    public void BendAllowance_TakesAllowanceAsGivenAndTurnsDeductionIntoOne()
    {
        var p = P(q => { q.Allowance = "bendAllowance"; q.AllowanceValue = 3.2; });
        Assert.Equal(3.2, SheetMetal.BendAllowance(90, 1, p));
        var d = P(q => { q.Allowance = "bendDeduction"; q.AllowanceValue = 2; });
        H.CloseTo(4, SheetMetal.BendAllowance(90, 1, d), 12);
        H.CloseTo(3, SheetMetal.Setback(90, 3), 12);
        H.CloseTo(3 * Math.Tan(Math.PI / 6), SheetMetal.Setback(60, 3), 12);
    }

    [Fact]
    public void BendAllowance_UsesDeductionKFactorForBendsOver90()
    {
        var p = P(q => { q.Allowance = "bendDeduction"; q.AllowanceValue = 2; });
        var k = (8 / Math.PI - 1) / 2;
        H.CloseTo(4, SheetMetal.BendAllowance(90, 1, p), 12);
        H.CloseTo(2 * Math.Tan(Math.PI / 6) * 3 - 2, SheetMetal.BendAllowance(60, 1, p), 12);
        H.CloseTo(1.464101615, SheetMetal.BendAllowance(60, 1, p), 9);
        H.CloseTo(2 * Math.PI / 3 * (1 + k * 2), SheetMetal.BendAllowance(120, 1, p), 12);
        H.CloseTo(16.0 / 3, SheetMetal.BendAllowance(120, 1, p), 9);
        H.CloseTo(179.5 / 90 * 4, SheetMetal.BendAllowance(179.5, 1, p), 9);
        H.CloseTo(7.977777778, SheetMetal.BendAllowance(179.5, 1, p), 8);
    }

    [Fact]
    public void BendAllowance_GivesHemFiniteAllowanceWithDeduction()
    {
        var p = P(q => { q.Allowance = "bendDeduction"; q.AllowanceValue = 2; });
        var k = (4 / (Math.PI / 2) - 1) / 2;
        H.CloseTo(Math.PI * (0.5 + k * 2), SheetMetal.BendAllowance(180, 0.5, p), 9);
        H.CloseTo(8, SheetMetal.BendAllowance(180, 1, p), 9);
    }

    [Fact]
    public void SheetParamsError_RejectsParametersItCannotBendWith()
    {
        Assert.Null(SheetMetal.SheetParamsError(P()));
        Assert.Matches("Thickness", SheetMetal.SheetParamsError(P(p => p.Thickness = 0))!);
        Assert.Matches("radius", SheetMetal.SheetParamsError(P(p => p.Radius = -1))!);
        Assert.Matches("K-factor", SheetMetal.SheetParamsError(P(p => p.KFactor = 1.2))!);
        Assert.Matches("allowance", SheetMetal.SheetParamsError(P(p => { p.Allowance = "bendAllowance"; p.AllowanceValue = double.NaN; }))!);
    }

    // ---- open profiles ----

    [Fact]
    public void OpenChain_OrdersFromEndOfFirstCurveWhicheverWayDrawn()
    {
        var ents = new List<SkEntity>
        {
            new SkPoint { Id = "a", X = 50, Y = 30 }, new SkPoint { Id = "b", X = 50, Y = 0 }, new SkPoint { Id = "c", X = 0, Y = 0 },
            Line("l2", "a", "b"), Line("l1", "c", "b"),
        };
        var r = SheetMetal.OpenChain(ents);
        Assert.Null(r.Error);
        Assert.Equal(
            new[] { ("l2", new Vec2(50, 30), new Vec2(50, 0)), ("l1", new Vec2(50, 0), new Vec2(0, 0)) },
            r.Segs!.Select(s => (s.Src, s.A, s.B)).ToArray());
    }

    [Fact]
    public void OpenChain_SaysWhySketchIsNotOneOpenChain()
    {
        Assert.Matches("no lines", SheetMetal.OpenChain(new()).Error!);
        var square = Chain(new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0) }, "s");
        square.Add(Line("close", "sp3", "sp0"));
        Assert.Equal("The profile is closed", SheetMetal.OpenChain(square).Error);
        var t = Chain(new[] { (0.0, 0.0), (10.0, 0.0) }, "a")
            .Concat(Chain(new[] { (10.0, 0.0), (10.0, 10.0) }, "b"))
            .Concat(Chain(new[] { (10.0, 0.0), (20.0, 0.0) }, "d")).ToList();
        Assert.Matches("branches", SheetMetal.OpenChain(t).Error!);
        var two = Chain(new[] { (0.0, 0.0), (10.0, 0.0) }, "a").Concat(Chain(new[] { (20.0, 0.0), (30.0, 0.0) }, "b")).ToList();
        Assert.Matches("single chain", SheetMetal.OpenChain(two).Error!);
        var circle = new List<SkEntity> { new SkPoint { Id = "c", X = 0, Y = 0 }, new SkCircle { Id = "k", C = "c", R = 3 } };
        Assert.Matches("lines and arcs", SheetMetal.OpenChain(circle).Error!);
    }

    [Fact]
    public void LayoutOpenProfile_LaysLProfileOutFlat()
    {
        var segs = SheetMetal.OpenChain(Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, 30.0) })).Segs!;
        var p = P();
        var outL = SheetMetal.LayoutOpenProfile(segs, p, 0);
        Assert.Null(outL.Error);
        Assert.Single(outL.Bends!);
        Assert.True(outL.Bends![0].Up);
        H.CloseTo(90, outL.Bends[0].Angle, 9);
        Assert.Equal(1, outL.Bends[0].Radius);
        H.CloseTo(SheetMetal.BendAllowance(90, 1, p), outL.Bends[0].Width, 12);
        Assert.Equal(0, outL.Runs![0].X0);
        H.CloseTo(47, outL.Runs[0].X1, 9);
        H.CloseTo(27, outL.Runs[1].X1 - outL.Runs[1].X0, 9);
        H.CloseTo(47 + Math.PI + 27, outL.Runs[1].X1, 9);
        var inside = SheetMetal.LayoutOpenProfile(segs, p, 2);
        Assert.Null(inside.Error);
        H.CloseTo(49 + Math.PI + 29, inside.Runs![1].X1, 9);
        var right = SheetMetal.LayoutOpenProfile(SheetMetal.OpenChain(Chain(new[] { (0.0, 0.0), (50.0, 0.0), (50.0, -30.0) })).Segs!, p, 0);
        Assert.Null(right.Error);
        Assert.False(right.Bends![0].Up);
    }

    [Fact]
    public void LayoutOpenProfile_JoinsStraightLinesAndReportsCornersItCannotBend()
    {
        var straight = SheetMetal.LayoutOpenProfile(SheetMetal.OpenChain(Chain(new[] { (0.0, 0.0), (20.0, 0.0), (50.0, 0.0), (50.0, 30.0) })).Segs!, P(), 0);
        Assert.Null(straight.Error);
        Assert.Equal(2, straight.Runs!.Count);
        H.CloseTo(47, straight.Runs[0].X1, 9);
        var shortP = SheetMetal.LayoutOpenProfile(SheetMetal.OpenChain(Chain(new[] { (0.0, 0.0), (2.0, 0.0), (2.0, 30.0) })).Segs!, P(), 0);
        Assert.Matches("too short", shortP.Error!);
        var back = SheetMetal.LayoutOpenProfile(SheetMetal.OpenChain(Chain(new[] { (0.0, 0.0), (50.0, 0.0), (0.0, 0.0001) })).Segs!, P(), 0);
        Assert.Matches("folds back", back.Error!);
    }

    [Fact]
    public void LayoutOpenProfile_UsesTangentArcAsBendAndRejectsOneNotTangent()
    {
        List<SkEntity> Arc(double cx, double cy) => new()
        {
            new SkPoint { Id = "a", X = 0, Y = 0 }, new SkPoint { Id = "b", X = 30, Y = 0 }, new SkPoint { Id = "c", X = 35, Y = 5 }, new SkPoint { Id = "d", X = 35, Y = 30 },
            new SkPoint { Id = "o", X = cx, Y = cy },
            Line("l1", "a", "b"), new SkArc { Id = "arc", C = "o", A = "b", B = "c" }, Line("l2", "c", "d"),
        };
        var ok = SheetMetal.LayoutOpenProfile(SheetMetal.OpenChain(Arc(30, 5)).Segs!, P(), 0);
        Assert.Null(ok.Error);
        Assert.True(ok.Bends![0].Up);
        Assert.Equal(3, ok.Bends[0].Radius);
        H.CloseTo(90, ok.Bends[0].Angle, 9);
        Assert.Equal("arc", ok.Bends[0].Src);
        H.CloseTo(30, ok.Runs![0].X1, 9);
        var bad = SheetMetal.LayoutOpenProfile(SheetMetal.OpenChain(Arc(32, 3)).Segs!, P(), 0);
        Assert.Matches("tangent", bad.Error!);
    }

    // ---- sheet metal documents ----

    private static PartDocument MakeDoc()
    {
        var d = Document.NewDocument();
        d.Features.Add(H.Sketch("s1", Chain(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0) }), PlaneRef.OfBase(BasePlane.front)));
        var bf = SheetMetal.NewBaseFlange("f2", "Base-Flange1", "s1", 1, 20);
        bf.Sm.Thickness = "=T";
        d.Variables.Add(new Variable { Id = "v1", Name = "T", Expr = "1.5" });
        var ef = SheetMetal.NewEdgeFlange("f3", "Edge-Flange1", 10);
        ef.Edges.Add(new EdgeRef { Name = "f2:end1|f2:cl1:a", Sig = new EdgeSig { Type = "line", M = new Vec3(0, 0, 0), Len = 20 } });
        d.Features.Add(bf);
        d.Features.Add(ef);
        d.Features.Add(SheetMetal.NewSketchedBend("f4", "Sketched Bend1", "s1"));
        d.Features.Add(SheetMetal.NewHem("f5", "Hem1", 5, 0.5));
        return d;
    }

    [Fact]
    public void Document_SavesOpensAndEvaluatesSheetMetalFeatures()
    {
        var d = Document.ParseDocument(Document.SerializeDocument(MakeDoc()));
        Assert.Equal(new[] { "sketch", "baseFlange", "edgeFlange", "sketchedBend", "hem" }, d.Features.Select(f => f.Type.ToString()).ToArray());
        var resolved = new DocStore(d).Resolve();
        Assert.Empty(resolved.Errors);
        var bf = Assert.IsType<BaseFlangeFeature>(resolved.Features[1]);
        Assert.True(bf.Sm.Thickness.IsNumber);
        Assert.Equal(1.5, bf.Sm.Thickness.Number);
        Assert.Equal(new[] { "f2" }, Features.Dependencies(d.Features[2]).ToArray());
        Assert.Equal(new[] { "s1" }, Features.ConsumedSketches(d.Features[1]).ToArray());
        Assert.Equal(new[] { "s1" }, Features.ConsumedSketches(d.Features[3]).ToArray());
    }

    [Fact]
    public void Document_RejectsDamagedSheetMetalFeatures()
    {
        var damages = new List<Action<JsonObject>>
        {
            f => { if (JsonUtil.Str(f["type"]) == "baseFlange") f.Remove("sm"); },
            f => { if (JsonUtil.Str(f["type"]) == "baseFlange") f["sm"]!.AsObject()["allowance"] = "magic"; },
            f => { if (JsonUtil.Str(f["type"]) == "edgeFlange") f["edges"] = new JsonArray(new JsonObject()); },
            f => { if (JsonUtil.Str(f["type"]) == "edgeFlange") f["position"] = "sideways"; },
            f => { if (JsonUtil.Str(f["type"]) == "hem") f["kind"] = "rolled"; },
            f => { if (JsonUtil.Str(f["type"]) == "sketchedBend") f["sketch"] = 5; },
        };
        foreach (var damage in damages)
        {
            var d = MakeDoc();
            var arr = JsonNode.Parse(Document.SerializeDocument(d))!.AsObject()["features"]!.AsArray();
            foreach (var fn in arr) damage(fn!.AsObject());
            var ex = Assert.Throws<DocumentException>(() => Document.ParseDocument(arr.Parent!.ToJsonString()));
            Assert.Matches("damaged", ex.Message);
        }
        Assert.True(SheetMetal.ValidSheetMetalFeature(new JsonObject { ["type"] = "other" }));
    }

    // ---- flat pattern DXF ----

    private static FlatPattern SamplePattern() => new()
    {
        Loops = new()
        {
            new FlatLoop
            {
                Outer = true,
                Segs = new()
                {
                    new FlatLineSeg { A = new Vec2(0, 0), B = new Vec2(100, 0) },
                    new FlatArcSeg { C = new Vec2(100, 10), R = 10, A0 = -Math.PI / 2, A1 = 0 },
                    new FlatLineSeg { A = new Vec2(110, 10), B = new Vec2(0, 10) },
                    new FlatLineSeg { A = new Vec2(0, 10), B = new Vec2(0, 0) },
                },
            },
            new FlatLoop { Outer = false, Segs = new() { new FlatCircleSeg { C = new Vec2(50, 5), R = 2 } } },
        },
        Bends = new() { new FlatBend { A = new Vec2(30, 0), B = new Vec2(30, 10), Up = false, Angle = 45, Radius = 1.5, Allowance = 2, Feature = "f3" } },
        Thickness = 2,
        Min = new Vec2(0, 0),
        Max = new Vec2(110, 10),
        Notes = new(),
        Placement = Frame.Default,
    };

    [Fact]
    public void FlatPatternDxf_WritesLinesArcsCirclesAndDashedBendLinesWithNotes()
    {
        var pattern = SamplePattern();
        var ents = FlatPatterns.ParseDxfEntities(FlatPatterns.FlatPatternDxf(pattern));
        Assert.Equal(
            new[] { "LINE:OUTLINE", "ARC:OUTLINE", "LINE:OUTLINE", "LINE:OUTLINE", "CIRCLE:CUTS", "LINE:BEND_DOWN", "TEXT:BEND_NOTES" },
            ents.Select(e => e.Type + ":" + e.Layer).ToArray());
        var arc = ents[1].Values;
        Assert.Equal(new[] { "-90" }, arc[50]);
        Assert.Equal(new[] { "0" }, arc[51]);
        Assert.Equal(new[] { "10" }, arc[40]);
        Assert.Equal(new[] { "DASHED" }, ents[5].Values[6]);
        Assert.Equal(new[] { "DOWN 45%%d R 1.5" }, ents[6].Values[1]);
        Assert.DoesNotContain(FlatPatterns.ParseDxfEntities(FlatPatterns.FlatPatternDxf(pattern, notes: false)), e => e.Type == "TEXT");
    }

    [Fact]
    public void FlatPatternDxf_DeclaresLayersAndLineTypesAndEndsWithEof()
    {
        var text = FlatPatterns.FlatPatternDxf(SamplePattern());
        var lines = text.Trim().Split((char)10);
        Assert.Equal(0, lines.Length % 2);
        Assert.Equal(new[] { "0", "EOF" }, lines.Skip(lines.Length - 2).ToArray());
        foreach (var layer in new[] { "OUTLINE", "CUTS", "BEND_UP", "BEND_DOWN", "BEND_NOTES" })
            Assert.Contains(NL + "2" + NL + layer + NL, text);
        Assert.Contains(NL + "2" + NL + "DASHED" + NL, text);
        Assert.Contains("AC1009", text);
    }

    [Fact]
    public void FlatPattern_NotesAndSizes()
    {
        var pattern = SamplePattern();
        Assert.Equal("DOWN 45" + Deg + " R 1.5", FlatPatterns.BendNote(pattern.Bends[0]));
        var up = new FlatBend { A = pattern.Bends[0].A, B = pattern.Bends[0].B, Up = true, Angle = 90, Radius = pattern.Bends[0].Radius, Allowance = 2, Feature = "f3" };
        Assert.Equal("UP 90" + Deg + " R 1.50 mm", FlatPatterns.BendNote(up, v => v.ToString("F2", CultureInfo.InvariantCulture) + " mm"));
        Assert.Equal(new Vec2(110, 10), FlatPatterns.FlatSize(pattern));
    }
}
