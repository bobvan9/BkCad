// Ported from reference/everything/src/parametric/src/render/camera.ts (AGPL-3.0-only).
// Orbit camera with orthographic/perspective projection, zoom-to-cursor,
// rotation about a pivot and animated transitions between orientations.

namespace BkCad.Parametric.Render;

/// <summary>Standard view names, in the order the camera checks them.</summary>
public static class ViewNames
{
    public const string Front = "front";
    public const string Back = "back";
    public const string Left = "left";
    public const string Right = "right";
    public const string Top = "top";
    public const string Bottom = "bottom";
    public const string Isometric = "isometric";
    public const string Trimetric = "trimetric";
    public const string Dimetric = "dimetric";
}

public sealed record CameraState(Vec3 Target, double Distance, Quat Rot, bool Ortho);

/// <summary>Bounding sphere of everything drawn (model and overlays such as sketches).</summary>
public sealed record SceneBoundingSphere(Vec3 Center, double Radius);

public sealed class Camera
{
    private static readonly Vec3 Y = new(0, 1, 0);

    /// <summary>Orientation looking along -back with the given up vector.</summary>
    public static Quat Orientation(Vec3 back, Vec3? up = null)
    {
        var u = up ?? Y;
        var b = Vec.Normalize(back);
        var r = Vec.Cross(u, b);
        if (Vec.Len(r) < 1e-6) r = Vec.Cross(new Vec3(0, 0, -1), b);
        r = Vec.Normalize(r);
        var uu = Vec.Cross(b, r);
        return Vec.QFromBasis(r, uu, b);
    }

    public static readonly Dictionary<string, Quat> Views = new()
    {
        [ViewNames.Front] = Orientation(new Vec3(0, 0, 1)),
        [ViewNames.Back] = Orientation(new Vec3(0, 0, -1)),
        [ViewNames.Left] = Orientation(new Vec3(-1, 0, 0)),
        [ViewNames.Right] = Orientation(new Vec3(1, 0, 0)),
        [ViewNames.Top] = Orientation(new Vec3(0, 1, 0), new Vec3(0, 0, -1)),
        [ViewNames.Bottom] = Orientation(new Vec3(0, -1, 0), new Vec3(0, 0, 1)),
        [ViewNames.Isometric] = Orientation(new Vec3(1, 1, 1)),
        [ViewNames.Dimetric] = Orientation(new Vec3(0.5, 0.42, 1)),
        [ViewNames.Trimetric] = Orientation(new Vec3(0.62, 0.48, 1)),
    };

    private static readonly string[] VIEW_ORDER =
    {
        ViewNames.Front, ViewNames.Back, ViewNames.Left, ViewNames.Right, ViewNames.Top, ViewNames.Bottom,
        ViewNames.Isometric, ViewNames.Dimetric, ViewNames.Trimetric,
    };

    public static readonly Dictionary<string, string> ViewLabels = new()
    {
        [ViewNames.Front] = "Front", [ViewNames.Back] = "Back", [ViewNames.Left] = "Left", [ViewNames.Right] = "Right",
        [ViewNames.Top] = "Top", [ViewNames.Bottom] = "Bottom", [ViewNames.Isometric] = "Isometric",
        [ViewNames.Trimetric] = "Trimetric", [ViewNames.Dimetric] = "Dimetric",
    };

    /// <summary>
    /// Wheel zoom limits. A view framed beyond them (zoom to fit on a part of
    /// several km) is not snapped back: it can still zoom in, just not further out.
    /// </summary>
    private static double ClampDistance(double d, double from) => Math.Min(Math.Max(1e7, from), Math.Max(Math.Min(1e-3, from), d));

    public Vec3 Target { get; set; } = Vec3.Zero;
    public double Distance { get; set; } = 200;
    public Quat Rot { get; set; } = Views[ViewNames.Trimetric];
    private bool isOrtho = true;
    public double Fov { get; set; } = (30 * Math.PI) / 180;
    public double Width { get; set; } = 1;
    public double Height { get; set; } = 1;
    /// <summary>Scene radius used for clip planes.</summary>
    public double SceneRadius { get; set; } = 100;
    /// <summary>Bounding sphere of everything drawn (model and overlays such as sketches), kept up to date by the renderer.</summary>
    public SceneBoundingSphere? SceneBounds { get; set; }
    private sealed class Anim
    {
        public CameraState From { get; set; } = null!;
        public CameraState To { get; set; } = null!;
        public double T0 { get; set; }
        public double Dur { get; set; }
    }
    private Anim? anim;
    public Action OnChange { get; set; } = () => { };
    /// <summary>Clock in milliseconds used for animation timing (performance.now() in the browser).</summary>
    public Func<double> Now { get; set; } = () => Environment.TickCount64;
    /// <summary>When true (the user asked for reduced motion), a view animation jumps to its end.</summary>
    public bool PrefersReducedMotion { get; set; }

