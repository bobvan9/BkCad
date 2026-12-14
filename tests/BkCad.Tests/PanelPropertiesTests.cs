// Ported from reference/everything/src/cad/tests/properties-fields.test.js,
// properties-select.test.js and properties-docswitch.test.js (AGPL-3.0-only).
//
// The properties palette's edit rules headlessly: value validation, the
// select() builder, and commits that stay with the drawing they were made
// for after the active drawing changed.

using BkCad.Core;
using BkCad.Editor.Panels;
using Xunit;

namespace BkCad.Tests;

public class PropertiesPanelTests
{
    private sealed class FakeHost : IPropertiesHost
    {
        public Drawing? ActiveDrawing { get; set; }
        public IReadOnlySet<int> Selection { get; set; } = new HashSet<int>();
        public (double Cx, double Cy, double Width, double Height, double Scale) View { get; set; } = (0, 0, 1000, 800, 4);
        public List<(string Key, object? Value)> Current { get; } = new();
        public List<string> CurrentLayerCalls { get; } = new();

        public void ApplyCurrentProperty(string key, object? value) => Current.Add((key, value));
        public void SetCurrentLayer(string name) => CurrentLayerCalls.Add(name);
    }

    private static (Drawing Doc, int Id, PropertiesModel Model, FakeHost Host) Palette(Entity ent)
    {
        var d = new Drawing();
        int id = 0;
        d.Transaction("add", () => id = d.Add(ent).Id);
        var host = new FakeHost { ActiveDrawing = d, Selection = new HashSet<int> { id } };
        return (d, id, new PropertiesModel(host), host);
    }

    private static TextEditControl Edit(PropertiesPanelState state, string key) =>
        Assert.IsType<TextEditControl>(
            state.Sections.SelectMany(s => s.Rows).First(r => r.Control.Key == key).Control);

    [Fact]
    public void LimitsTheTextObliquingAngleTo85Degrees()
    {
        var (d, id, model, _) = Palette(new TextEntity
        {
            X = 0, Y = 0, H = 2.5, Rot = 0, Value = "A", Style = "Standard",
            Halign = "left", Valign = "baseline", WidthFactor = 1, Oblique = 0,
        });
        var inp = Edit(model.Render(), "prop:Obliquing");
        Assert.False(inp.Commit("90"));
        Assert.Equal(0, ((TextEntity)d.Get(id)!).Oblique);
        Assert.False(inp.Commit("-95"));
        Assert.Equal(0, ((TextEntity)d.Get(id)!).Oblique);
        Assert.True(inp.Commit("30"));
        Assert.True(Math.Abs(((TextEntity)d.Get(id)!).Oblique - Math.PI / 6) <= 1e-12);
    }

    [Fact]
    public void ShowsAValueTheListLacksInsteadOfTheFirstEntry()
    {
        // A hatch imported with an AutoCAD pattern the library does not have.
        var changes = new List<object?>();
        var sel = SelectControl.Build(HatchPattern.Names(), "ANSI31", v => changes.Add(v));
        Assert.Equal("ANSI31", sel.Options[0].Value);
        Assert.Equal("ANSI31", sel.Options[sel.SelectedIndex].Value);
        sel.Choose(sel.Options.FindIndex(o => (string)o.Value! == "CROSS"));
        Assert.Equal(["CROSS"], changes);
    }

    [Fact]
    public void KeepsKnownValuesAndVariesAsTheyWere()
    {
        Assert.Equal(2, SelectControl.Build(["A", "B"], "B", _ => { }).Options.Count);
        var varies = SelectControl.Build(["A", "B"], null, _ => { });
        Assert.Equal(["Varies", "A", "B"], varies.Options.Select(o => o.Label));
    }

    [Fact]
    public void CommitsAPendingEditToTheDrawingItWasMadeIn()
    {
        var a = new Drawing();
        var b = new Drawing();
        int c = 0, l = 0;
        a.Transaction("add", () => c = a.Add(new CircleEntity { Layer = "0", Cx = 0, Cy = 0, R = 5 }).Id);
        b.Transaction("add", () => l = b.Add(new LineEntity { Layer = "0", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 }).Id);
        Assert.Equal(l, c); // ids restart at 1 in every drawing
        var host = new FakeHost { ActiveDrawing = a, Selection = new HashSet<int> { c } };
        var p = new PropertiesModel(host);
        var radius = Edit(p.Render(), "prop:Radius");

        host.ActiveDrawing = b; // e.g. an import finished in the background and was activated
        host.Selection = new HashSet<int>();
        p.Render();
        Assert.True(radius.Commit("42"));
        Assert.Equal(42, ((CircleEntity)a.Get(c)!).R);
        var line = (LineEntity)b.Get(l)!;
        Assert.Equal((0.0, 0.0, 10.0, 0.0), (line.X1, line.Y1, line.X2, line.Y2));
    }

    [Fact]
    public void ShowsTheNewDrawingEvenWhileAFieldFromTheOldOneIsOpen()
    {
        var a = new Drawing();
        var b = new Drawing();
        a.Transaction("add", () => a.Add(new CircleEntity { Layer = "0", Cx = 0, Cy = 0, R = 5 }));
        var host = new FakeHost { ActiveDrawing = a, Selection = new HashSet<int> { 1 } };
        var p = new PropertiesModel(host);
        p.Render();
        host.ActiveDrawing = b;
        host.Selection = new HashSet<int>();
        var state = p.Render();
        Assert.DoesNotContain(state.Sections.SelectMany(s => s.Rows), r => r.Control.Key == "prop:Radius");
        Assert.Equal("No selection", state.TypeOptions[0].Label);
    }
}
