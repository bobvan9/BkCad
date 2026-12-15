// Ported from reference/everything/src/parametric/tests/camera.test.ts (AGPL-3.0-only).
// The orbit camera (standard views, projection/ray consistency, zoom-to-cursor,
// perspective focus depth, view animations, clip range and zoom limits).
// (The command registry describe of the original file is ported with app/commands and app/actions.)

using BkCad.Parametric.Render;

namespace BkCad.Parametric.Tests;

public class CameraTests
{
    private static void Close(Vec3 a, double x, double y, double z)
    {
        H.CloseTo(x, a.X, 9);
        H.CloseTo(y, a.Y, 9);
        H.CloseTo(z, a.Z, 9);
    }

    private static Camera NewCamera() => new() { Width = 800, Height = 600 };

    [Fact]
    public void HasStandardViewsLookingAlongTheExpectedAxes()
    {
        Close(Vec.QRotate(Camera.Views["front"], new Vec3(0, 0, 1)), 0, 0, 1);
        Close(Vec.QRotate(Camera.Views["front"], new Vec3(1, 0, 0)), 1, 0, 0);
        Close(Vec.QRotate(Camera.Views["top"], new Vec3(0, 0, 1)), 0, 1, 0);
        Close(Vec.QRotate(Camera.Views["top"], new Vec3(1, 0, 0)), 1, 0, 0);
        Close(Vec.QRotate(Camera.Views["right"], new Vec3(0, 0, 1)), 1, 0, 0);
        Close(Vec.QRotate(Camera.Views["right"], new Vec3(0, 1, 0)), 0, 1, 0);
    }

    [Fact]
    public void ProjectsPointsAndCastsRaysConsistently()
    {
        var c = NewCamera();
        foreach (var ortho in new[] { true, false })
        {
            c.Ortho = ortho;
            c.SetState(new CameraState(new Vec3(5, 2, -1), 120, Camera.Views["isometric"], ortho));
            var p = new Vec3(10, -4, 7);
            var (x, y, _) = c.Project(p);
            var r = c.Ray(x, y);
            // The point lies on the ray through its own projection.
            var v = Vec.Sub(p, r.O);
            var t = Vec.Dot(v, r.D);
            Close(Vec.Add(r.O, Vec.Scale(r.D, t)), p.X, p.Y, p.Z);
        }
    }

    [Fact]
    public void ZoomsTowardTheCursor()
    {
        var c = NewCamera();
        c.SetState(new CameraState(Vec3.Zero, 100, Camera.Views["front"], true));
        var before = c.Ray(600, 150);
        c.ZoomAt(0.5, 600, 150);
        var after = c.Ray(600, 150);
        H.CloseTo(before.O.X, after.O.X, 9);
        H.CloseTo(before.O.Y, after.O.Y, 9);
        H.CloseTo(50, c.Distance, 9);
    }

    [Fact]
    public void ZoomsInPerspectiveOntoASurfaceNearerThanTheTargetNotThroughIt()
    {
        var c = NewCamera();
        c.SetState(new CameraState(Vec3.Zero, 100, Camera.Views["front"], false));
        // A surface at z = 40, between the target and the eye, under the cursor.
        var (x, y, _) = c.Project(new Vec3(10, 5, 40));
        var view = c.View();
        var seen = c.Project(new Vec3(-20, 30, -10));
        c.FocusDepth(new Vec3(10, 5, 40));
        // The view itself does not change (only the depth range follows the new distance).
        var view2 = c.View();
        for (var i = 0; i < 16; i++) H.CloseTo(view.M[i], view2.M[i], 9);
        var seen2 = c.Project(new Vec3(-20, 30, -10));
        H.CloseTo(seen.X, seen2.X, 6);
        H.CloseTo(seen.Y, seen2.Y, 6);
        H.CloseTo(60, c.Distance, 9);
        for (var i = 0; i < 60; i++) c.ZoomAt(0.8, x, y);
        // Still in front of the eye and under the cursor.
        Assert.True(c.Eye.Z > 40);
        var at = c.Project(new Vec3(10, 5, 40));
        H.CloseTo(x, at.X, 6);
        H.CloseTo(y, at.Y, 6);
    }

    [Fact]
    public void ReportsTheEndOfARunningAnimationAsItsGoal()
    {
        var c = NewCamera();
        c.SetState(new CameraState(Vec3.Zero, 100, Camera.Views["front"], true));
        Assert.Equal(Camera.Views["front"], c.Goal().Rot);
        var now = 1000.0;
        c.Now = () => now;
        c.AnimateTo(new CameraState(new Vec3(1, 2, 3), 50, Camera.Views["top"], true));
        Assert.True(c.Animating);
        Assert.Equal(new CameraState(new Vec3(1, 2, 3), 50, Camera.Views["top"], true), c.Goal());
        Assert.Equal(Camera.Views["front"], c.Rot);
    }

