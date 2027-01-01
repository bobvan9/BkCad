// Wraps the WPF WebView2 as a layout-managed shim control so the PDF
// workspace can dock it like any other panel child.

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WpfSize = System.Windows.Size;
using WpfRect = System.Windows.Rect;

namespace BkCad.App.Pdf;

internal sealed class PdfWebView : Control
{
    // Large enough that Chromium cannot round it away, small enough that the single
    // frame it lasts is invisible.
    private const double SurfaceNudge = 4;

    private readonly WebView2 _view = new();
    private bool _nudgeSurface;
    private bool _surfaceRefreshPending;

    public PdfWebView()
    {
        Focusable = true;
        Children.Add(_view);
    }

    public CoreWebView2? CoreWebView2 => _view.CoreWebView2;

    public System.Drawing.Color DefaultBackgroundColor
    {
        get => _view.DefaultBackgroundColor;
        set => _view.DefaultBackgroundColor = value;
    }

    public Task EnsureCoreWebView2Async(CoreWebView2Environment? environment) =>
        _view.EnsureCoreWebView2Async(environment);

    public new bool Focus() => _view.Focus();

    /// <summary>
    /// Rebuilds the compositing surface of the view. A WebView2 can lose its surface
    /// (GPU reset, display change) while its page keeps running and its window keeps
    /// its size: nothing then asks Chromium for a new surface and the whole area paints
    /// as a flat background until the app is restarted. Resizing the view and back makes
    /// it build one, the same way resizing the window does by accident. The page and its
    /// state are untouched, because it is never reloaded.
    /// </summary>
    public void RefreshSurface()
    {
        if (_surfaceRefreshPending || _view.CoreWebView2 == null) return;
        _surfaceRefreshPending = true;
        // Two sizes in two layout turns, so WebView2 sees a real resize each time and
        // rebuilds the surface; the restore runs before the next frame is drawn.
        _nudgeSurface = true;
        InvalidateArrange();
        UpdateLayout();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _nudgeSurface = false;
            _surfaceRefreshPending = false;
            InvalidateArrange();
            UpdateLayout();
        }));
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        _view.Measure(availableSize);
        var w = _wSet ? _w : double.IsInfinity(availableSize.Width) ? _view.DesiredSize.Width : availableSize.Width;
        var h = _hSet ? _h : double.IsInfinity(availableSize.Height) ? _view.DesiredSize.Height : availableSize.Height;
        return ClampDesired(w, h);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var height = _nudgeSurface ? Math.Max(1, finalSize.Height - SurfaceNudge) : finalSize.Height;
        _view.Arrange(new WpfRect(0, 0, finalSize.Width, height));
        return finalSize;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _view.Dispose();
        base.Dispose(disposing);
    }
}
