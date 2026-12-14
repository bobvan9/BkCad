// Ported from reference/everything/src/cad/tests/zoom-extents.test.js.
// ZoomExtents keeps the drawing clear of the floating command line and
// navigation bar insets (editor/editor.js, render/camera.js).

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using BkCad.Rendering;
using CadEditor = BkCad.Editor.Editor;

namespace BkCad.Tests;

public class ZoomExtentsTests
{
    private sealed class StubUi : EditorUi
    {
        public (double Left, double Top, double Right, double Bottom)? Insets;
        public override (double Left, double Top, double Right, double Bottom)? ViewInsets() => Insets;
    }

    private sealed class StubOverlay : IOverlayPainter
    {
        public void Draw(OverlayState state) { }
    }

    private static (CadEditor Ed, Camera Cam) Setup((double Left, double Top, double Right, double Bottom)? insets)
    {
        var drawing = new Drawing();
        var index = new SpatialIndex(drawing);
        var sub = drawing.On(index.ApplyChange);
        GC.KeepAlive(sub);
        var camera = new Camera();
        camera.SetSize(1000, 800);
        var ui = new StubUi { Insets = insets };
        var ed = new CadEditor(new EditorRenderer(), camera, new StubOverlay(), ui, CommandRegistry.BuildRegistry());
        ed.Attach(new EditorDoc { Drawing = drawing, Index = index });
        drawing.Transaction("Box", () =>
            drawing.Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 100, Y2 = 100 }));
        return (ed, camera);
    }

    [Fact]
    public void KeepsTheDrawingClearOfTheCommandLineAndNavigationBar()
    {
        (double, double, double, double) insets = (0, 0, 50, 60);
        var (ed, camera) = Setup(insets);
        ed.ZoomExtents();
        var lo = camera.ToScreen(0, 0);
        var hi = camera.ToScreen(100, 100);
        // Screen y grows downwards: (0,0) is the bottom left corner of the line's box.
        Assert.True(lo.Y <= 800 - insets.Item4);
        Assert.True(hi.X <= 1000 - insets.Item3);
        Assert.True(hi.Y >= 0);
        Assert.True(lo.X >= 0);
    }

    [Fact]
    public void FillsTheWholeViewWithoutInsets()
    {
        var (ed, camera) = Setup(null);
        ed.ZoomExtents();
        var lo = camera.ToScreen(0, 0);
        Assert.True(lo.Y > 800 - 60);
    }
}
