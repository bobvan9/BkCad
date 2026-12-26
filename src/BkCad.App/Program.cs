// Entry point: one BkCad process runs its main windows. The launch chooser
// offers a new PDF, a new drawing, a new picture or opening any supported
// file in its own window; a file association/command-line path opens directly
// in a window. Only one instance runs per profile: a second launch hands its
// command line to the running instance, which opens the file as a tab in an
// existing window's workspace (or brings forward the tab already showing it)
// and exits. A headless screenshot is also available (`BkCad.App --screenshot out.png`).

using System.Runtime.InteropServices;
using System.Text;
using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Core;
using BkCad.Rendering;
using SkiaSharp;

namespace BkCad.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        AppLog.Install();
        // GB2312/GBK mail subjects and display names arrive as RFC 2047 words
        // in those charsets; the .NET runtime only knows them once the code
        // pages provider is registered, and MailKit caches the first lookup,
        // so this has to happen before any message is fetched.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length >= 2 && args[0] == "--screenshot")
        {
            Environment.ExitCode = Screenshot(args[1]);
            return;
        }
        if (args.Length >= 1 && args[0] == "--update-notice")
        {
            Environment.ExitCode = UpdateNoticeHost.Run(args.Length >= 2 ? args[1] : "");
            return;
        }
        if (args.Length >= 1 && args[0] == "--upload-logs")
        {
            Environment.ExitCode = LogUploadService.RunHeadlessAsync().GetAwaiter().GetResult();
            return;
        }
        if (args.Length >= 1 && args[0] == TranslateServiceProtocol.ServiceArgument)
        {
            Environment.ExitCode = TranslateServiceHost.Run(args);
            return;
        }
        using var guard = SingleInstance.Acquire();
        if (guard == null)
        {
            AppLog.Info($"Second launch: forwarding {AppLog.FormatArgs(args)}");
            SingleInstance.Forward(args);
            return;
        }
        AppLog.Info($"BkCad {AppInfo.VersionText} starting (pid {Environment.ProcessId}, {RuntimeInformation.OSDescription}); args: {AppLog.FormatArgs(args)}");
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => AppLog.Crash("UI thread", e.Exception);
        using var windows = new AppWindows(app);
        // Start after Application.Run has installed its dispatcher context: WebView2
        // workspaces (mail, PDF, ERP) cannot initialize before the UI event loop runs.
        app.Dispatcher.BeginInvoke(new Action(() =>
        {
            windows.Start(args);
            if (!windows.KeepRunning)
            {
                AppLog.Info("Startup cancelled: no window opened.");
                app.Shutdown();
            }
        }));
        guard.Listen(windows.OnSecondLaunch);
        app.Run();
        AppLog.Info("BkCad exited.");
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
            ".bk2d" => StartupKind.OpenDimension,
            ".dwg" or ".dxf" or ".cad" => StartupKind.Open2D,
            ".step" or ".stp" or ".igs" or ".iges" or ".sldprt" or ".x_t" or ".stl" or ".bk3d" or ".json" => StartupKind.Open3D,
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" => StartupKind.OpenPaint,
            _ => null,
        };

    /// <summary>The feature module a launch choice belongs to; null for 2D and the shell tools.</summary>
    internal static AppModule? ModuleOf(StartupKind kind) => kind switch
    {
        StartupKind.Open3D => AppModule.ThreeD,
        StartupKind.NewPdf or StartupKind.OpenPdf or StartupKind.OpenDimension => AppModule.Pdf,
        StartupKind.NewPaint or StartupKind.OpenPaint => AppModule.Pic,
        StartupKind.Mail => AppModule.Mail,
        StartupKind.Erp => AppModule.Erp,
        StartupKind.Remote => AppModule.Remote,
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
