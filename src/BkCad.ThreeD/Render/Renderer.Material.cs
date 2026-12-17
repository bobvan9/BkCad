// The shaded styles' studio material: camera-fixed lighting, a two-lobe specular
// and the grazing-angle terms that make a smooth body read as a solid.

namespace BkCad.ThreeD.Render;

using System.Runtime.CompilerServices;

public sealed partial class Renderer
{
    // View-space directions of the two lights, both fixed to the camera the way a
    // viewport's studio lighting follows the viewer: a key light above and to the
    // left, a weak fill from below and to the right. Internal because the D3D11 pass
    // feeds the same numbers to its shader rather than keeping a second copy.
    internal static readonly double[] L1 = Norm3(0.35, 0.55, 1.0);
    internal static readonly double[] L2 = Norm3(-0.6, -0.25, 0.55);

    // Diffuse: a floor, a sky-to-ground gradient and the two lights. The floor is
    // low enough that a face turned away from both lights goes clearly dark, which
    // is what gives a smooth body its form.
    internal const double AmbientK = 0.05;
    internal const double HemiK = 0.10;
    internal const double KeyK = 0.85;
    internal const double FillK = 0.06;
    /// <summary>How much the diffuse term falls off towards the silhouette.</summary>
    internal const double ContourK = 0.12;

    // Specular: a broad sheen that carries the gloss across the form and a tight
    // glint for the hot spot. The white lobes are gated by a Schlick-style angle
    // term, so a face seen straight on stays in its own colour and only the light
    // that comes back at an angle is added; the tinted lobe follows the base colour
    // so a saturated material keeps its saturation.
    internal const double Fresnel0 = 0.06;
    internal const double SheenK = 0.35;
    internal const double GlintK = 3.2;
    internal const double TintSheenK = 0.22;
    /// <summary>The faint reflection of the viewport's surroundings at the silhouette.</summary>
    internal const double RimK = 0.030;

    // Environment reflection: a studio carried by the camera, sampled along the mirror
    // direction of the view vector. Sky radiance above, dark floor below, and the key
    // light as a softbox with a broad and a tight lobe. Multiplied by the same Schlick
    // term as the specular lobes, so a curved body picks up the sky at its grazing
    // angles and flashes the softbox where the light reflects at the viewer.
    internal const double EnvK = 0.75;
    internal const double EnvSkyR = 0.50, EnvSkyG = 0.60, EnvSkyB = 0.74;
    internal const double EnvGroundR = 0.10, EnvGroundG = 0.11, EnvGroundB = 0.13;
    internal const double EnvSunK = 0.85;   // broad lobe, (R·L1)^8
    internal const double EnvHotK = 1.6;    // tight lobe, (R·L1)^32

    private static double[] Norm3(double x, double y, double z)
    {
        var l = Math.Sqrt(x * x + y * y + z * z);
        return new[] { x / l, y / l, z / l };
    }

    /// <summary>Half vector of the key light and the view vector, or the constant one for an orthographic view.</summary>
    private static void HalfVector(double vx, double vy, double vz, out double hx, out double hy, out double hz)
    {
        hx = L1[0] + vx; hy = L1[1] + vy; hz = L1[2] + vz;
        var hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        if (hl > 0) { var inv = 1 / hl; hx *= inv; hy *= inv; hz *= inv; }
    }

    /// <summary>
    /// Linear-light colour of a surface. Normals, the view vector and the key
    /// light's half vector are all in view space; the base colour is linear too.
    /// Called for every covered pixel, so it is kept inlinable.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ShadeSurface(
        double nx, double ny, double nz, double vx, double vy, double vz,
        double hx, double hy, double hz,
        double br, double bgc, double bb,
        out double cr, out double cg, out double cb)
    {
        var d1 = Math.Max(nx * L1[0] + ny * L1[1] + nz * L1[2], 0);
        var d2 = Math.Max(nx * L2[0] + ny * L2[1] + nz * L2[2], 0);
        var ndv = Math.Max(nx * vx + ny * vy + nz * vz, 0);
        var u = 1 - ndv;
        var u2 = u * u;
        var u3 = u2 * u;
        var u5 = u2 * u3;
        var shade = (AmbientK + HemiK * (0.5 + 0.5 * ny) + KeyK * d1 + FillK * d2) * (1 - ContourK * u3);

        var nh = Math.Max(nx * hx + ny * hy + nz * hz, 0);
        var s2 = nh * nh;
        var s4 = s2 * s2;
        var s8 = s4 * s4;
        var s16 = s8 * s8;
        var s32 = s16 * s16;
        var s64 = s32 * s32;
        var sheen = s16 * s8;              // (N·H)^24
        var glint = s64 * s32 * s16 * s8;  // (N·H)^120
        var spec = (Fresnel0 + (1 - Fresnel0) * u5) * (SheenK * sheen + GlintK * glint) + RimK * u2;
        var gloss = shade + TintSheenK * sheen;

        // Mirror direction in view space, then the studio: a ground-to-sky blend by the
        // reflection's elevation and the key light's softbox lobes.
        var rx = 2 * ndv * nx - vx;
        var ry = 2 * ndv * ny - vy;
        var rz = 2 * ndv * nz - vz;
        var ek = ry * 0.5 + 0.5;
        if (ek < 0) ek = 0; else if (ek > 1) ek = 1;
        var sd = Math.Max(rx * L1[0] + ry * L1[1] + rz * L1[2], 0);
        var sd2 = sd * sd;
        var sd4 = sd2 * sd2;
        var sd8 = sd4 * sd4;
        var sd16 = sd8 * sd8;
        var sd32 = sd16 * sd16;
        var sun = EnvSunK * sd8 + EnvHotK * sd32;
        var envK = EnvK * (Fresnel0 + (1 - Fresnel0) * u5);
        var envR = envK * (EnvGroundR + (EnvSkyR - EnvGroundR) * ek + sun);
        var envG = envK * (EnvGroundG + (EnvSkyG - EnvGroundG) * ek + sun);
        var envB = envK * (EnvGroundB + (EnvSkyB - EnvGroundB) * ek + sun);

        cr = br * gloss + spec + envR;
        cg = bgc * gloss + spec + envG;
        cb = bb * gloss + spec + envB;
    }
}