    public bool Ortho
    {
        get => isOrtho;
        /// <summary>Switching the projection during a view animation also changes where it lands.</summary>
        set
        {
            isOrtho = value;
            if (anim != null)
            {
                anim.From = anim.From with { Ortho = value };
                anim.To = anim.To with { Ortho = value };
            }
        }
    }

    public Vec3 Right => Vec.QRotate(Rot, new Vec3(1, 0, 0));
    public Vec3 Up => Vec.QRotate(Rot, new Vec3(0, 1, 0));
    public Vec3 Back => Vec.QRotate(Rot, new Vec3(0, 0, 1));
    public Vec3 Eye => Vec.Add(Target, Vec.Scale(Back, Distance));

    /// <summary>World units per pixel at the target distance.</summary>
    public double PixelSize => (2 * Distance * Math.Tan(Fov / 2)) / Math.Max(1, Height);

    public CameraState State() => new(Target, Distance, Rot, Ortho);

    /// <summary>Where the camera is heading: the end of a running animation, else now.</summary>
    public CameraState Goal()
    {
        var to = anim?.To;
        return to != null ? new CameraState(to.Target, to.Distance, to.Rot, to.Ortho) : State();
    }

    /// <summary>Jumps to a state; a view animation still running would otherwise carry on from there.</summary>
    public void SetState(CameraState s)
    {
        anim = null;
        Target = s.Target;
        Distance = s.Distance;
        Rot = s.Rot;
        Ortho = s.Ortho;
        OnChange();
    }

    public Mat4 View()
    {
        var world = Vec.FromRotationTranslation(Rot, Eye);
        return Vec.Invert4(world)!;
    }

    public Mat4 Proj()
    {
        var aspect = Width / Math.Max(1, Height);
        // The clip range reaches 2r either side of the target; it must also take in
        // what is drawn away from the model, e.g. a large sketch with no body yet.
        var b = SceneBounds;
        var r = Math.Max(SceneRadius, Math.Max(1, b != null ? (Vec.Dist(Target, b.Center) + b.Radius) / 2 : 0));
        var far = Distance + r * 4 + 10;
        if (isOrtho)
        {
            var h = Distance * Math.Tan(Fov / 2);
            return Vec.Ortho(-h * aspect, h * aspect, -h, h, -far, far);
        }
        // Relative to the distance only: zoomed in closer than 0.01 mm, a fixed floor clipped away
        // the surface being looked at.
        var near = Math.Max(Distance - r * 2, Distance * 0.01);
        return Vec.Perspective(Fov, aspect, near, far);
    }

    public Mat4 ViewProj() => Vec.Mul4(Proj(), View());

    /// <summary>World-space ray through a canvas pixel (CSS pixels).</summary>
    public (Vec3 O, Vec3 D) Ray(double x, double y)
    {
        var nx = (x / Width) * 2 - 1;
        var ny = 1 - (y / Height) * 2;
        var inv = Vec.Invert4(ViewProj())!;
        var a = Vec.TransformPoint(inv, new Vec3(nx, ny, -1));
        var b = Vec.TransformPoint(inv, new Vec3(nx, ny, 1));
        return (a, Vec.Normalize(Vec.Sub(b, a)));
    }

    /// <summary>Projects a world point to canvas pixels; z is NDC depth.</summary>
    public (double X, double Y, double Z) Project(Vec3 p, Mat4? vp = null)
    {
        var q = Vec.TransformPoint(vp ?? ViewProj(), p);
        return (((q.X + 1) / 2) * Width, ((1 - q.Y) / 2) * Height, q.Z);
    }

    /// <summary>Rotates around the screen axes, keeping <paramref name="pivot"/> fixed on screen.</summary>
    public void Orbit(double dxPx, double dyPx, Vec3? pivot = null)
    {
        StopAnimation();
        var k = Math.PI / Math.Max(300, Math.Min(Width, Height));
        var qa = Vec.QAxisAngle(Up, -dxPx * k);
        var qb = Vec.QAxisAngle(Right, -dyPx * k);
        var q = Vec.QMul(qa, qb);
        RotateAbout(q, pivot ?? Target);
    }

    /// <summary>Rolls around the view direction.</summary>
    public void Roll(double angle)
    {
        // Like orbiting, the user takes over the orientation from an animation.
        StopAnimation();
        RotateAbout(Vec.QAxisAngle(Back, angle), Target);
    }

    public void RotateAbout(Quat q, Vec3 pivot)
    {
        var rel = Vec.Sub(Target, pivot);
        Target = Vec.Add(pivot, Vec.QRotate(q, rel));
        Rot = Vec.QNormalize(Vec.QMul(q, Rot));
        OnChange();
    }

    public void Pan(double dxPx, double dyPx)
    {
        var s = PixelSize;
        var shift = Vec.Add(Vec.Scale(Right, -dxPx * s), Vec.Scale(Up, dyPx * s));
        Target = Vec.Add(Target, shift);
        ShiftAnimation(shift, 1);
        OnChange();
    }

