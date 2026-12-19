// Ported from reference/everything/src/cad/tests/editor-edge-cases.test.js (AGPL-3.0-only).
//
// Edge cases of commands, prompts and grips (degenerate picks, extreme
// counts, state after cancel), driven headlessly like CommandsTests.
//
// The reference's CUTCLIP test waits on an async navigator.clipboard write;
// the ported CUTCLIP copies synchronously (ClipboardData on the app), so
// there is no await seam to switch drawings across. The draw-order test for
// that seam is omitted; the switch guard in RunCutClip remains as parity code.

using BkCad.Core;
using BkCad.Editor;
using Xunit;

namespace BkCad.Tests;

public class EditorEdgeCasesTests
{
    private readonly EditorHarness _t = new();

    private static void Close(double expected, double actual, double eps = 0.005) =>
        Assert.True(Math.Abs(expected - actual) <= eps, $"Expected {expected}, got {actual}");

    private static readonly string TooMany = "That array would create too many objects (limit 200,000).";

    private Entity Add(Entity e) => _t.Add(e);

    private static HatchEntity Fill(double x, double y, int color)
    {
        List<double> Square(double sx, double sy) => new()
        {
            sx, sy, 0, sx + 10, sy, 0, sx + 10, sy + 10, 0, sx, sy + 10, 0,
        };
        return new HatchEntity
        {
            Loops = [Square(x, y)], Pattern = "SOLID", Scale = 1, Angle = 0, Color = color,
        };
    }

    private int[] Colors() => _t.All().Select(e => e.Color).ToArray();

    private void MouseEvent(string type, double x, double y, bool shift = false)
    {
        var s = _t.Camera.ToScreen(x, y);
        var e = new PointerInfo { Sx = s.X, Sy = s.Y, PointerId = 1, PointerType = "mouse", ShiftKey = shift };
        switch (type)
        {
            case "move": _t.Editor.PointerMove(e); break;
            case "down": _t.Editor.PointerDown(e); break;
            case "up": _t.Editor.PointerUp(e); break;
            case "dblclick": _t.Editor.DoubleClick(e); break;
        }
    }

    private async Task Click(double x, double y, bool shift = false)
    {
        MouseEvent("move", x, y, shift);
        MouseEvent("down", x, y, shift);
        MouseEvent("up", x, y, shift);
        await _t.Flush();
    }

    private void Touch(string type, int id, double sx, double sy)
    {
        var e = new PointerInfo { PointerId = id, PointerType = "touch", Sx = sx, Sy = sy };
        switch (type)
        {
            case "down": _t.Editor.PointerDown(e); break;
            case "move": _t.Editor.PointerMove(e); break;
            case "up": _t.Editor.PointerUp(e); break;
            case "cancel": _t.Editor.PointerCancel(e); break;
        }
    }

