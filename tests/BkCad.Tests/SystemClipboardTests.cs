// The system clipboard half of the reference misc.js clipboard commands. The
// browser app moves objects between windows through navigator.clipboard text
// with the 'web-cad-clipboard:' prefix; in the port the editor commands reach
// the OS clipboard through the EditorApp hooks, and BkCad.Io.ClipboardJson is
// the wire format both sides agree on.

using System.Text.Json.Nodes;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Geometry;
using BkCad.Io;
using Xunit;

namespace BkCad.Tests;

public class SystemClipboardTests
{
    private readonly EditorHarness _t = new();

    private sealed class ClipboardApp : EditorApp
    {
        public ClipboardData? CopiedToSystem;
        public ClipboardData? System;

        public override void CopyToSystemClipboard(ClipboardData data) => CopiedToSystem = data;
        public override ClipboardData? ReadSystemClipboard() => System;
    }

    private static ClipboardData SampleData() => new()
    {
        BaseX = 12.5,
        BaseY = -3,
        Entities =
        {
            new LineEntity { Id = 7, Layer = "Holes", X1 = 0, Y1 = 0, X2 = 40, Y2 = 25 },
            new InsertEntity { Id = 8, Layer = "0", Name = "Hole", X = 10, Y = 10, Sx = 1, Sy = 1, Rot = 0 },
        },
        Blocks =
        {
            new Block
            {
                Name = "Hole", Bx = 0, By = 0, Description = "",
                Entities = [new CircleEntity { Id = 1, Layer = "0", Cx = 0, Cy = 0, R = 3 }],
            },
        },
        Layers = { new Layer { Name = "Holes", Color = 1, Linetype = "Continuous" } },
        Linetypes = { new Linetype { Name = "Fence", Description = "Fence", Pattern = [3, -1] } },
        TextStyles = { new TextStyle { Name = "Title", Height = 5 } },
        DimStyles = { new DimStyle { Name = "Big", TextHeight = 7, TextStyle = "Title" } },
    };

    [Fact]
    public void TheEncodedPayloadIsTheReferenceShapeAndDecodesBack()
    {
        var text = ClipboardJson.Encode(SampleData());
        Assert.StartsWith("web-cad-clipboard:", text);

        // The reference writes { base: {x, y}, entities, blocks, layers,
        // linetypes, textStyles, dimStyles } with the lowercase model fields.
        var json = JsonNode.Parse(text[ClipboardJson.Prefix.Length..])!.AsObject();
        Assert.Equal(12.5, json["base"]!["x"]!.GetValue<double>());
        Assert.Equal(-3, json["base"]!["y"]!.GetValue<double>());
        var entities = json["entities"]!.AsArray();
        Assert.Equal(2, entities.Count);
        Assert.Equal("line", entities[0]!["type"]!.GetValue<string>());
        Assert.Equal(7, entities[0]!["id"]!.GetValue<int>());
        Assert.Equal("insert", entities[1]!["type"]!.GetValue<string>());
        Assert.Equal("Hole", json["blocks"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("circle", json["blocks"]![0]!["entities"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("Holes", json["layers"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(new double[] { 3, -1 },
            json["linetypes"]![0]!["pattern"]!.AsArray().Select(v => v!.GetValue<double>()).ToArray());
        Assert.Equal(5, json["textStyles"]![0]!["height"]!.GetValue<double>());
        Assert.Equal("Title", json["dimStyles"]![0]!["textStyle"]!.GetValue<string>());

        var back = ClipboardJson.Decode(text)!;
        Assert.Equal(12.5, back.BaseX);
        Assert.Equal(-3, back.BaseY);
        Assert.Equal(2, back.Entities.Count);
        Assert.IsType<LineEntity>(back.Entities[0]);
        Assert.Equal("Hole", Assert.IsType<InsertEntity>(back.Entities[1]).Name);
        Assert.Equal(1, back.Layers.Single(l => l.Name == "Holes").Color);
        Assert.Equal(new double[] { 3, -1 }, back.Linetypes[0].Pattern);
        Assert.Equal(7, back.DimStyles[0].TextHeight);
        // Encoding what was decoded gives the same text: nothing is lost.
        Assert.Equal(text, ClipboardJson.Encode(back));
    }

    [Fact]
    public void TextThatIsNotADrawingPayloadDecodesToNothing()
    {
        Assert.Null(ClipboardJson.Decode(null));
        Assert.Null(ClipboardJson.Decode("hello"));
        Assert.Null(ClipboardJson.Decode("web-cad-clipboard:"));
        Assert.Null(ClipboardJson.Decode("web-cad-clipboard:{oops"));
        Assert.Null(ClipboardJson.Decode("other-prefix:{\"entities\":[]}"));
    }

    [Fact]
    public async Task CopyAlsoOffersTheObjectsToTheSystemClipboard()
    {
        var app = new ClipboardApp();
        _t.Editor.App = app;
        _t.Drawing.Transaction("Setup", () =>
            _t.Drawing.Add(new LineEntity { Layer = "0", X1 = 0, Y1 = 0, X2 = 10, Y2 = 5 }));
        _t.Editor.SetSelection(_t.Drawing.Entities.Select(e => e.Id));
        await _t.Type("COPYCLIP");

        Assert.NotNull(app.Clipboard);
        Assert.Same(app.Clipboard, app.CopiedToSystem);
        Assert.Single(app.CopiedToSystem!.Entities);
    }

    [Fact]
    public async Task PastePrefersTheSystemClipboard()
    {
        var app = new ClipboardApp
        {
            // Something older in the in-app clipboard; the system one wins.
            Clipboard = new ClipboardData
            {
                Entities = { new LineEntity { Layer = "0", X1 = 0, Y1 = 0, X2 = 1, Y2 = 0 } },
            },
        };
        _t.Editor.App = app;
        app.System = ClipboardJson.Decode(ClipboardJson.Encode(new ClipboardData
        {
            BaseX = 0,
            BaseY = 0,
            Entities = { new CircleEntity { Layer = "0", Cx = 5, Cy = 5, R = 2 } },
        }));

        await _t.Type("PASTECLIP");
        await _t.Type("0,0");

        var circle = Assert.IsType<CircleEntity>(Assert.Single(_t.Drawing.Entities));
        Assert.Equal(5, circle.Cx);
        Assert.Equal(5, circle.Cy);
    }

    [Fact]
    public async Task PasteFallsBackToTheInAppClipboardWhenTheSystemOneIsNotADrawingPayload()
    {
        var app = new ClipboardApp
        {
            Clipboard = new ClipboardData
            {
                Entities = { new LineEntity { Layer = "0", X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 } },
            },
            System = ClipboardJson.Decode("web-cad-clipboard:{\"entities\":[]}"),
        };
        _t.Editor.App = app;

        await _t.Type("PASTECLIP");
        await _t.Type("3,4");

        // The system payload decodes (to an empty set), so like the reference it
        // is used and the paste reports that there is nothing to paste.
        Assert.Empty(_t.Drawing.Entities);
        Assert.Contains(_t.Logs, l => l.Text == "The clipboard has no drawing objects.");

        app.System = ClipboardJson.Decode("just text");
        await _t.Type("PASTECLIP");
        await _t.Type("3,4");
        var line = Assert.IsType<LineEntity>(Assert.Single(_t.Drawing.Entities));
        Assert.Equal(3, line.X1);
        Assert.Equal(4, line.Y1);
    }
}