    /// <summary>factor &lt; 1 zooms in. Keeps the world point under (x, y) fixed.</summary>
    public void ZoomAt(double factor, double x, double y)
    {
        var nd = ClampDistance(Distance * factor, Distance);
        var f = nd / Distance;
        // Offset of the cursor from the view centre, in world units on the target plane.
        var s = PixelSize;
        var ox = (x - Width / 2) * s;
        var oy = (Height / 2 - y) * s;
        var shift = Vec.Add(Vec.Scale(Right, ox * (1 - f)), Vec.Scale(Up, oy * (1 - f)));
        Target = Vec.Add(Target, shift);
        Distance = nd;
        ShiftAnimation(shift, f);
        OnChange();
    }

    /// <summary>
    /// Moves the target along the line of sight to the depth of <paramref name="p"/>, with the
    /// same eye and view. Perspective zoom moves the eye toward the plane
    /// through the target: with that plane at the surface under the cursor, the
    /// zoom closes in on the surface instead of flying through it (or stopping
    /// short of it).
    /// </summary>
    public void FocusDepth(Vec3 p)
    {
        var d = Vec.Dot(Vec.Sub(p, Target), Back);
        var nd = Distance - d;
        // Behind or at the eye: nothing to focus on.
        if (!(nd > 1e-3) || anim != null) return;
        Target = Vec.Add(Target, Vec.Scale(Back, d));
        Distance = nd;
        OnChange();
    }

    /// <summary>
    /// Applies a pan or zoom made during a view animation to both of its ends,
    /// so the animation keeps turning and still lands on its orientation (with
    /// the pan or zoom applied) instead of freezing part-way.
    /// </summary>
    private void ShiftAnimation(Vec3 shift, double factor)
    {
        var a = anim;
        if (a == null) return;
        CameraState Move(CameraState s) => s with { Target = Vec.Add(s.Target, shift), Distance = ClampDistance(s.Distance * factor, s.Distance) };
        a.From = Move(a.From);
        a.To = Move(a.To);
    }

    /// <summary>Target state that frames a bounding sphere (seen as a running view animation will end).</summary>
    public CameraState FitState(Vec3 center, double radius, Quat? rot = null)
    {
        var r = Math.Max(radius, 1e-3);
        var aspect = Width / Math.Max(1, Height);
        var half = Math.Tan(Fov / 2) * Math.Min(1, aspect);
        var distance = (r * 1.1) / half;
        return new CameraState(center, distance, rot ?? Goal().Rot, Ortho);
    }

    public void AnimateTo(CameraState to, double dur = 280)
    {
        if (dur <= 0 || PrefersReducedMotion)
        {
            anim = null;
            SetState(to);
            return;
        }
        anim = new Anim { From = State(), To = to, T0 = Now(), Dur = dur };
        OnChange();
    }

    public void StopAnimation() => anim = null;

    public bool Animating => anim != null;

    /// <summary>Advances an animation; returns true while still animating.</summary>
    public bool Tick(double now)
    {
        var a = anim;
        if (a == null) return false;
        var t = Math.Min(1, (now - a.T0) / a.Dur);
        t = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        Rot = Vec.QSlerp(a.From.Rot, a.To.Rot, t);
        Target = new Vec3(
            a.From.Target.X + (a.To.Target.X - a.From.Target.X) * t,
            a.From.Target.Y + (a.To.Target.Y - a.From.Target.Y) * t,
            a.From.Target.Z + (a.To.Target.Z - a.From.Target.Z) * t);
        Distance = a.From.Distance * Math.Pow(a.To.Distance / a.From.Distance, t);
        isOrtho = a.To.Ortho;
        if (t >= 1) anim = null;
        return anim != null;
    }

    /// <summary>Name of the standard view matching the current orientation, if any.</summary>
    public string? ViewName()
    {
        foreach (var k in VIEW_ORDER)
        {
            var q = Views[k];
            var d = Math.Abs(q.X * Rot.X + q.Y * Rot.Y + q.Z * Rot.Z + q.W * Rot.W);
            if (d > 1 - 1e-6) return k;
        }
        return null;
    }

    /// <summary>Orientation looking straight at a plane with the given normal and x axis.</summary>
    public static Quat NormalTo(Vec3 n, Vec3? x = null)
    {
        var b = Vec.Normalize(n);
        if (x != null)
        {
            var xx = x.Value;
            var r = Vec.Normalize(Vec.Sub(xx, Vec.Scale(b, Vec.Dot(xx, b))));
            return Vec.QFromBasis(r, Vec.Cross(b, r), b);
        }
        return Orientation(b, Math.Abs(b.Y) > 0.99 ? new Vec3(0, 0, -Math.Sign(b.Y)) : Y);
    }
}
