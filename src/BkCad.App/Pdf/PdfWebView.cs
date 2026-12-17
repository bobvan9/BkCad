// Wraps the WPF WebView2 as a layout-managed shim control so the PDF
// workspace can dock it like any other panel child.

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WpfSize = System.Windows.Size;
using WpfRect = System.Windows.Rect;

namespace BkCad.App.Pdf;

internal sealed class PdfWebView : Control
{
    private readonly WebView2 _view = new();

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

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        _view.Measure(availableSize);
        var w = _wSet ? _w : double.IsInfinity(availableSize.Width) ? _view.DesiredSize.Width : availableSize.Width;
        var h = _hSet ? _h : double.IsInfinity(availableSize.Height) ? _view.DesiredSize.Height : availableSize.Height;
        return ClampDesired(w, h);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        _view.Arrange(new WpfRect(0, 0, finalSize.Width, finalSize.Height));
        return finalSize;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _view.Dispose();
        base.Dispose(disposing);
    }
}