    [Fact]
    public void JumpsToAStateSetDuringAViewAnimationAndStaysThere()
    {
        var c = NewCamera();
        c.SetState(new CameraState(Vec3.Zero, 100, Camera.Views["front"], true));
        var now = 1000.0;
        c.Now = () => now;
        c.AnimateTo(new CameraState(new Vec3(1, 2, 3), 50, Camera.Views["top"], true));
        c.Tick(now + 50);
        // A part opened, or a fit without animation, mid-way.
        c.SetState(new CameraState(new Vec3(9, 9, 9), 10, Camera.Views["right"], true));
        Assert.False(c.Animating);
        Assert.False(c.Tick(now + 1000));
        Assert.Equal(new CameraState(new Vec3(9, 9, 9), 10, Camera.Views["right"], true), c.State());
        // A fit made during a turn frames the view the turn ends on.
        c.AnimateTo(new CameraState(Vec3.Zero, 50, Camera.Views["top"], true));
        c.Tick(now + 50);
        Assert.Equal(Camera.Views["top"], c.FitState(Vec3.Zero, 10).Rot);
    }

    [Fact]
    public void KeepsAViewAnimationRunningThroughAZoomOrPan()
    {
        var c = NewCamera();
        c.SetState(new CameraState(Vec3.Zero, 100, Camera.Views["isometric"], true));
        var now = 1000.0;
        c.Now = () => now;
        c.AnimateTo(new CameraState(Vec3.Zero, 80, Camera.Views["front"], true), 200);
        c.Tick(now + 60);
        var mid = c.State();
        c.ZoomAt(0.5, 400, 300);
        // The zoom shows at once...
        H.CloseTo(mid.Distance * 0.5, c.Distance, 9);
        Assert.True(c.Animating);
        c.Pan(10, 0);
        Assert.True(c.Animating);
        // ...and the turn still lands on the standard view, zoomed.
        Assert.False(c.Tick(now + 1000));
        Assert.Equal("front", c.ViewName());
        H.CloseTo(40, c.Distance, 9);
        // A two-finger roll takes the orientation over, as orbiting does.
        c.AnimateTo(new CameraState(Vec3.Zero, 80, Camera.Views["top"], true), 200);
        c.Roll(0.1);
        Assert.False(c.Animating);
    }

    [Fact]
    public void RecognisesTheCurrentStandardView()
    {
        var c = new Camera();
        c.Rot = Camera.Views["right"];
        Assert.Equal("right", c.ViewName());
        c.Orbit(10, 0);
        Assert.Null(c.ViewName());
    }

    [Fact]
    public void KeepsAProjectionSwitchedDuringAViewAnimation()
    {
        var c = NewCamera();
        c.SetState(new CameraState(Vec3.Zero, 100, Camera.Views["isometric"], true));
        var now = 1000.0;
        c.Now = () => now;
        c.AnimateTo(new CameraState(Vec3.Zero, 80, Camera.Views["front"], true), 200);
        c.Tick(now + 60);
        c.Ortho = false;
        c.Tick(now + 120);
        Assert.False(c.Ortho);
        Assert.False(c.Tick(now + 1000));
        Assert.False(c.Ortho);
        Assert.Equal("front", c.ViewName());
    }

    [Fact]
    public void KeepsEverythingDrawnInsideTheClipRangeNotJustTheModel()
    {
        // A 2 m sketch on the Top Plane with no body yet: the model radius is the default.
        var corners = new[] { new Vec3(0, 0, 0), new Vec3(2000, 0, 0), new Vec3(2000, 0, -1500), new Vec3(0, 0, -1500) };
        var c = NewCamera();
        c.SceneBounds = new SceneBoundingSphere(new Vec3(1000, 0, -750), 1250);
        foreach (var ortho in new[] { true, false })
        {
            c.SetState(c.FitState(new Vec3(1000, 0, -750), 1250, Camera.Views["isometric"]) with { Ortho = ortho });
            foreach (var p in corners)
            {
                var z = c.Project(p).Z;
                Assert.True(z > -1);
                Assert.True(z < 1);
            }
        }
    }

    // ---------- camera zoom limits ----------

    [Fact]
    public void ZoomsAPartFramedBeyondTheZoomOutLimitSmoothlyInsteadOfJumping()
    {
        var c = NewCamera();
        // A 10 km part frames at a distance past the 1e7 wheel limit.
        c.SetState(c.FitState(Vec3.Zero, 5e6, Camera.Views["isometric"]));
        var d0 = c.Distance;
        Assert.True(d0 > 1e7);
        c.ZoomAt(0.9, 400, 300);
        H.CloseTo(d0 * 0.9, c.Distance, 0);
        // Zooming out stops where it is rather than snapping back to the limit.
        var d1 = c.Distance;
        c.ZoomAt(1.2, 400, 300);
        Assert.Equal(d1, c.Distance);
        // Ordinary limits are unchanged.
        c.SetState(c.State() with { Distance = 9e6 });
        c.ZoomAt(2, 400, 300);
        Assert.Equal(1e7, c.Distance);
    }

    [Fact]
    public void KeepsTheSurfaceLookedAtInPerspectiveInsideTheClipRangeAtTheZoomInLimit()
    {
        var c = NewCamera();
        c.SceneRadius = 100;
        c.SetState(new CameraState(new Vec3(30, 4, 30), 1, Camera.Views["front"], false));
        foreach (var d in new[] { 0.05, 0.008, 0.001 })
        {
            c.ZoomAt(d / c.Distance, 400, 300);
            var z = c.Project(new Vec3(30, 4, 30)).Z;
            Assert.True(z > -1);
            Assert.True(z < 1);
        }
    }
}
