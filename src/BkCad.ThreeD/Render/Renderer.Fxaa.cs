namespace BkCad.ThreeD.Render;

// Interactive frames skip supersampling (the software rasterizer may also draw them at a
// reduced size, while the GPU pass keeps the full output size); a light single-pass FXAA on
// the output buffer takes the staircase off their silhouettes while the view moves. Idle
// frames are supersampled instead and skip this pass.
public sealed partial class Renderer
{
    private bool _fxaaInteractive;
    private uint[] _fxaaPixels = Array.Empty<uint>();

    /// <summary>Runs a single-pass FXAA over interactive frames (those not supersampled).</summary>
    public bool FxaaInteractive
    {
        get => _fxaaInteractive;
        set => _fxaaInteractive = value;
    }

    private void Fxaa()
    {
        if (!_fxaaInteractive || !_interactive || _ss != 1) return;
        var w = _outW;
        var h = _outH;
        if (w < 3 || h < 3) return;
        if (_fxaaPixels.Length != w * h) _fxaaPixels = new uint[w * h];
        var src = _outPixels;
        var dst = _fxaaPixels;
        if ((long)w * h >= ParallelMinPixels)
            System.Threading.Tasks.Parallel.For(0, h, y => FxaaRow(src, dst, w, h, y));
        else
            for (var y = 0; y < h; y++) FxaaRow(src, dst, w, h, y);
        Array.Copy(dst, src, dst.Length);
    }

    private static double Luma(uint p) =>
        (0.299 * ((p >> 16) & 255) + 0.587 * ((p >> 8) & 255) + 0.114 * (p & 255)) / 255.0;

    private static void FxaaRow(uint[] src, uint[] dst, int w, int h, int y)
    {
        var row = y * w;
        var up = (y > 0 ? y - 1 : 0) * w;
        var dn = (y < h - 1 ? y + 1 : h - 1) * w;
        for (var x = 0; x < w; x++)
        {
            var l = x > 0 ? x - 1 : 0;
            var r = x < w - 1 ? x + 1 : w - 1;
            var m = src[row + x];
            var lumaM = Luma(m);
            var lumaNW = Luma(src[up + l]);
            var lumaNE = Luma(src[up + r]);
            var lumaSW = Luma(src[dn + l]);
            var lumaSE = Luma(src[dn + r]);
            var lumaMin = Math.Min(lumaM, Math.Min(Math.Min(lumaNW, lumaNE), Math.Min(lumaSW, lumaSE)));
            var lumaMax = Math.Max(lumaM, Math.Max(Math.Max(lumaNW, lumaNE), Math.Max(lumaSW, lumaSE)));
            if (lumaMax - lumaMin < Math.Max(0.0312, lumaMax * 0.125))
            {
                dst[row + x] = m;
                continue;
            }
            // Edge direction from the corner luma contrast; sample along it.
            var dirX = -((lumaNW + lumaNE) - (lumaSW + lumaSE));
            var dirY = (lumaNW + lumaSW) - (lumaNE + lumaSE);
            var dirReduce = Math.Max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.03125, 0.0078125);
            var rcpDirMin = 1.0 / (Math.Min(Math.Abs(dirX), Math.Abs(dirY)) + dirReduce);
            dirX = Math.Clamp(dirX * rcpDirMin, -8.0, 8.0);
            dirY = Math.Clamp(dirY * rcpDirMin, -8.0, 8.0);
            var cx = x + 0.5;
            var cy = y + 0.5;
            SampleBilinear(src, w, h, cx - dirX / 6, cy - dirY / 6, out var r1, out var g1, out var b1);
            SampleBilinear(src, w, h, cx + dirX / 6, cy + dirY / 6, out var r2, out var g2, out var b2);
            var ra = 0.5 * (r1 + r2);
            var ga = 0.5 * (g1 + g2);
            var ba = 0.5 * (b1 + b2);
            SampleBilinear(src, w, h, cx - dirX * 0.5, cy - dirY * 0.5, out var r3, out var g3, out var b3);
            SampleBilinear(src, w, h, cx + dirX * 0.5, cy + dirY * 0.5, out var r4, out var g4, out var b4);
            var rb = ra * 0.5 + 0.25 * (r3 + r4);
            var gb = ga * 0.5 + 0.25 * (g3 + g4);
            var bb = ba * 0.5 + 0.25 * (b3 + b4);
            var lumaB = 0.299 * rb + 0.587 * gb + 0.114 * bb;
            dst[row + x] = lumaB < lumaMin || lumaB > lumaMax ? FxaaPack(ra, ga, ba) : FxaaPack(rb, gb, bb);
        }
    }

    // Bilinear sample of the sRGB frame; x, y are pixel coordinates (0 at the left/top edge).
    private static void SampleBilinear(uint[] src, int w, int h, double x, double y, out double r, out double g, out double b)
    {
        var u = x - 0.5;
        var v = y - 0.5;
        var x0 = (int)Math.Floor(u);
        var y0 = (int)Math.Floor(v);
        var tx = u - x0;
        var ty = v - y0;
        var ix0 = Math.Clamp(x0, 0, w - 1);
        var ix1 = Math.Clamp(x0 + 1, 0, w - 1);
        var iy0 = Math.Clamp(y0, 0, h - 1);
        var iy1 = Math.Clamp(y0 + 1, 0, h - 1);
        var p00 = src[iy0 * w + ix0];
        var p10 = src[iy0 * w + ix1];
        var p01 = src[iy1 * w + ix0];
        var p11 = src[iy1 * w + ix1];
        var w00 = (1 - tx) * (1 - ty);
        var w10 = tx * (1 - ty);
        var w01 = (1 - tx) * ty;
        var w11 = tx * ty;
        r = (((p00 >> 16) & 255) * w00 + ((p10 >> 16) & 255) * w10 + ((p01 >> 16) & 255) * w01 + ((p11 >> 16) & 255) * w11) / 255.0;
        g = (((p00 >> 8) & 255) * w00 + ((p10 >> 8) & 255) * w10 + ((p01 >> 8) & 255) * w01 + ((p11 >> 8) & 255) * w11) / 255.0;
        b = ((p00 & 255) * w00 + (p10 & 255) * w10 + (p01 & 255) * w01 + (p11 & 255) * w11) / 255.0;
    }

    private static uint FxaaPack(double r, double g, double b)
    {
        static uint C(double v) => v <= 0 ? 0u : v >= 1 ? 255u : (uint)(v * 255 + 0.5);
        return 0xFF000000u | (C(r) << 16) | (C(g) << 8) | C(b);
    }
}
