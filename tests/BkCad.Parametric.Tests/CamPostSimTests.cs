// Ported from reference/everything/src/parametric/tests/cam-post-sim.test.ts (AGPL-3.0-only).
// Post processor, simulation and CAM data edge cases.

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BkCad.Parametric.Cam;
using BkCad.Parametric.Model;
using CamModel = BkCad.Parametric.Model.Cam;

namespace BkCad.Parametric.Tests;

public class CamPostSimTests
{
    private static CamTool Tool(Action<CamTool>? extra = null)
    {
        var t = new CamTool
        {
            Id = "tt", Number = 1, Name = "tool", Type = CamToolType.flat, Diameter = 6, FluteLength = 30, Flutes = 2,
            Rpm = 10000, Feed = 1000, Plunge = 300, Coolant = true,
        };
        extra?.Invoke(t);
        return t;
    }

    private static Toolpath Path(double[] m, double clearance = 20) => new()
    {
        Moves = m, Cycles = new List<CycleInfo>(), Clearance = clearance, Warnings = new List<string>(),
    };

    private static PostJob Job(List<PostSetup> setups, Action<CamPost>? extra = null, string units = "mm")
    {
        var post = CamModel.NewCamDoc(_ => "x").Post;
        extra?.Invoke(post);
        return new PostJob { Name = "Part", Units = units, Post = post, Setups = setups };
    }

    private static PostOperation Op(string name, CamTool tool, Toolpath tp) => new()
    {
        Name = name, Tool = tool, Rpm = 1000, Feed = 500, Plunge = 100, Toolpath = tp,
    };

    private static PostSetup S(string name, double workOffset, params PostOperation[] ops) => new()
    {
        Name = name, WorkOffset = workOffset, Ops = ops.ToList(),
    };

    private static Box3 Stock() => new() { Min = new Vec3(0, 0, 0), Max = new Vec3(40, 40, 10) };

    // ---------- post processor ----------

    [Fact]
    public void PositionsTheToolAgainInANewSetupThatKeepsTheTool()
    {
        var t = Tool();
        var tp = Path(new double[] { MoveKind.RAPID, 10, 10, 20, MoveKind.RAPID, 10, 10, 2, MoveKind.FEED, 10, 10, -1, MoveKind.RAPID, 10, 10, 20 });
        var code = Post.PostProcess(Job(new List<PostSetup>
        {
            S("Setup1", 54, Op("A", t, tp)),
            S("Setup2", 55, Op("B", t, tp)),
        }));
        var second = code.Substring(code.IndexOf("G55", StringComparison.Ordinal));
        Assert.Matches("X10[.] Y10[.]", second);
        Assert.Matches("Z20[.]", second);
        Assert.DoesNotContain("M0", code);
        // The same work offset: a stop to turn the part, then the tool comes back to it.
        var same = Post.PostProcess(Job(new List<PostSetup>
        {
            S("Setup1", 54, Op("A", t, tp)),
            S("Setup2", 54, Op("B", t, tp)),
        }));
        var after = same.Substring(same.IndexOf("(Setup2)", StringComparison.Ordinal));
        Assert.Matches("""^[(]Setup2[)]\n[(]B[)]\nM9\nM5\nG28 G91 Z0[.]\nG90\n[(]Set up the part for Setup2[)]\nM0\nS1000 M3\nG54\nM8\nG0 X10[.] Y10[.]\nG43 Z20[.] H1\n""", after);
        // One stop for both the part and the tool.
        var grbl = Post.PostProcess(Job(new List<PostSetup>
        {
            S("Setup1", 54, Op("A", t, tp)),
            S("Setup2", 54, Op("B", Tool(x => x.Number = 2), tp)),
        }, p => p.Controller = CamController.grbl));
        Assert.Equal(1, Regex.Matches(grbl, "^M0$", RegexOptions.Multiline).Count);
    }

    [Fact]
    public void AppliesTheToolLengthOffsetAfterAnOperationWithoutMoves()
    {
        var t = Tool();
        var empty = Path(Array.Empty<double>());
        var tp = Path(new double[] { MoveKind.RAPID, 10, 10, 20, MoveKind.RAPID, 10, 10, 2, MoveKind.FEED, 10, 10, -1, MoveKind.RAPID, 10, 10, 20 });
        var code = Post.PostProcess(Job(new List<PostSetup>
        {
            S("S", 54, Op("A", t, empty), Op("B", t, tp)),
        }));
        Assert.Matches("""[(]B[)]\nT1 M6\nS1000 M3\nG54\nM8\nG0 X10[.] Y10[.]\nG43 Z20[.] H1\n""", code);
        Assert.DoesNotContain("(A)", code);
    }

