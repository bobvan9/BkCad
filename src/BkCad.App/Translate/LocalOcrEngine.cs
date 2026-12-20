using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.ModelProvider;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;

namespace BkCad.App.Translate;

/// <summary>Local PP-OCRv6 (Chinese small) recognizer; the model ships with the app and images never leave the PC.</summary>
internal static class LocalOcrEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PaddleOcrAll? _ocr;

    public static async Task<string> RecognizeAsync(Bitmap bitmap, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var ocr = _ocr ??= await PaddleOcrAll.LoadAsync(ChineseV6SmallModels.Default, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return Run(ocr, bitmap);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static string Run(PaddleOcrAll ocr, Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride <= 0) throw new InvalidOperationException("Image stride is invalid.");
            var buffer = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            var result = ocr.Run(buffer, data.Width, data.Height, data.Stride, ImagePixelFormat.Bgra32);
            var lines = new List<string>();
            foreach (var line in result.Lines)
            {
                var text = line.Text?.Trim() ?? "";
                if (text.Length > 0) lines.Add(text);
            }
            return string.Join("\n", lines);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
