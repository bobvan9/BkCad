// Ported from reference/everything/src/parametric/tests/cam-engine.test.ts (AGPL-3.0-only).
// The CAM engine on meshes built by hand: drop-cutter heights against exact
// answers, toolpaths that stay clear of the part, simulation and G-code.

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Cam;
using BkCad.Parametric.Model;
using CamModel = BkCad.Parametric.Model.Cam;

namespace BkCad.Parametric.Tests;

public class CamEngineTests
{
    private static double[] Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        double[] P(double x, double y, double z) => new[] { x, y, z };
        double[] Q(double[] a, double[] b, double[] c, double[] d) => a.Concat(b).Concat(c).Concat(a).Concat(c).Concat(d).ToArray();
        return Q(P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1))
            .Concat(Q(P(x0, y0, z0), P(x0, y1, z0), P(x1, y1, z0), P(x1, y0, z0)))
            .Concat(Q(P(x0, y0, z0), P(x1, y0, z0), P(x1, y0, z1), P(x0, y0, z1)))
            .Concat(Q(P(x0, y1, z0), P(x0, y1, z1), P(x1, y1, z1), P(x1, y1, z0)))
            .Concat(Q(P(x0, y0, z0), P(x0, y0, z1), P(x0, y1, z1), P(x0, y1, z0)))
            .Concat(Q(P(x1, y0, z0), P(x1, y1, z0), P(x1, y1, z1), P(x1, y0, z1)))
            .ToArray();
    }

    private static float[] Mesh(params double[][] parts) => parts.SelectMany(p => p).Select(v => (float)v).ToArray();

    private static CamStock OffsetStock(double side, double top, double bottom) => new()
    {
        Mode = CamStockMode.offset,
        Side = side,
        Top = top,
        Bottom = bottom,
        Size = new double[3],
    };

    private static CamTool Tool(CamToolType type, double diameter, Action<CamTool>? extra = null)
    {
        var t = new CamTool
        {
            Id = "tt", Number = 1, Name = "tool", Type = type, Diameter = diameter, FluteLength = 30, Flutes = 2,
            Rpm = 10000, Feed = 1000, Plunge = 300, Coolant = true,
        };
        extra?.Invoke(t);
        return t;
    }

    private static CamSetup Setup(Action<CamSetup>? extra = null)
    {
        var s = new CamSetup
        {
            Id = "s", Name = "Setup1", Axis = CamAxis.PZ, Rotation = 0, Origin = CamOrigin.modelOrigin,
            Stock = OffsetStock(5, 2, 3), Clearance = 10, Retract = 3, WorkOffset = 54,
        };
        extra?.Invoke(s);
        return s;
    }

    private static CamOperation Op(CamOpType type, CamTool t, JsonObject? extra = null)
    {
        var o = CamModel.OpDefaults(type, t.Diameter);
        o["id"] = "o";
        o["name"] = type.ToString();
        o["type"] = type.ToString();
        o["tool"] = t.Id;
        if (extra != null) foreach (var kv in extra) o[kv.Key] = kv.Value?.DeepClone();
        return CamModel.ParseOp(o);
    }

    /// <summary>Every move with its kind, cycles written out.</summary>
    private static List<(int K, double X, double Y, double Z)> Moves(Toolpath tp)
    {
        var output = new List<(int K, double X, double Y, double Z)>();
        Toolpaths.ExpandMoves(tp, (k, x, y, z, dwell) => output.Add((k, x, y, z)));
        return output;
    }

    /// <summary>Distance from a point to an axis-aligned rectangle (0 inside).</summary>
    private static double RectDist(double x, double y, double x0, double y0, double x1, double y1) =>
        Math.Sqrt(Math.Pow(Math.Max(Math.Max(x0 - x, 0), x - x1), 2) + Math.Pow(Math.Max(Math.Max(y0 - y, 0), y - y1), 2));

    private static readonly TriIndex BoxIdx = new(Box(0, 0, 0, 20, 20, 10));

    // A 100 x 60 x 20 plate with a 40 x 20 pocket 10 deep.
    private static readonly float[] FloorTris = Box(30, 20, 9, 70, 40, 10).Take(18).Select(v => (float)v).ToArray();
    private static readonly float[] PocketPlate = Mesh(
        Box(0, 0, 0, 100, 60, 10),
        Box(0, 0, 10, 30, 60, 20),
        Box(70, 0, 10, 100, 60, 20),
        Box(30, 0, 10, 70, 20, 20),
        Box(30, 40, 10, 70, 60, 20));

    private static SimResult Sim(CamPart part, CamTool t, Toolpath tp, double? cell = null) => Simulator.Simulate(new SimInput
    {
        Stock = part.Frame.Stock,
        Part = part.Index,
        Steps = new List<SimStep> { new() { Toolpath = tp, Tool = t, Feed = 1000, Plunge = 300 } },
        RapidFeed = 5000,
        Cell = cell,
    });

    private static double At(SimResult sim, double x, double y)
    {
        var g = sim.Grid;
        var last = sim.Snapshots[^1].Z;
        return last[(int)Js.Round((y - g.Y0) / g.C) * g.Nx + (int)Js.Round((x - g.X0) / g.C)];
    }

    // ---------- drop-cutter ----------

    [Fact]
    public void RestsAFlatEndMillOnABoxTopUntilItsEdgeLeavesTheBox()
    {
        var dc = new DropCutter(BoxIdx, Cutters.MakeCutter("flat", 3, 0, 0));
        H.CloseTo(10, dc.Drop(10, 10), 9);
        H.CloseTo(10, dc.Drop(22.9, 10), 9);
        Assert.Equal(DropCutter.NO_CONTACT, dc.Drop(23.1, 10));
        // Off the corner diagonally: touches only within the radius of the corner.
        H.CloseTo(10, dc.Drop(22, 22), 9);
        Assert.Equal(DropCutter.NO_CONTACT, dc.Drop(22.2, 22.2));
    }

    [Fact]
    public void DropsABallOntoTheEdgeOfABoxAtTheExactHeight()
    {
        var dc = new DropCutter(BoxIdx, Cutters.MakeCutter("ball", 3, 3, 0));
        // 2 mm beyond the edge: the ball touches the edge; the centre is sqrt(9-4) above it.
        H.CloseTo(10 + Math.Sqrt(5) - 3, dc.Drop(22, 10), 9);
        H.CloseTo(10, dc.Drop(10, 10), 9);
    }

    [Fact]
    public void DropsABallOnASlopedPlaneAtTheOffsetSurfaceHeight()
    {
        var s = 0.5;
        // A large plane z = s * x.
        var tris = new[] { -100.0, -100, -50, 100, -100, 50, 100, 100, 50, -100, -100, -50, 100, 100, 50, -100, 100, -50 };
        var dc = new DropCutter(new TriIndex(tris), Cutters.MakeCutter("ball", 4, 4, 0));
        H.CloseTo(s * 10 + 4 * Math.Sqrt(1 + s * s) - 4, dc.Drop(10, 0), 9);
        var flat = new DropCutter(new TriIndex(tris), Cutters.MakeCutter("flat", 4, 0, 0));
        H.CloseTo(s * 14, flat.Drop(10, 0), 9);
    }

    [Fact]
    public void DropsAConeOntoAnEdgeAndABullNoseBetweenFlatAndBall()
    {
        var cone = new DropCutter(BoxIdx, Cutters.CutterOf(CamToolType.chamfer, 10, null, 90));
        // 45 deg half angle: 2 mm beyond the edge the tip is 2 mm below it.
        H.CloseTo(8, cone.Drop(22, 10), 6);
        var bull = new DropCutter(BoxIdx, Cutters.CutterOf(CamToolType.bull, 6, 1, null));
        // Flat part (radius 2) reaches 1 mm beyond the edge; the corner beyond that.
        H.CloseTo(10, bull.Drop(21.5, 10), 6);
        H.CloseTo(10 - (1 - Math.Sqrt(1 - 0.25)), bull.Drop(22.5, 10), 5);
    }

    // ---------- machine frame ----------

    [Fact]
    public void GivesRightHandedAxesForEveryToolDirectionAndTurn()
    {
        foreach (var axis in CamInfo.AXES)
        {
            foreach (var rot in new double[] { 0, 90, 180, 270 })
            {
                var a = MachineFrames.SetupAxes(axis, rot);
                var x = a.X;
                var y = a.Y;
                var c = new Vec3(
                    x[1] * y[2] - x[2] * y[1],
                    x[2] * y[0] - x[0] * y[2],
                    x[0] * y[1] - x[1] * y[0]);
                for (var k = 0; k < 3; k++) H.CloseTo(a.Z[k], c[k], 9);
            }
        }
    }

    [Fact]
    public void PutsTheWorkOriginOnTheStockAndMapsPointsBack()
    {
        // Top view: the tool comes down along -Y of the model (its axis is +Y).
        var f = MachineFrames.MachineFrame(new CamSetup
        {
            Axis = CamAxis.PY, Rotation = 0, Origin = CamOrigin.topFrontLeft, Stock = OffsetStock(2, 1, 0),
        }, Box(0, 0, 0, 40, 20, 10))!;
        H.CloseTo(0, f.Stock.Max[2], 9);
        H.CloseTo(0, f.Stock.Min[0], 9);
        H.CloseTo(0, f.Stock.Min[1], 9);
        H.CloseTo(-1, f.Part.Max[2], 9);
        var p = new Vec3(5, 7, 3);
        var w = MachineFrames.PointToWork(f, p);
        var back = MachineFrames.ToModel(f, w[0], w[1], w[2]);
        for (var k = 0; k < 3; k++) H.CloseTo(p[k], back[k], 9);
    }

    // ---------- contours and levels ----------

    [Fact]
    public void TracesADiscCounterClockwiseWithTheInsideOnTheLeft()
    {
        var g = Grid.GridOver(-10, -10, 10, 10, 0.25);
        var v = new double[g.Nx * g.Ny];
        for (var j = 0; j < g.Ny; j++)
            for (var i = 0; i < g.Nx; i++)
            {
                var x = g.X0 + i * g.C;
                var y = g.Y0 + j * g.C;
                v[j * g.Nx + i] = 5 - Math.Sqrt(x * x + y * y);
            }
        var ls = Grid.Contours(g, v, 0);
        Assert.Single(ls);
        Assert.True(ls[0].Closed);
        var a = 0.0;
        var p = ls[0].Pts;
        for (var i = 0; i < p.Length; i += 2)
        {
            H.CloseTo(5, Math.Sqrt(p[i] * p[i] + p[i + 1] * p[i + 1]), 1);
            var j = (i + 2) % p.Length;
            a += p[i] * p[j + 1] - p[j] * p[i + 1];
        }
        Assert.True(a > 0);
        Assert.True(Grid.Simplify(p, 0.01, 2, true).Length < p.Length);
    }

    [Fact]
    public void StepsDownToTheBottomWithExtraLevels()
    {
        Assert.Equal(new double[] { 7, 4, 1, 0 }, Ops.StepLevels(10, 0, 3));
        Assert.Equal(new double[] { 7, 5, 4, 1, 0 }, Ops.StepLevels(10, 0, 3, new double[] { 5 }));
        // A stepdown of none, less or a damaged one still steps down (it stayed at the top
        // for thousands of levels, or above it, and then went down all the way at once).
        foreach (var step in new[] { 0, -1, double.NaN, 1e-6 })
        {
            var l = Ops.StepLevels(10, 0, step);
            Assert.Equal(1000, l.Count);
            H.CloseTo(9.99, l[0], 9);
            for (var i = 1; i < l.Count; i++) H.CloseTo(0.01, l[i - 1] - l[i], 6);
        }
    }

    // ---------- operations ----------

    [Fact]
    public void FacesTheStockDownToTheTopOfThePart()
    {
        var t = Tool(CamToolType.flat, 12);
        var s = Setup();
        var part = Engine.PlacePart(s, PocketPlate)!;
        var tp = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = Op(CamOpType.face, t, new JsonObject { ["stepdown"] = 1 }), Tool = t });
        var ms = Moves(tp).Where(m => m.K != MoveKind.RAPID).ToList();
        Assert.True(ms.Count > 0);
        H.CloseTo(20, ms.Min(m => m.Z), 9);
        var zs = new HashSet<string>(ms.Select(m => m.Z.ToString("F3", CultureInfo.InvariantCulture)));
        Assert.True(zs.SetEquals(new[] { "21.000", "20.000" }));
        // Passes start and end off the stock.
        var xs = ms.Select(m => m.X).ToList();
        Assert.True(xs.Min() < -5 - 6);
        Assert.True(xs.Max() > 105 + 6);
    }

    [Fact]
    public void CutsAContourRoundABoxAtTheToolRadiusWithLeadArcsOutside()
    {
        var t = Tool(CamToolType.flat, 6);
        var s = Setup();
        var part = Engine.PlacePart(s, Mesh(Box(0, 0, 0, 40, 30, 10)))!;
        var tp = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = Op(CamOpType.contour, t, new JsonObject { ["stepdown"] = 4, ["lead"] = 1.5 }), Tool = t });
        var ms = Moves(tp).Where(m => m.K != MoveKind.RAPID && m.Z < 10).ToList();
        Assert.True(ms.Count > 10);
        // Never closer than the tool radius; the wall pass right at it.
        var d = ms.Select(m => RectDist(m.X, m.Y, 0, 0, 40, 30)).ToList();
        Assert.True(d.Min() > 3 - 0.01);
        Assert.True(d.Count(v => Math.Abs(v - 3) < 0.01) > 8);
        // Down to the breakthrough below the part.
        H.CloseTo(-0.5, ms.Min(m => m.Z), 6);
        // Climb milling: clockwise round the part (negative signed area of the wall pass).
        var wall = ms.Where(m => Math.Abs(m.Z + 0.5) < 1e-6 && Math.Abs(RectDist(m.X, m.Y, 0, 0, 40, 30) - 3) < 0.01).ToList();
        var a = 0.0;
        for (var i = 0; i + 1 < wall.Count; i++) a += wall[i].X * wall[i + 1].Y - wall[i + 1].X * wall[i].Y;
        Assert.True(a < 0);
    }

    [Fact]
    public void KeepsASmallToolOffTheCornersOfALargePart()
    {
        var t = Tool(CamToolType.flat, 0.3);
        var s = Setup(x => x.Stock = OffsetStock(2, 0, 0));
        // 300 mm across: the grid's cells are wider than the tool, and its chords cut the corners.
        var part = Engine.PlacePart(s, Mesh(Box(0, 0, 0, 300, 300, 2), Box(300, 150, 0, 301.3, 150.2, 2)))!;
        var tp = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = Op(CamOpType.contour, t, new JsonObject { ["stepdown"] = 2, ["lead"] = 0, ["breakthrough"] = 0 }), Tool = t });
        Assert.Empty(tp.Warnings);
        var dc = new DropCutter(part.Index, Cutters.MakeCutter("flat", 0.14, 0, 0));
        var ms = Moves(tp);
        for (var i = 1; i < ms.Count; i++)
        {
            var a = ms[i - 1];
            var b = ms[i];
            var n = (int)Math.Ceiling(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) / 0.01) + 1;
            for (var k = 0; k <= n; k++)
            {
                var u = (double)k / n;
                Assert.True(dc.Drop(a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u) <= a.Z + (b.Z - a.Z) * u + 1e-6);
            }
        }
    }

    [Fact]
    public void LeavesHoldingTabsInTheLastPasses()
    {
        var t = Tool(CamToolType.flat, 6);
        var s = Setup(x => x.Stock = OffsetStock(5, 0, 0));
        var part = Engine.PlacePart(s, Mesh(Box(0, 0, 0, 40, 30, 10)))!;
        var tp = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.contour, t, new JsonObject { ["stepdown"] = 5, ["breakthrough"] = 0, ["tabs"] = new JsonObject { ["count"] = 4, ["width"] = 4, ["height"] = 2 } }),
            Tool = t,
        });
        var low = Moves(tp).Where(m => m.K != MoveKind.RAPID && Math.Abs(m.Z - 2) < 1e-6).ToList();
        Assert.True(low.Count > 4);
    }

    [Fact]
    public void ClearsAPocketToItsFloorWithoutTouchingTheWalls()
    {
        var t = Tool(CamToolType.flat, 6);
        var s = Setup();
        var part = Engine.PlacePart(s, PocketPlate)!;
        foreach (var pattern in new[] { "offset", "zigzag" })
        {
            var tp = Engine.GenerateFor(part, new GenerateJob
            {
                Setup = s,
                Op = Op(CamOpType.pocket, t, new JsonObject { ["stepdown"] = 4, ["pattern"] = pattern }),
                Tool = t,
                Floors = new[] { FloorTris },
            });
            var cut = Moves(tp).Where(m => m.K != MoveKind.RAPID && m.Z < 20).ToList();
            Assert.True(cut.Count > 20);
            foreach (var m in cut)
            {
                Assert.True(m.X > 33 - 0.01);
                Assert.True(m.X < 67 + 0.01);
                Assert.True(m.Y > 23 - 0.01);
                Assert.True(m.Y < 37 + 0.01);
            }
            H.CloseTo(10, cut.Min(m => m.Z), 6);
            var sim = Sim(part, t, tp, 0.25);
            Assert.Equal(0, sim.Gouges);
            Assert.Equal(0, sim.RapidCuts[0]);
            // The pocket is cleared to its floor.
            H.CloseTo(10, At(sim, 50, 30), 1);
            H.CloseTo(10, At(sim, 36, 26), 1);
        }
    }

    [Fact]
    public void KeepsClearingStepoversToWhatTheToolCanCut()
    {
        var t = Tool(CamToolType.flat, 6);
        var s = Setup();
        var part = Engine.PlacePart(s, PocketPlate)!;
        double LeftOver(Toolpath tp, double x0, double y0, double x1, double y1)
        {
            var sim = Sim(part, t, tp, 0.25);
            Assert.Equal(0, sim.Gouges);
            var g = sim.Grid;
            var last = sim.Snapshots[^1].Z;
            var top = double.NegativeInfinity;
            for (var j = 0; j < g.Ny; j++)
                for (var i = 0; i < g.Nx; i++)
                {
                    var x = g.X0 + i * g.C;
                    var y = g.Y0 + j * g.C;
                    if (x > x0 && x < x1 && y > y0 && y < y1) top = Math.Max(top, last[j * g.Nx + i]);
                }
            return top;
        }
        // Wider than the tool: passes 15 mm apart would leave strips of stock standing.
        var face = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = Op(CamOpType.face, t, new JsonObject { ["stepover"] = 15, ["stepdown"] = 2 }), Tool = t });
        Assert.Contains(face.Warnings, w => Regex.IsMatch(w, "stepover is too wide"));
        H.CloseTo(20, LeftOver(face, 2, 2, 28, 58), 6);
        // Offset passes leave posts in their corners well before the tool's diameter.
        var pocket = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.pocket, t, new JsonObject { ["stepover"] = 5.9, ["stepdown"] = 5 }),
            Tool = t,
            Floors = new[] { FloorTris },
        });
        H.CloseTo(10, LeftOver(pocket, 31, 21, 69, 39), 6);
        // None or less: finishes (zigzag passes never did).
        foreach (var pattern in new[] { "offset", "zigzag" })
        {
            var rough = Engine.GenerateFor(Engine.PlacePart(s, Mesh(Box(0, 0, 0, 30, 20, 8)))!, new GenerateJob
            {
                Setup = s,
                Op = Op(CamOpType.rough, t, new JsonObject { ["stepover"] = 0, ["pattern"] = pattern }),
                Tool = t,
            });
            Assert.True(rough.Moves.Length > 0);
        }
    }

    [Fact]
    public void RoughsRoundThePartLeavingTheAllowanceWithoutGouging()
    {
        var t = Tool(CamToolType.flat, 6);
        var s = Setup();
        var part = Engine.PlacePart(s, Mesh(Box(0, 0, 0, 30, 20, 8), Box(10, 5, 8, 20, 15, 14)))!;
        var tp = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.rough, t, new JsonObject { ["stepdown"] = 2, ["leave"] = 0.3, ["floorLeave"] = 0.2 }),
            Tool = t,
        });
        var sim = Sim(part, t, tp, 0.25);
        Assert.Equal(0, sim.Gouges);
        Assert.Equal(0, sim.RapidCuts[0]);
        Assert.True(sim.Removed > 0);
        // The step at z = 8 is left with the floor allowance.
        H.CloseTo(8.2, At(sim, 5, 10), 1);
        H.CloseTo(14.2, At(sim, 15, 10), 1);
    }

    [Fact]
    public void FinishesWithParallelPassesAndWaterlinesThatStayOnTheSurface()
    {
        var ball = Tool(CamToolType.ball, 4);
        var s = Setup(x => x.Stock = OffsetStock(2, 0.5, 0));
        // A ridge: two sloped planes.
        var ridge = new double[] { 0, 0, 0, 20, 0, 10, 20, 30, 10, 0, 0, 0, 20, 30, 10, 0, 30, 0, 20, 0, 10, 40, 0, 0, 40, 30, 0, 20, 0, 10, 40, 30, 0, 20, 30, 10 }.Select(v => (float)v).ToArray();
        var part = Engine.PlacePart(s, ridge)!;
        var par = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.parallel, ball, new JsonObject { ["stepover"] = 0.5, ["angle"] = 0, ["boundary"] = "silhouette" }),
            Tool = ball,
        });
        var dc = new DropCutter(part.Index, Cutters.CutterOf(ball));
        foreach (var m in Moves(par)) if (m.K != MoveKind.RAPID) Assert.True(m.Z > dc.Drop(m.X, m.Y) - 0.02);
        var wl = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = Op(CamOpType.waterline, ball, new JsonObject { ["stepdown"] = 1 }), Tool = ball });
        var w = Moves(wl).Where(m => m.K == MoveKind.FEED).ToList();
        Assert.True(w.Count > 10);
        foreach (var m in w) Assert.True(m.Z > dc.Drop(m.X, m.Y) - 0.02);
    }

    [Fact]
    public void DrillsAndBoresTheHolesPickedByTheirCylinders()
    {
        var drill = Tool(CamToolType.drill, 5, t => t.TipAngle = 118);
        var s = Setup();
        var wall = new List<double>();
        for (var i = 0; i < 16; i++)
        {
            var a = (i / 16.0) * Math.PI * 2;
            var b = ((i + 1) / 16.0) * Math.PI * 2;
            double[] P(double t, double z) => new[] { 20 + 2.5 * Math.Cos(t), 20 + 2.5 * Math.Sin(t), z };
            wall.AddRange(P(a, 0)); wall.AddRange(P(b, 0)); wall.AddRange(P(b, 10));
            wall.AddRange(P(a, 0)); wall.AddRange(P(b, 10)); wall.AddRange(P(a, 10));
        }
        var holed = Engine.PlacePart(s, Mesh(
            Box(0, 0, 0, 40, 17.5, 10), Box(0, 22.5, 0, 40, 40, 10),
            Box(0, 17.5, 0, 17.5, 22.5, 10), Box(22.5, 17.5, 0, 40, 22.5, 10)))!;
        var cyl = new List<ModelCylinder>
        {
            new() { Name = "F1", P = new Vec3(20, 20, 0), D = new Vec3(0, 0, 1), Radius = 2.5, Tris = wall.Select(v => (float)v).ToArray() },
        };
        var tp = Engine.GenerateFor(holed, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.drill, drill, new JsonObject { ["cycle"] = "peck", ["peck"] = 2 }),
            Tool = drill,
            Cylinders = cyl,
        });
        var cycle = -1;
        for (var i = 0; i < tp.Moves.Length; i += 4) if ((int)tp.Moves[i] == MoveKind.CYCLE) { cycle = i; break; }
        Assert.True(cycle >= 0);
        H.CloseTo(20, tp.Moves[cycle + 1], 6);
        Assert.True(tp.Cycles[0].Z < -1);
        H.CloseTo(15, tp.Cycles[0].R, 6);
        // Bore it with a 3 mm end mill.
        var em = Tool(CamToolType.flat, 3);
        var bore = Engine.GenerateFor(holed, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.bore, em, new JsonObject { ["pitch"] = 1 }),
            Tool = em,
            Cylinders = cyl,
            Picked = new List<string> { "F1" },
        });
        var helix = Moves(bore).Where(m => m.K == MoveKind.PLUNGE).ToList();
        Assert.True(helix.Count > 20);
        foreach (var m in helix) H.CloseTo(1, Math.Sqrt((m.X - 20) * (m.X - 20) + (m.Y - 20) * (m.Y - 20)), 6);
    }

    [Fact]
    public void DrillsAThroughHoleNoDeeperThanThePartBelowIt()
    {
        var drill = Tool(CamToolType.drill, 5, t => t.TipAngle = 118);
        var s = Setup();
        var wall = new List<double>();
        for (var i = 0; i < 16; i++)
        {
            var a = (i / 16.0) * Math.PI * 2;
            var b = ((i + 1) / 16.0) * Math.PI * 2;
            double[] P(double t, double z) => new[] { 20 + 2.5 * Math.Cos(t), 20 + 2.5 * Math.Sin(t), z };
            wall.AddRange(P(a, 0)); wall.AddRange(P(b, 0)); wall.AddRange(P(b, 10));
            wall.AddRange(P(a, 0)); wall.AddRange(P(b, 10)); wall.AddRange(P(a, 10));
        }
        // A plate with the hole, and 2 mm under it a second plate (a channel's other wall).
        var part = Engine.PlacePart(s, Mesh(
            Box(0, 0, 0, 40, 17.5, 10), Box(0, 22.5, 0, 40, 40, 10),
            Box(0, 17.5, 0, 17.5, 22.5, 10), Box(22.5, 17.5, 0, 40, 22.5, 10),
            Box(0, 0, -10, 40, 40, -2), Box(0, 0, -2, 2, 40, 0)))!;
        var cyl = new List<ModelCylinder>
        {
            new() { Name = "F1", P = new Vec3(20, 20, 0), D = new Vec3(0, 0, 1), Radius = 2.5, Tris = wall.Select(v => (float)v).ToArray() },
        };
        var tp = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.drill, drill, new JsonObject { ["breakthrough"] = 1 }),
            Tool = drill,
            Cylinders = cyl,
        });
        // 1 mm and the drill's point (1.5 mm) through would reach 0.5 mm into the plate below.
        H.CloseTo(-2, tp.Cycles[0].Z, 6);
        Assert.Contains(tp.Warnings, w => Regex.IsMatch(w, "short of its breakthrough"));
    }

    [Fact]
    public void BoresABlindHoleWiderThanTwoToolsWithoutLeavingACoreInIt()
    {
        var em = Tool(CamToolType.flat, 3);
        var s = Setup(x => x.Stock = OffsetStock(5, 0, 0));
        // A 12 mm hole 6 deep in a 40 x 40 x 10 plate (its wall a cylinder of triangles).
        var wall = new List<double>();
        for (var i = 0; i < 48; i++)
        {
            var a = (i / 48.0) * Math.PI * 2;
            var b = ((i + 1) / 48.0) * Math.PI * 2;
            double[] P(double t, double z) => new[] { 20 + 6 * Math.Cos(t), 20 + 6 * Math.Sin(t), z };
            wall.AddRange(P(a, 4)); wall.AddRange(P(b, 4)); wall.AddRange(P(b, 10));
            wall.AddRange(P(a, 4)); wall.AddRange(P(b, 10)); wall.AddRange(P(a, 10));
        }
        var part = Engine.PlacePart(s, Mesh(
            Box(0, 0, 0, 40, 40, 4), Box(0, 0, 4, 40, 14, 10), Box(0, 26, 4, 40, 40, 10),
            Box(0, 14, 4, 14, 26, 10), Box(26, 14, 4, 40, 26, 10)))!;
        var cyl = new List<ModelCylinder>
        {
            new() { Name = "F1", P = new Vec3(20, 20, 0), D = new Vec3(0, 0, 1), Radius = 6, Tris = wall.Select(v => (float)v).ToArray() },
        };
        var tp = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = Op(CamOpType.bore, em, new JsonObject { ["pitch"] = 1 }),
            Tool = em,
            Cylinders = cyl,
            Picked = new List<string> { "F1" },
        });
        Assert.Empty(tp.Warnings.Where(w => Regex.IsMatch(w, "cuts into")));
        var sim = Sim(part, em, tp, 0.1);
        Assert.Equal(0, sim.Gouges);
        Assert.Equal(0, sim.RapidCuts[0]);
        // Down to the floor everywhere in the hole: a helix at the wall alone leaves a 6 mm core.
        var g = sim.Grid;
        var last = sim.Snapshots[^1].Z;
        var top = double.NegativeInfinity;
        for (var j = 0; j < g.Ny; j++)
            for (var i = 0; i < g.Nx; i++)
            {
                var dx = g.X0 + i * g.C - 20;
                var dy = g.Y0 + j * g.C - 20;
                if (Math.Sqrt(dx * dx + dy * dy) < 5.8) top = Math.Max(top, last[j * g.Nx + i]);
            }
        Assert.True(top < 4.05);
    }

    // ---------- simulation and G-code ----------

    [Fact]
    public void ReportsARapidMoveIntoTheStock()
    {
        var t = Tool(CamToolType.flat, 6);
        var s = Setup();
        var part = Engine.PlacePart(s, Mesh(Box(0, 0, 0, 20, 20, 10)))!;
        var tp = new Toolpath
        {
            Moves = new double[] { MoveKind.RAPID, -10, 10, 30, MoveKind.RAPID, -10, 10, 11, MoveKind.RAPID, 30, 10, 11 },
            Cycles = new List<CycleInfo>(),
            Clearance = 22,
            Warnings = new List<string>(),
        };
        var sim = Sim(part, t, tp);
        Assert.True(sim.RapidCuts[0] > 0);
        Assert.True(sim.Time > 0);
    }

    [Fact]
    public void WritesArcsForPointsOnACircle()
    {
        var pts = new List<double>();
        for (var i = 0; i <= 20; i++)
        {
            var a = (i / 20.0) * Math.PI * 0.8;
            pts.Add(10 * Math.Cos(a));
            pts.Add(10 * Math.Sin(a));
            pts.Add(-i * 0.05);
        }
        var arcs = new List<(bool Cw, double X, double Y, double Z, double Cx, double Cy)>();
        var lines = 0;
        Post.WriteArcs(pts.ToArray(), 0.005, (px, py, pz) => { lines++; }, (cw, px, py, pz, cx, cy) => arcs.Add((cw, px, py, pz, cx, cy)));
        Assert.Single(arcs);
        Assert.Equal(0, lines);
        Assert.False(arcs[0].Cw);
    }

    [Fact]
    public void PostsGCodeWithToolChangesArcsAndCannedCyclesPerController()
    {
        var t = Tool(CamToolType.flat, 6);
        var d = Tool(CamToolType.drill, 5, x => { x.Number = 2; x.Name = "5 mm drill"; });
        var s = Setup();
        var part = Engine.PlacePart(s, PocketPlate)!;
        var pocket = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = Op(CamOpType.pocket, t, new JsonObject { ["stepdown"] = 5 }), Tool = t, Floors = new[] { FloorTris } });
        var drill = new Toolpath
        {
            Moves = new double[] { MoveKind.RAPID, 10, 10, 32, MoveKind.CYCLE, 10, 10, 0, MoveKind.CYCLE, 20, 10, 1 },
            Cycles = new List<CycleInfo>
            {
                new() { Cycle = DrillCycle.peck, R = 23, Z = 0, Peck = 2, Dwell = 0 },
                new() { Cycle = DrillCycle.peck, R = 23, Z = 0, Peck = 2, Dwell = 0 },
            },
            Clearance = 32,
            Warnings = new List<string>(),
        };
        PostJob Job(CamController controller)
        {
            var post = CamModel.NewCamDoc(_ => "x").Post;
            post.Controller = controller;
            return new PostJob
            {
                Name = "Plate (test)",
                Units = "mm",
                Post = post,
                Setups = new List<PostSetup>
                {
                    new()
                    {
                        Name = "Setup1",
                        WorkOffset = 54,
                        Ops = new List<PostOperation>
                        {
                            new() { Name = "Pocket1", Tool = t, Rpm = 9000, Feed = 800, Plunge = 200, Toolpath = pocket },
                            new() { Name = "Drill1", Tool = d, Rpm = 2000, Feed = 200, Plunge = 150, Toolpath = drill },
                        },
                    },
                },
            };
        }
        var nl = ((char)10).ToString();
        var fanuc = Post.PostProcess(Job(CamController.fanuc));
        Assert.True(fanuc.StartsWith("%" + nl + "O1001 (Plate test)"));
        Assert.Contains("G21", fanuc);
        Assert.Contains("T1 M6", fanuc);
        Assert.Contains("T2 M6", fanuc);
        Assert.Matches("G43 Z[^ ]+ H1", fanuc);
        Assert.Matches(nl + "G[23] X", fanuc);
        Assert.Matches("G98 G83 X10[.] Y10[.] Z0[.] R23[.] Q2[.] F150", fanuc);
        Assert.Contains(nl + "X20. Y10." + nl, fanuc);
        Assert.True(fanuc.TrimEnd().EndsWith("M30" + nl + "%"));
        var grbl = Post.PostProcess(Job(CamController.grbl));
        Assert.False(Regex.IsMatch(grbl, "M6|G43|G83|^%", RegexOptions.Multiline));
        Assert.Contains("M0", grbl);
        var linux = Post.PostProcess(Job(CamController.linuxcnc));
        Assert.False(Regex.IsMatch(linux, "^O[0-9]", RegexOptions.Multiline));
        Assert.Contains("M2", linux);
        // Inches: values divided by 25.4.
        var inchJob = Job(CamController.fanuc);
        inchJob.Units = "in";
        var inch = Post.PostProcess(inchJob);
        Assert.Contains("G20", inch);
        Assert.Contains("R0.9055", inch);
        var st = Toolpaths.PathStats(pocket, 800, 200, 5000);
        Assert.True(st.Time > 0);
        H.CloseTo(10, st.ZMin, 6);
    }

    [Fact]
    public void SavesCamDataWithThePartAndOpensItAgainWithoutIdClashes()
    {
        var doc = Document.NewDocument("Plate");
        doc.Cam = CamModel.NewCamDoc(p => Document.AllocateId(doc, p));
        var setup = Setup(x => x.Id = Document.AllocateId(doc, "s"));
        var op = Op(CamOpType.face, doc.Cam.Tools[0]);
        op.Id = Document.AllocateId(doc, "op");
        setup.Ops.Add(op);
        doc.Cam.Setups.Add(setup);
        doc.NextId = 1;
        var back = Document.ParseDocument(Document.SerializeDocument(doc));
        Assert.Equal(ParametricJson.Serialize(doc.Cam), ParametricJson.Serialize(back.Cam));
        // A stale counter is moved past the CAM ids.
        var used = new HashSet<string>(back.Cam!.Tools.Select(t => t.Id));
        used.Add(back.Cam!.Setups[0].Id);
        used.Add(back.Cam!.Setups[0].Ops[0].Id);
        for (var i = 0; i < 5; i++) Assert.DoesNotContain(Document.AllocateId(back, "t"), used);
    }

    [Fact]
    public void ReadsCamDataBackAndDropsWhatIsDamaged()
    {
        var doc = CamModel.NewCamDoc(p => p + "9");
        var tool0 = (JsonObject)JsonNode.Parse(ParametricJson.Serialize(doc.Tools[0]))!;
        var raw = new JsonObject
        {
            ["tools"] = new JsonArray(
                tool0,
                new JsonObject { ["id"] = "bad", ["type"] = "laser" }),
            ["setups"] = new JsonArray(new JsonObject
            {
                ["id"] = "s1",
                ["name"] = "S",
                ["axis"] = "+Q",
                ["ops"] = new JsonArray(
                    new JsonObject { ["id"] = "o1", ["name"] = "P", ["type"] = "pocket", ["tool"] = doc.Tools[0].Id, ["faces"] = "nope" },
                    new JsonObject { ["id"] = "o2", ["name"] = "F", ["type"] = "face", ["tool"] = doc.Tools[0].Id }),
            }),
        };
        var n = CamModel.NormalizeCam(raw)!;
        Assert.Single(n.Tools);
        Assert.Equal(CamAxis.PY, n.Setups[0].Axis);
        Assert.Equal(new[] { "o2" }, n.Setups[0].Ops.Select(o => o.Id).ToArray());
        Assert.True(((FaceOp)n.Setups[0].Ops[0]).Stepover > 0);
        Assert.Null(CamModel.NormalizeCam("x"));
    }
}
