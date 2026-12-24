namespace BkCad.ThreeD.Render;

// Idle-frame supersampling: a settled frame is rasterised at SuperSample× the
// output size and box-filtered down into the output buffer, which is what the
// host presents. Interactive frames stay at 1×: they are smoothed by FXAA and, on the
// software rasterizer, may be drawn at a reduced size (Renderer.SetInteractive).
public sealed partial class Renderer
{
    // Largest raster target the supersampled idle frame may use (colour + depth +
    // stencil ≈ 9 bytes per raster pixel): 1080p × 2 fits, 4K × 2 does not.
    private const long MaxRasterPixels = 12_000_000;

    private int _superSample = 1;
    // Active factor for the current size; workers receive it through CopyFrameState.
    private int _ss = 1;
    private int _outW = 1, _outH = 1;
    private uint[] _outPixels = new uint[1];

    /// <summary>Idle-frame supersampling factor (1 or 2). Interactive frames always use 1.</summary>
    public int SuperSample
    {
        get => _superSample;
        set
        {
            var v = Math.Clamp(value, 1, 2);
            if (v == _superSample) return;
            _superSample = v;
            if (!_isWorker) ApplySize();
        }
    }

    private int EffectiveSuperSample(long outPixels)
    {
        if (_interactive || _superSample <= 1) return 1;
        return outPixels * _superSample * _superSample <= MaxRasterPixels ? _superSample : 1;
    }

    private void Downsample()
    {
        if (ReferenceEquals(_outPixels, _pixels)) return;
        var ss = _ss;
        var sw = _width;
        var ow = _outW;
        var oh = _outH;
        var src = _pixels;
        var dst = _outPixels;
        if (ss == 1)
        {
            Array.Copy(src, dst, (long)ow * oh);
            return;
        }
        var n = (uint)(ss * ss);
        var half = n / 2;
        // Rows are independent and this is the last serial pass of an idle frame: at 2x on a
        // 1600x900 view it costs 8 ms of the 18 ms that frame takes. Same threshold as FXAA,
        // because below it the pool costs more than the rows.
        void Row(int y)
        {
            var row = y * ow;
            for (var x = 0; x < ow; x++)
            {
                uint r = 0, g = 0, b = 0;
                for (var j = 0; j < ss; j++)
                {
                    var o = (y * ss + j) * sw + x * ss;
                    for (var i = 0; i < ss; i++)
                    {
                        var p = src[o + i];
                        r += (p >> 16) & 255;
                        g += (p >> 8) & 255;
                        b += p & 255;
                    }
                }
                dst[row + x] = 0xFF000000u | (((r + half) / n) << 16) | (((g + half) / n) << 8) | ((b + half) / n);
            }
        }
        if ((long)ow * oh >= ParallelMinPixels && ss > 1)
            System.Threading.Tasks.Parallel.For(0, oh, Row);
        else
            for (var y = 0; y < oh; y++) Row(y);
    }
}
