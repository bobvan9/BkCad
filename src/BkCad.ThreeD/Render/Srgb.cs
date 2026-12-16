namespace BkCad.ThreeD.Render;

// sRGB transfer function helpers. Colours enter the renderer as sRGB values
// (theme tokens and batch colour bytes); shading and blending run in linear
// light and every stored pixel is encoded back to sRGB.
internal static class Srgb
{
    // Linear light is quantised to 14 bits for the encode table (≤ 0.1 byte error).
    private const int EncodeSize = 16384;

    // byte sRGB -> linear light.
    private static readonly double[] DecodeLut = BuildDecode();
    // linear light (0..1 quantised) -> sRGB byte.
    private static readonly byte[] EncodeLut = BuildEncode();

    private static double DecodeExact(double v)
    {
        if (v <= 0) return 0;
        if (v >= 1) return 1;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static double EncodeExact(double v)
    {
        if (v <= 0) return 0;
        if (v >= 1) return 1;
        return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
    }

    private static double[] BuildDecode()
    {
        var lut = new double[256];
        for (var i = 0; i < lut.Length; i++) lut[i] = DecodeExact(i / 255.0);
        return lut;
    }

    private static byte[] BuildEncode()
    {
        var lut = new byte[EncodeSize];
        for (var i = 0; i < lut.Length; i++)
        {
            var s = EncodeExact((double)i / (EncodeSize - 1)) * 255 + 0.5;
            lut[i] = s >= 255 ? (byte)255 : (byte)s;
        }
        return lut;
    }

    public static double ToLinear(byte v) => DecodeLut[v];

    public static double ToLinear(double v) => DecodeExact(v);

    public static double[] ToLinear(double[] c)
    {
        var r = (double[])c.Clone();
        var n = Math.Min(3, r.Length);
        for (var i = 0; i < n; i++) r[i] = DecodeExact(r[i]);
        return r;
    }

    public static byte Encode(double v)
    {
        if (!(v > 0)) return 0;
        if (v >= 1) return 255;
        return EncodeLut[(int)(v * (EncodeSize - 1) + 0.5)];
    }
}
