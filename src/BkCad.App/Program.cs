// Entry point: one BkCad process runs every main window. The launch chooser
// offers a new PDF, a new drawing, a new picture or opening any supported
// file in its own window; a file association/command-line path opens directly
// in a new window. Only one instance runs per profile: a second launch hands
// its command line to the running instance, which opens the file in a new
// window (or brings forward the window already showing it) and exits.
// A headless screenshot is also available (`BkCad.App --screenshot out.png`).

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
        using var guard = SingleInstance.Acquire();
        if (guard == null)
        {
            SingleInstance.Forward(args);
            return;
        }
        // Pull a newer cloud configuration before any window reads the local profile.
        BkCad.App.Roam.RoamService.Shared.StartupSync();
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        using var windows = new AppWindows(app);
        guard.Listen(windows.OnSecondLaunch);
        windows.Start(args);
        if (windows.WindowCount > 0) app.Run();
    }

    internal static StartupChoice? ResolveStartup(string[] args)
    {
        foreach (var raw in args)
        {
            var path = raw.Trim().Trim('"');
            if (path.Length == 0 || path.StartsWith("--", StringComparison.Ordinal)) continue;
            if (ClassifyPath(path) is { } kind) return new StartupChoice(kind, path);
        }
        return null;
    }

    internal static StartupKind? ClassifyPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf" => StartupKind.OpenPdf,
            ".dwg" or ".dxf" or ".cad" => StartupKind.Open2D,
            ".step" or ".stp" or ".igs" or ".iges" or ".sldprt" or ".x_t" or ".stl" or ".bk3d" or ".json" => StartupKind.Open3D,
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" => StartupKind.OpenPaint,
            _ => null,
        };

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