    [Fact]
    public void NeverWritesAnArcThatEndsWhereItStarts()
    {
        // A tiny arc on a 0.1 mm radius, shorter than the output resolution.
        var m = new List<double> { MoveKind.RAPID, 5.1, 5, 20, MoveKind.FEED, 5.1, 5, -1 };
        for (var i = 1; i <= 4; i++) m.AddRange(new double[] { MoveKind.FEED, 5 + 0.1 * Math.Cos(i * 1e-3), 5 + 0.1 * Math.Sin(i * 1e-3), -1 });
        m.AddRange(new double[] { MoveKind.FEED, 0, 0, -1 });
        foreach (var units in new[] { "mm", "in" })
        {
            var code = Post.PostProcess(Job(new List<PostSetup>
            {
                S("S", 54, Op("A", Tool(), Path(m.ToArray()))),
            }, null, units));
            Assert.DoesNotMatch("G[23] ", code);
        }
    }

    [Fact]
    public void WritesDwellsInTheUnitsOfEachController()
    {
        var tp = new Toolpath
        {
            Moves = new double[] { MoveKind.RAPID, 5, 5, 20, MoveKind.RAPID, 5, 5, 2, MoveKind.CYCLE, 5, 5, 0 },
            Cycles = new List<CycleInfo> { new() { Cycle = DrillCycle.peck, R = 2, Z = -6, Peck = 2, Dwell = 0.5 } },
            Clearance = 20,
            Warnings = new List<string>(),
        };
        string Dwell(CamController controller) => Regex.Match(Post.PostProcess(Job(new List<PostSetup>
        {
            S("S", 54, Op("D", Tool(), tp)),
        }, p => p.Controller = controller)), "G4 .*").Value;
        Assert.Equal("G4 X0.50", Dwell(CamController.fanuc));
        Assert.Equal("G4 P500", Dwell(CamController.haas));
        Assert.Equal("G4 P0.50", Dwell(CamController.linuxcnc));
        Assert.Equal("G4 P0.50", Dwell(CamController.grbl));
    }

