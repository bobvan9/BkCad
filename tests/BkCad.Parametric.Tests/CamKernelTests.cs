// Ported from reference/everything/src/parametric/tests/cam-kernel.test.ts (AGPL-3.0-only).
// CAM on parts built by the real OpenCascade kernel: every kind of operation
// on the example parts, simulated together, without gouges or rapid moves
// through the stock, and the holes found and drilled.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.App;
using BkCad.Parametric.Cam;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using CamModel = BkCad.Parametric.Model.Cam;

namespace BkCad.Parametric.Tests;

public class CamKernelTests
{
    private sealed class Built
    {
        public float[] Tris { get; set; } = Array.Empty<float>();
        public List<ModelCylinder> Cylinders { get; set; } = new();
        public List<FaceInfo> Faces { get; set; } = new();
    }

    private static Built Build(PartDocument doc)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest { Features = doc.Features, UpTo = doc.Features.Count, Blobs = new(), Quality = 1 });
        Assert.All(res.Status, s => Assert.True(s.Ok));
        var tris = Engine.StlTriangles(b.ExportStl(2));
        // The hole candidates, as the interface collects them from the shown mesh.
        var m = res.Mesh!;
        var cylinders = new List<ModelCylinder>();
        for (var i = 0; i < res.Faces.Count; i++)
        {
            var f = res.Faces[i];
            if (f.Type != "cylinder" || f.Axis == null || f.Radius == null || f.Radius == 0) continue;
            var t = new List<float>();
            for (var k = 0; k < m.Indices.Length; k += 3)
            {
                if ((int)Js.Round(m.VertexFace[m.Indices[k]]) != i) continue;
                for (var q = 0; q < 3; q++)
                {
                    var v = (int)(m.Indices[k + q] * 3);
                    t.Add(m.Positions[v]);
                    t.Add(m.Positions[v + 1]);
                    t.Add(m.Positions[v + 2]);
                }
            }
            cylinders.Add(new ModelCylinder { Name = f.Name, P = f.Axis.P, D = f.Axis.D, Radius = f.Radius.Value, Tris = t.ToArray() });
        }
        return new Built { Tris = tris, Cylinders = cylinders, Faces = res.Faces };
    }

    private static CamSetup Setup(Action<CamSetup>? extra = null)
    {
        var s = new CamSetup
        {
            Id = "s", Name = "Setup1", Axis = CamAxis.PY, Rotation = 0, Origin = CamOrigin.topCenter,
            Stock = new CamStock { Mode = CamStockMode.offset, Side = 2, Top = 1, Bottom = 2, Size = new double[3] },
            Clearance = 10, Retract = 3, WorkOffset = 54,
        };
        extra?.Invoke(s);
        return s;
    }

    private static CamOperation OpOf(CamOpType type, CamTool tool, JsonObject? extra = null)
    {
        var o = CamModel.OpDefaults(type, tool.Diameter);
        o["id"] = type.ToString();
        o["name"] = type.ToString();
        o["type"] = type.ToString();
        o["tool"] = tool.Id;
        if (extra != null) foreach (var kv in extra) o[kv.Key] = kv.Value?.DeepClone();
        return CamModel.ParseOp(o);
    }

    [Fact]
    public void MachinesTheFlangeFaceRoughFinishDrillAndContourWithoutGouges()
    {
        var built = Build(Examples.FlangeExample());
        var s = Setup();
        var part = Engine.PlacePart(s, built.Tris)!;
        var cam = CamModel.NewCamDoc(p => p + "x");
        var em12 = cam.Tools[0];
        var em6 = cam.Tools[1];
        var ball6 = cam.Tools[3];
        var src = cam.Tools[6];
        var drill7 = new CamTool
        {
            Id = src.Id, Number = src.Number, Name = "7 mm drill", Type = src.Type, Diameter = 7,
            CornerRadius = src.CornerRadius, TipAngle = src.TipAngle, FluteLength = src.FluteLength, Flutes = src.Flutes,
            Rpm = src.Rpm, Feed = src.Feed, Plunge = src.Plunge, Coolant = src.Coolant,
        };
        var plan = new (CamOpType Type, CamTool Tool, JsonObject? Extra)[]
        {
            (CamOpType.face, em12, null),
            (CamOpType.rough, em6, null),
            (CamOpType.waterline, ball6, new JsonObject { ["stepdown"] = 1 }),
            (CamOpType.parallel, ball6, new JsonObject { ["stepover"] = 1 }),
            (CamOpType.drill, drill7, null),
            (CamOpType.contour, em6, null),
        };
        var steps = new List<SimStep>();
        foreach (var (type, tool, extra) in plan)
        {
            var tp = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = OpOf(type, tool, extra), Tool = tool, Cylinders = built.Cylinders });
            Assert.Empty(tp.Warnings.Where(w => Regex.IsMatch(w, "cuts into")));
            Assert.True(tp.Moves.Length > 0);
            steps.Add(new SimStep { Toolpath = tp, Tool = tool, Feed = tool.Feed, Plunge = tool.Plunge });
        }
        // The six bolt holes, drilled through.
        var drill = steps[4].Toolpath;
        Assert.Equal(6, drill.Cycles.Count);
        Assert.Equal(6, Enumerable.Range(0, drill.Moves.Length / 4).Count(i => (int)drill.Moves[i * 4] == MoveKind.CYCLE));
        foreach (var c in drill.Cycles) Assert.True(c.Z < part.Frame.Part.Min[2]);
        var sim = Simulator.Simulate(new SimInput { Stock = part.Frame.Stock, Part = part.Index, Steps = steps, RapidFeed = 5000 });
        Assert.Equal(0, sim.Gouges);
        Assert.Equal(new[] { 0, 0, 0, 0, 0, 0 }, sim.RapidCuts);
        Assert.True(sim.Removed > 0);
        // G-code for the whole program.
        var code = Post.PostProcess(new PostJob
        {
            Name = "Pipe Flange",
            Units = "mm",
            Post = cam.Post,
            Setups = new List<PostSetup>
            {
                new()
                {
                    Name = "Setup1",
                    WorkOffset = 54,
                    Ops = steps.Select((st, i) => new PostOperation
                    {
                        Name = $"Op{i + 1}", Tool = st.Tool, Rpm = st.Tool.Rpm, Feed = st.Feed, Plunge = st.Plunge, Toolpath = st.Toolpath,
                    }).ToList(),
                },
            },
        });
        var nl = ((char)10).ToString();
        Assert.Contains("G83", code);
        Assert.Matches(nl + "G[23] ", code);
        Assert.True(code.Split('\n').Length > 1000);
    }

    [Fact]
    public void MachinesTheBracketFromTheTopThenItsOtherSideInASecondSetup()
    {
        var built = Build(Examples.BracketExample());
        var cam = CamModel.NewCamDoc(p => p + "x");
        var em6 = cam.Tools[1];
        var setups = new[]
        {
            Setup(),
            Setup(x => { x.Axis = CamAxis.NY; x.Origin = CamOrigin.topFrontLeft; }),
            Setup(x => { x.Axis = CamAxis.PZ; x.Rotation = 90; }),
        };
        foreach (var s in setups)
        {
            var part = Engine.PlacePart(s, built.Tris)!;
            var steps = new List<SimStep>();
            foreach (var type in new[] { CamOpType.rough, CamOpType.contour })
            {
                var tp = Engine.GenerateFor(part, new GenerateJob { Setup = s, Op = OpOf(type, em6), Tool = em6, Cylinders = built.Cylinders });
                Assert.Empty(tp.Warnings.Where(w => Regex.IsMatch(w, "cuts into")));
                steps.Add(new SimStep { Toolpath = tp, Tool = em6, Feed = em6.Feed, Plunge = em6.Plunge });
            }
            var sim = Simulator.Simulate(new SimInput { Stock = part.Frame.Stock, Part = part.Index, Steps = steps, RapidFeed = 5000 });
            Assert.Equal(0, sim.Gouges);
            Assert.Equal(new[] { 0, 0 }, sim.RapidCuts);
        }
    }

    [Fact]
    public void PocketsAPickedFloorAndBoresTheCounterboresOfTheBracket()
    {
        var built = Build(Examples.BracketExample());
        var s = Setup(x => x.Origin = CamOrigin.topFrontLeft);
        var part = Engine.PlacePart(s, built.Tris)!;
        var cam = CamModel.NewCamDoc(p => p + "x");
        var em3 = cam.Tools[2];
        // The counterbores (11 mm) are larger than a 3 mm end mill; the 6 mm holes too.
        var cb = built.Faces.Where(f => f.Type == "cylinder" && Math.Abs((f.Radius ?? 0) - 5.5) < 1e-6).Select(f => f.Name).ToList();
        Assert.True(cb.Count >= 2);
        var holes = new JsonArray();
        foreach (var name in cb)
        {
            holes.Add(new JsonObject
            {
                ["face"] = new JsonObject
                {
                    ["name"] = name,
                    ["sig"] = new JsonObject { ["type"] = "cylinder", ["c"] = new JsonArray(0, 0, 0), ["area"] = 0 },
                },
            });
        }
        var bore = Engine.GenerateFor(part, new GenerateJob
        {
            Setup = s,
            Op = OpOf(CamOpType.bore, em3, new JsonObject { ["holes"] = holes }),
            Tool = em3,
            Cylinders = built.Cylinders,
            Picked = cb,
        });
        Assert.Empty(bore.Warnings.Where(w => Regex.IsMatch(w, "cuts into")));
        var sim = Simulator.Simulate(new SimInput
        {
            Stock = part.Frame.Stock,
            Part = part.Index,
            Steps = new List<SimStep> { new() { Toolpath = bore, Tool = em3, Feed = em3.Feed, Plunge = em3.Plunge } },
            RapidFeed = 5000,
        });
        Assert.Equal(0, sim.Gouges);
        Assert.True(sim.Removed > 2 * Math.PI * 5.5 * 5.5 * 3 * 0.8);
    }
}