    [Fact]
    public async Task AlignAsksAgainForASecondPointOnTheFirstInsteadOfScalingByZeroOrInfinity()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        Add(new CircleEntity { Cx = 5, Cy = 0, R = 2 });
        _t.Editor.SetSelection([1, 2]);
        await _t.Type("ALIGN", "0,0", "5,5", "0,0");
        Assert.Equal(("error", "The second source point must differ from the first."), _t.Logs[^1]);
        await _t.Type("10,0", "5,5");
        Assert.Equal(("error", "The second destination point must differ from the first."), _t.Logs[^1]);
        await _t.Type("5,25", "Y");
        Assert.False(_t.Editor.Busy);
        var l = (LineEntity)_t.Drawing.Get(1)!;
        Assert.Equal(
            new[] { 5.0, 5, 5, 25 },
            new[] { l.X1, l.Y1, l.X2, l.Y2 }.Select(v => Math.Round(v * 1e6) / 1e6));
        var c = (CircleEntity)_t.Drawing.Get(2)!;
        Close(4, c.R);
        Close(5, c.Cx);
        Close(15, c.Cy);
    }

    private void Lines(int n)
    {
        for (var i = 0; i < n; i++) Add(new LineEntity { X1 = i, Y1 = 0, X2 = i, Y2 = 10 });
        _t.Editor.SetSelection(_t.All().Select(e => e.Id));
    }

    [Fact]
    public async Task RefusesACopyArrayThatWouldCreateTooManyObjectsAndAsksAgain()
    {
        Lines(30);
        await _t.Type("COPY", "0,0", "A", "10000");
        Assert.Equal(("error", TooMany), _t.Logs[^1]);
        Assert.True(_t.Editor.Busy);
        await _t.Type("A", "3", "0,20", "");
        Assert.False(_t.Editor.Busy);
        Assert.Equal(90, _t.All().Count);
    }

    [Fact]
    public async Task RefusesAPolarArrayThatWouldCreateTooManyObjects()
    {
        Lines(30);
        await _t.Type("ARRAYPOLAR", "0,-50", "10000");
        Assert.Equal(("error", TooMany), _t.Logs[^1]);
        Assert.False(_t.Editor.Busy);
        Assert.Equal(30, _t.All().Count);
    }

    [Fact]
    public async Task TrimLeavesAnObjectThatDoesNotCrossTheChosenEdgesInsteadOfErasingIt()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        Add(new LineEntity { X1 = 50, Y1 = -5, X2 = 50, Y2 = 5 });
        Add(new LineEntity { X1 = 5, Y1 = -5, X2 = 5, Y2 = 5 });
        await _t.Type("TRIM", "E");
        await _t.Pick(50, 0);
        await _t.Type("");
        var steps = _t.Drawing.UndoCount;
        // Line 3 crosses line 1 but is not a cutting edge; the edge is far away.
        await _t.Pick(2, 0);
        Assert.Equal(("error", "That object does not cross a cutting edge."), _t.Logs[^1]);
        var l1 = (LineEntity)_t.Drawing.Get(1)!;
        Assert.Equal((0.0, 10.0), (l1.X1, l1.X2));
        Assert.Equal(steps, _t.Drawing.UndoCount);
        Assert.True(_t.Editor.Busy);
        await _t.Type("U");
        Assert.Equal(("muted", "Nothing to undo in this command."), _t.Logs[^1]);
        await _t.Type("");
        Assert.Equal(3, _t.All(typeof(LineEntity)).Count);
    }

    [Fact]
    public async Task TrimStillErasesAnObjectNothingCrossesWhenEveryObjectIsACuttingEdge()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        await _t.Type("TRIM");
        await _t.Pick(2, 0);
        await _t.Type("");
        Assert.Empty(_t.All());
    }

    [Fact]
    public async Task DoesNotLeaveTheSelectionWindowOnScreenWhenACommandIsTypedAfterItsFirstCorner()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        await Click(50, 50);
        Assert.NotNull(_t.Editor.Window);
        await _t.Type("LINE");
        Assert.Null(_t.Editor.Window);
        await Click(20, 20);
        Assert.Equal("Next point", _t.Editor.PendingPrompt);
        Assert.Null(_t.Editor.Window);
    }

    [Fact]
    public async Task OpensATextDoubleClickedAtItsInsertionPointInsteadOfDraggingItsGrip()
    {
        Add(new TextEntity
        {
            X = 0, Y = 0, H = 5, Rot = 0, Value = "Hello", Style = "Standard",
            Halign = "left", Valign = "baseline", WidthFactor = 1, Oblique = 0,
        });
        var steps = _t.Drawing.UndoCount;
        // The first click selects the text; the second lands on the grip that appeared.
        await Click(0.5, 0.5);
        Assert.Single(_t.Editor.Selection);
        Assert.Contains(1, _t.Editor.Selection);
        await Click(0.5, 0.5);
        MouseEvent("dblclick", 0.5, 0.5);
        await _t.Flush();
        Assert.Equal(new[] { 1 }, _t.Ui.Edited);
        Assert.False(_t.Editor.Busy);
        Assert.Equal(steps, _t.Drawing.UndoCount);
    }

    [Fact]
    public async Task OpensASelectedObjectWithoutRecordingAGripEdit()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Editor.SetSelection([1]);
        var steps = _t.Drawing.UndoCount;
        await Click(10, 0);
        Assert.Equal("GRIPEDIT", _t.Editor.Active?.Def.Name);
        await Click(10, 0);
        MouseEvent("dblclick", 10, 0);
        await _t.Flush();
        Assert.Equal(new[] { 1 }, _t.Ui.Edited);
        Assert.False(_t.Editor.Busy);
        Assert.Equal(steps, _t.Drawing.UndoCount);
    }

    [Fact]
    public void MiddleDoubleClickZoomsExtentsAndOtherButtonsDoNotOpenObjects()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        var p = _t.Camera.ToScreen(5, 0);
        PointerInfo At(int button) => new()
        {
            Sx = p.X, Sy = p.Y, PointerId = 1, PointerType = "mouse", Button = button,
        };

        var scale = _t.Camera.Scale;
        _t.Editor.DoubleClick(At(2));
        Assert.Equal(scale, _t.Camera.Scale);
        Assert.Empty(_t.Ui.Edited);

        _t.Editor.PointerDown(At(1));
        Assert.NotNull(_t.Editor.Panning);
        _t.Editor.DoubleClick(At(1));
        _t.Editor.PointerUp(At(1));
        Assert.Null(_t.Editor.Panning);
        Assert.NotEqual(scale, _t.Camera.Scale);
        Assert.Empty(_t.Ui.Edited);
    }

    [Fact]
    public async Task StillPlacesAGripWithASecondClickSomewhereElse()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        _t.Editor.Settings.Polar = false;
        _t.Editor.SetSelection([1]);
        await Click(10, 0);
        await Click(20, 5);
        Assert.False(_t.Editor.Busy);
        var l = (LineEntity)_t.Drawing.Get(1)!;
        Assert.Equal((20.0, 5.0), (l.X2, l.Y2));
    }

    [Fact]
    public async Task InPlaceTextEditingIsNotEndedByEnterFromTheCommandLine()
    {
        // The request the text box installs while it is open.
        var box = new TaskCompletionSource<string?>();
        _t.Ui.OnEditText = _ => box.Task;
        await _t.Type("TEXT", "0,0", "2.5", "0");
        Assert.Equal("text", _t.Editor.PendingKind);
        await _t.Type("", "abc");
        Assert.False(box.Task.IsCompleted);
        Assert.Equal("text", _t.Editor.PendingKind);
        Assert.True(_t.Editor.Busy);
        // Escape still cancels it.
        _t.Editor.Cancel();
        await _t.Flush();
        Assert.False(_t.Editor.Busy);
    }

    [Fact]
    public async Task DropsThePolarReadoutOnceTheCursorSnapsToAnObjectOffTheTrackingLine()
    {
        Add(new LineEntity { X1 = 20, Y1 = 10, X2 = 40, Y2 = 30 });
        await _t.Type("LINE", "0,0");
        _t.Editor.Cursor.Inside = true;
        List<string> Lines(double x, double y)
        {
            var s = _t.Camera.ToScreen(x, y);
            _t.Editor.UpdateCursor(s.X, s.Y);
            _t.Editor.DrawOverlay(true);
            return _t.Overlay.State!.Tooltip!.Lines;
        }
        Assert.Equal(new List<string> { "Next point", "Polar: 30.0000 < 0" }, Lines(30, 0.5));
        // On the end of the line: an object snap, not a polar point.
        Assert.Equal(new List<string> { "Next point" }, Lines(20.3, 10.2));
        Assert.NotNull(_t.Editor.Snap);
        Close(20, _t.Editor.Snap!.X);
        Close(10, _t.Editor.Snap.Y);
        Assert.Equal("end", _t.Editor.Snap.Mode);
    }

    [Fact]
    public async Task TrackingPointsStayAcquiredWhileTheCursorRestsOnThemAndClearOnASecondVisit()
    {
        Add(new LineEntity { X1 = 20, Y1 = 10, X2 = 40, Y2 = 30 });
        await _t.Type("LINE");
        var at = _t.Camera.ToScreen(20.2, 10.1);
        var away = _t.Camera.ToScreen(-50, -50);
        _t.Editor.UpdateCursor(at.X, at.Y);
        await Task.Delay(650);
        Assert.Single(_t.Editor.Acquired);
        // Small movements over the same point, with pauses, keep it.
        _t.Editor.UpdateCursor(at.X + 1, at.Y);
        await Task.Delay(650);
        _t.Editor.UpdateCursor(at.X, at.Y + 1);
        await Task.Delay(650);
        Assert.Single(_t.Editor.Acquired);
        // A pass too short to count changes nothing.
        _t.Editor.UpdateCursor(away.X, away.Y);
        _t.Editor.UpdateCursor(at.X, at.Y);
        await Task.Delay(130);
        _t.Editor.UpdateCursor(away.X, away.Y);
        await Task.Delay(650);
        Assert.Single(_t.Editor.Acquired);
        // Coming back and pausing clears the point.
        _t.Editor.UpdateCursor(at.X, at.Y);
        await Task.Delay(650);
        Assert.Empty(_t.Editor.Acquired);
    }

    [Fact]
    public async Task CopyMirrorAndArraysStackCopiesLikeTheOriginals()
    {
        Add(Fill(0, 0, 1));
        Add(Fill(5, 5, 5));
        _t.Editor.SetSelection([2, 1]);
        await _t.Type("COPY", "0,0", "100,0", "");
        Assert.Equal(new[] { 1, 5, 1, 5 }, Colors());
        _t.Editor.SetSelection([2, 1]);
        await _t.Type("MIRROR", "50,0", "50,10", "N");
        Assert.Equal(new[] { 1, 5, 1, 5, 1, 5 }, Colors());
        _t.Editor.SetSelection([2, 1]);
        await _t.Type("ARRAYRECT", "2", "1", "200", "200");
        Assert.Equal(new[] { 1, 5, 1, 5, 1, 5, 1, 5 }, Colors());
    }

    [Fact]
    public async Task BlocksAndTheClipboardKeepTheOrderToo()
    {
        Add(Fill(0, 0, 1));
        Add(Fill(5, 5, 5));
        _t.Editor.SetSelection([2, 1]);
        await _t.Type("COPYCLIP");
        await _t.Flush();
        Assert.NotNull(_t.App.Clipboard);
        Assert.Equal(new[] { 1, 5 }, _t.App.Clipboard!.Entities.Select(e => e.Color));
        _t.Editor.SetSelection([2, 1]);
        await _t.Type("BLOCK", "B1", "0,0");
        Assert.Equal(new[] { 1, 5 }, _t.Drawing.Blocks["B1"].Entities.Select(e => e.Color));
    }

    [Fact]
    public async Task GripCopiesKeepTheOrder()
    {
        Add(Fill(0, 0, 1));
        Add(Fill(5, 5, 5));
        _t.Editor.SetSelection([2, 1]);
        _t.Editor.StartGripEditAt(0);
        await _t.Flush();
        await _t.Type("", "C", "@100,0", "X");
        Assert.False(_t.Editor.Busy);
        Assert.Equal(new[] { 1, 5, 1, 5 }, Colors());
    }

    [Fact]
    public async Task PicksTheFillOnTopAfterTheDrawOrderWasChanged()
    {
        Add(Fill(0, 0, 256));
        Add(Fill(5, 5, 256));
        Assert.Equal(2, _t.Editor.PickAt(7, 7)!.Id);
        _t.Editor.SetSelection([1]);
        await _t.Type("DRAWORDER", "F");
        Assert.Equal(1, _t.Editor.PickAt(7, 7)!.Id);
        _t.Drawing.Undo();
        Assert.Equal(2, _t.Editor.PickAt(7, 7)!.Id);
    }

    [Fact]
    public async Task PicksTheUpperOfTwoCoincidentLinesAfterTheDrawOrderWasChanged()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        Assert.Equal(2, _t.Editor.PickAt(5, 0)!.Id);
        _t.Editor.SetSelection([2]);
        await _t.Type("DRAWORDER", "B");
        Assert.Equal(1, _t.Editor.PickAt(5, 0)!.Id);
    }

    [Fact]
    public async Task PanToolDoesNotJumpWhenOneFingerOfAPinchLiftsAndTheOtherKeepsMoving()
    {
        await _t.Type("PAN");
        Touch("down", 1, 300, 300);
        Touch("move", 1, 310, 300);
        Close(-2.5, _t.Camera.Cx);
        Touch("down", 2, 500, 300);
        // Both fingers move 100 px to the right: a two-finger pan.
        Touch("move", 1, 410, 300);
        Touch("move", 2, 600, 300);
        Close(-27.5, _t.Camera.Cx);
        Touch("up", 1, 410, 300);
        // The remaining finger pans on from where it is: 4 px is one unit.
        Touch("move", 2, 604, 300);
        Close(-28.5, _t.Camera.Cx);
        Touch("up", 2, 604, 300);
        Assert.Null(_t.Editor.Panning);
        Assert.True(_t.Editor.Busy);
    }

    [Fact]
    public async Task PanToolSurvivesACancelledFingerDuringThePinch()
    {
        await _t.Type("PAN");
        Touch("down", 1, 300, 300);
        Touch("down", 2, 500, 300);
        Touch("move", 1, 400, 300);
        Touch("move", 2, 600, 300);
        var cx = _t.Camera.Cx;
        Touch("cancel", 2, 600, 300);
        Touch("move", 1, 404, 300);
        Close(cx - 1, _t.Camera.Cx);
    }

    [Fact]
    public async Task ShiftClickDeselectsAnObjectClickedOnOneOfItsGripsInsteadOfDraggingIt()
    {
        Add(new LineEntity { X1 = 0, Y1 = 0, X2 = 10, Y2 = 0 });
        Add(new LineEntity { X1 = 0, Y1 = 5, X2 = 10, Y2 = 5 });
        _t.Editor.SetSelection([1, 2]);
        // The middle grip of the first line.
        await Click(5, 0, shift: true);
        Assert.False(_t.Editor.Busy);
        Assert.Single(_t.Editor.Selection);
        Assert.Contains(2, _t.Editor.Selection);
        // Without Shift a grip is still picked up.
        await Click(5, 5);
        Assert.Equal("GRIPEDIT", _t.Editor.Active?.Def.Name);
    }

    [Fact]
    public async Task BreakTakesAtAsTheFirstBreakPointNotTheLastPointOfAnEarlierCommand()
    {
        await _t.Type("LINE", "0,0", "10,0", "");
        await _t.Type("BREAK");
        await _t.Pick(5, 0);
        await _t.Type("@");
        Assert.False(_t.Editor.Busy);
        var xs = _t.All(typeof(LineEntity)).Cast<LineEntity>().Select(l => new[] { l.X1, l.X2 }).ToList();
        Assert.Equal(new[] { new[] { 0.0, 5.0 }, new[] { 5.0, 10.0 } }, xs);
    }

    [Fact]
    public void ZoomExtentsCentresADrawingThatIsASinglePointInsteadOfZoomingInAllTheWay()
    {
        Add(new PointEntity { X = 5, Y = 7 });
        _t.Editor.ZoomExtents();
        Assert.Equal(5.0, _t.Camera.Cx);
        Assert.Equal(7.0, _t.Camera.Cy);
        Assert.Equal(4.0, _t.Camera.Scale);
        // Clear of the floating command line and navigation bar, like any extents.
        _t.Ui.Insets = (0, 0, 40, 80);
        _t.Editor.ZoomExtents();
        var s = _t.Camera.ToScreen(5, 7);
        Close((1000 - 40) / 2.0, s.X);
        Close((800 - 80) / 2.0, s.Y);
        Assert.Equal(4.0, _t.Camera.Scale);
    }

    [Fact]
    public void ZoomExtentsStillFitsADrawingWithASize()
    {
        Add(new LineEntity { X1 = 0, Y1 = 5, X2 = 100, Y2 = 5 });
        _t.Editor.ZoomExtents();
        Assert.True(_t.Camera.Scale > 8);
        Assert.True(_t.Camera.Scale < 10);
    }

    [Fact]
    public async Task ContextMenuEnterFinishesTheTextBoxAsItsDoneButtonDoes()
    {
        var box = new TaskCompletionSource<string?>();
        _t.Ui.OnEditText = _ => box.Task;
        await _t.Type("TEXT", "0,0", "2.5", "0");
        // Without a text box that can be finished from outside, Enter stays inert.
        _t.Editor.ContextMenuAt(10, 10);
        var items = _t.Ui.Menus[^1].Items!;
        items.First(i => i.Label == "Enter").Action!();
        Assert.Equal("text", _t.Editor.PendingKind);
        _t.Ui.CanFinishText = true;
        _t.Editor.ContextMenuAt(10, 10);
        items = _t.Ui.Menus[^1].Items!;
        items.First(i => i.Label == "Enter").Action!();
        Assert.Equal(1, _t.Ui.FinishCalls);
        Assert.Equal("text", _t.Editor.PendingKind);
        _t.Editor.Cancel();
        await _t.Flush();
    }

    [Fact]
    public async Task ContextMenuEnterStillAnswersOtherPrompts()
    {
        _t.Ui.CanFinishText = true;
        await _t.Type("LINE", "0,0", "5,0");
        _t.Editor.ContextMenuAt(10, 10);
        var items = _t.Ui.Menus[^1].Items!;
        items.First(i => i.Label == "Enter").Action!();
        await _t.Flush();
        Assert.False(_t.Editor.Busy);
        Assert.Single(_t.All(typeof(LineEntity)));
        Assert.Equal(0, _t.Ui.FinishCalls);
    }
}
