// Entry point: the launch chooser picks 2D drafting or the 3D viewer first, or
// a headless screenshot (`BkCad.App --screenshot out.png`) for quick checks.

using BkCad.Core;
using BkCad.Rendering;
using SkiaSharp;

namespace BkCad.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--screenshot")
        {
            Environment.ExitCode = Screenshot(args[1]);
            return;
        }
        ApplicationConfiguration.Initialize();
        using var chooser = new StartupChooserForm();
        if (chooser.ShowDialog() != DialogResult.OK || chooser.Choice is not { } choice) return;
        Application.Run(new MainForm(choice));
    }

    private static int Screenshot(string path)
    {
        const int w = 1600, h = 1000;
        var drawing = Sample.SampleDrawing();
        var cam = new Camera();
        cam.SetSize(w, h);
        var painter = new Painter(cam);
        var bounds = painter.Bounds(drawing);
        if (bounds is { Length: 4 }) cam.Fit(bounds[0], bounds[1], bounds[2], bounds[3], 8);
        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        painter.Draw(surface.Canvas, drawing);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 92);
        using var fs = File.Create(path);
        png.SaveTo(fs);
        Console.WriteLine($"Wrote {path} ({w}x{h})");
        return 0;
    }
}