    [Fact]
    public void KeepsLineNumbersWithinFiveDigits()
    {
        var m = new List<double> { MoveKind.RAPID, 0, 0, 20 };
        for (var i = 0; i < 12000; i++) m.AddRange(new double[] { MoveKind.FEED, i % 2 != 0 ? 10 : 0, i * 0.01, -1 });
        var code = Post.PostProcess(Job(new List<PostSetup>
        {
            S("S", 54, Op("A", Tool(), Path(m.ToArray()))),
        }, p => { p.LineNumbers = true; p.Arcs = false; }));
        var ns = Regex.Matches(code, "^N([0-9]+) ", RegexOptions.Multiline)
            .Select(x => double.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        Assert.True(ns.Count > 12000);
        Assert.True(ns.Max() <= 99999);
    }

    // ---------- simulation ----------

    [Fact]
    public void CountsARapidMoveThroughTheStockOnce()
    {
        var sim = Simulator.Simulate(new SimInput
        {
            Stock = Stock(),
            Part = new TriIndex(Array.Empty<double>()),
            RapidFeed = 5000,
            Steps = new List<SimStep>
            {
                new() { Tool = Tool(), Feed = 1000, Plunge = 300, Toolpath = Path(new double[] { MoveKind.RAPID, -10, 20, 5, MoveKind.RAPID, 50, 20, 5 }) },
            },
        });
        Assert.Equal(1, sim.RapidCuts[0]);
        // A slot 8 mm deep with 3 mm flutes: one feed move, one warning.
        var deep = Simulator.Simulate(new SimInput
        {
            Stock = Stock(),
            Part = new TriIndex(Array.Empty<double>()),
            RapidFeed = 5000,
            Steps = new List<SimStep>
            {
                new() { Tool = Tool(x => x.FluteLength = 3), Feed = 1000, Plunge = 300, Toolpath = Path(new double[] { MoveKind.RAPID, -10, 20, 20, MoveKind.RAPID, -10, 20, 2, MoveKind.FEED, 50, 20, 2 }) },
            },
        });
        Assert.Equal(1, deep.ShankHits[0]);
        Assert.Equal(0, deep.RapidCuts[0]);
    }

    [Fact]
    public void DoesNotCountMaterialRemovedBelowTheBottomOfTheStock()
    {
        var sim = Simulator.Simulate(new SimInput
        {
            Stock = Stock(),
            Part = new TriIndex(Array.Empty<double>()),
            RapidFeed = 5000,
            Cell = 0.5,
            Steps = new List<SimStep>
            {
                new() { Tool = Tool(), Feed = 1000, Plunge = 300, Toolpath = Path(new double[] { MoveKind.RAPID, 20, 20, 20, MoveKind.PLUNGE, 20, 20, -5 }) },
            },
        });
        // A 6 mm hole through 10 mm of stock.
        Assert.True(sim.Removed < Math.PI * 9 * 10 * 1.2);
        Assert.True(sim.Snapshots[^1].Z.Min() >= 0);
    }

    [Fact]
    public void StartsEachStepOnTheTimelineWhereItsToolStarts()
    {
        var a = Path(new double[] { MoveKind.RAPID, 0, 0, 20, MoveKind.RAPID, 0, 0, 12 });
        var b = Path(new double[] { MoveKind.RAPID, 30, 30, 20, MoveKind.RAPID, 30, 30, 12 });
        var sim = Simulator.Simulate(new SimInput
        {
            Stock = Stock(),
            Part = new TriIndex(Array.Empty<double>()),
            RapidFeed = 5000,
            Steps = new List<SimStep>
            {
                new() { Tool = Tool(), Feed = 1000, Plunge = 300, Toolpath = a },
                new() { Tool = Tool(x => x.Number = 2), Feed = 1000, Plunge = 300, Toolpath = b },
            },
        });
        var tl = sim.Timeline;
        var firstOfB = -1;
        for (var i = 0; i < tl.Length / 6; i++) if (tl[i * 6 + 4] == 1) { firstOfB = i; break; }
        Assert.True(firstOfB >= 0);
        Assert.Equal(new float[] { 30, 30, 20 }, new[] { tl[firstOfB * 6], tl[firstOfB * 6 + 1], tl[firstOfB * 6 + 2] });
    }

    // ---------- CAM data from files ----------

    [Fact]
    public void DropsFeedsAndSpeedsThatAreNotNumbers()
    {
        var doc = CamModel.NewCamDoc(p => p + "9");
        var raw = new JsonObject
        {
            ["setups"] = new JsonArray(new JsonObject
            {
                ["id"] = "s1",
                ["ops"] = new JsonArray(new JsonObject
                {
                    ["id"] = "o1", ["name"] = "F", ["type"] = "face", ["tool"] = doc.Tools[0].Id,
                    ["feed"] = "fast", ["rpm"] = -5, ["pattern"] = "x",
                }),
            }),
        };
        var n = CamModel.NormalizeCam(raw)!;
        var o = n.Setups[0].Ops[0];
        Assert.Null(o.Feed);
        Assert.Null(o.Rpm);
    }

    [Fact]
    public void RepairsSettingsOfTheWrongKindWithTheDefaults()
    {
        var doc = CamModel.NewCamDoc(p => p + "9");
        var t = doc.Tools[0];
        var toolJson = (JsonObject)JsonNode.Parse(ParametricJson.Serialize(t))!;
        toolJson["number"] = 2.6;
        toolJson["cornerRadius"] = "big";
        toolJson["tipAngle"] = 0;
        var raw = new JsonObject
        {
            ["tools"] = new JsonArray(toolJson),
            ["setups"] = new JsonArray(new JsonObject
            {
                ["id"] = "s1",
                ["ops"] = new JsonArray(
                    new JsonObject { ["id"] = "o1", ["name"] = "C", ["type"] = "contour", ["tool"] = t.Id, ["tabs"] = null, ["direction"] = "sideways", ["stepdown"] = 0 },
                    new JsonObject { ["id"] = "o2", ["name"] = "P", ["type"] = "pocket", ["tool"] = t.Id, ["faces"] = new JsonArray(), ["pattern"] = "spiral", ["entry"] = 7, ["stepover"] = -1, ["suppressed"] = 1 },
                    new JsonObject { ["id"] = "o3", ["name"] = "D", ["type"] = "drill", ["tool"] = t.Id, ["holes"] = new JsonArray(), ["cycle"] = "bore", ["tipThrough"] = "yes" }),
            }),
        };
        var n = CamModel.NormalizeCam(raw)!;
        Assert.Equal(3, n.Tools[0].Number);
        Assert.Null(n.Tools[0].CornerRadius);
        Assert.Null(n.Tools[0].TipAngle);
        var c = Assert.IsType<ContourOp>(n.Setups[0].Ops[0]);
        var p = Assert.IsType<PocketOp>(n.Setups[0].Ops[1]);
        var d = Assert.IsType<DrillOp>(n.Setups[0].Ops[2]);
        Assert.Equal(0, c.Tabs.Count);
        Assert.Equal(6, c.Tabs.Width);
        Assert.Equal(1.5, c.Tabs.Height);
        Assert.Equal(CamDirection.climb, c.Direction);
        Assert.True(c.Stepdown > 0);
        Assert.Equal(ClearingPattern.offset, p.Pattern);
        Assert.Equal(EntryKind.helix, p.Entry);
        Assert.Equal(true, p.Suppressed);
        Assert.True(p.Stepover > 0);
        Assert.Equal(DrillCycle.peck, d.Cycle);
        Assert.True(d.TipThrough);
        // Good data is kept as it is.
        Assert.Equal(ParametricJson.Serialize(n), ParametricJson.Serialize(CamModel.NormalizeCam(JsonNode.Parse(ParametricJson.Serialize(n)))!));
    }
}
