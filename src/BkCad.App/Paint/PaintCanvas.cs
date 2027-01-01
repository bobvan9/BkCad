// The picture viewport: zoom/pan, checkerboard for transparency, live preview of the
// dragged tool, the crop marquee and the start screen shown when no picture is open.
// Pixels go through a BGRA8888 SKSurface copied into a 32bppPArgb bitmap (MainForm pattern).

using System.Drawing.Imaging;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;

namespace BkCad.App.Paint;

internal sealed class PaintCanvas : Control
{
    private enum DragKind { None, Pan, Pen, Erase, Shape, Crop, Cut, Copy, MoveBlock, MoveText, CanvasResize, MovePaste, ResizePaste }

    private enum ResizeHandle { None, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

    private const float FitPad = 24f;
    private const float MinZoom = 0.02f;
    private const float MaxZoom = 32f;
    private const float CheckerCss = 10f;
    private const float HandleSize = 8f;
    private const float HandleHitRadius = 9f;
    private const float MoveIconSize = 24f;
    private const float MoveIconInset = 5f;
    private const float ClickSlopCss = 4f;
    private const float PasteBarTop = 10f;
    private const float PasteBarHeight = 32f;
    private const float PasteReserveTop = 58f;

    private static readonly ResizeHandle[] Handles =
    {
        ResizeHandle.TopLeft, ResizeHandle.Top, ResizeHandle.TopRight, ResizeHandle.Right,
        ResizeHandle.BottomRight, ResizeHandle.Bottom, ResizeHandle.BottomLeft, ResizeHandle.Left,
    };

    private readonly PaintWorkspace _ws;
    private SKSurface? _surface;
    private System.Windows.Media.Imaging.WriteableBitmap? _bitmap;
    private float _zoom = 1f;
    private SKPoint _offset;
    private bool _fitMode = true;
    private int _viewRotation;

    private DragKind _drag = DragKind.None;
    private SKPoint _dragStart;
    private PointF _dragStartCss;
    private SKPoint _dragCur;
    private PointF _panLastCss;
    private List<SKPoint>? _stroke;
    private Annotation? _draft;
    private SKBitmap? _eraseBitmap;
    private SKPoint _eraseLast;
    private bool _rightDown;
    private PointF _rightStartCss;
    private SKPoint? _hoverImg;
    private readonly List<(RectangleF Rect, int Action)> _startRects = new();
    private int _startHot = -1;
    private RectangleF _editRect;
    private RectangleF _rotateLeftRect;
    private RectangleF _rotateRightRect;
    private bool _editHover;
    private bool _editDown;
    private int _rotateHover;
    private int _rotateDown;
    private ResizeHandle _hoverHandle;
    private bool _blockHover;
    private ResizeHandle _resizeHandle;
    private SKRectI _resizeOriginal;
    private SKRectI _resizeBounds;
    private Guid _movingBlockId;
    private SKRect _blockStartRect;
    private SKRect _blockCurRect;
    private Guid _movingTextId;
    private SKPoint _textStartPos;
    private RectangleF _textFlattenRect;
    private bool _textFlattenHover;
    private bool _textMoveHover;
    private bool _textBodyHover;
    private int _textButtonDown;
    private PaintState? _previewState;
    private ResizeHandle _pasteHoverHandle;
    private ResizeHandle _pasteResizeHandle;
    private bool _pasteBodyHover;
    private Guid _pasteBlockId;
    private SKRect _pasteStartRect;
    private RectangleF _pasteCancelRect;
    private RectangleF _pasteConfirmRect;
    private int _pasteButtonHover;
    private int _pasteButtonDown;

    public PaintCanvas(PaintWorkspace ws)
    {
        _ws = ws;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = Loc.T("Picture canvas");
    }

    public float Zoom => _zoom;
    public int ViewRotation => _viewRotation;

    private int ActiveRotation => _ws.Viewing ? _viewRotation : 0;

    private static (int Width, int Height) DisplaySize(PaintState state, int rotation) =>
        (rotation & 1) == 0 ? (state.Width, state.Height) : (state.Height, state.Width);

    public void OnCanvasResized(int x, int y)
    {
        if (!_fitMode) _offset = new SKPoint(_offset.X + x * _zoom, _offset.Y + y * _zoom);
    }

    private SKPoint ToImage(PointF css) => new((css.X - _offset.X) / _zoom, (css.Y - _offset.Y) / _zoom);

    private int RotateHit(PointF css) =>
        _rotateLeftRect.Contains(css) ? -1 : _rotateRightRect.Contains(css) ? 1 : 0;

    private RectangleF ImageRectCss(SKRect rect) =>
        new(_offset.X + rect.Left * _zoom, _offset.Y + rect.Top * _zoom, rect.Width * _zoom, rect.Height * _zoom);

    private RectangleF ImageRectCss(SKRectI rect) =>
        ImageRectCss(new SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom));

    private static PointF HandlePoint(RectangleF r, ResizeHandle handle) => handle switch
    {
        ResizeHandle.Left => new PointF(r.Left, r.Top + r.Height / 2f),
        ResizeHandle.Right => new PointF(r.Right, r.Top + r.Height / 2f),
        ResizeHandle.Top => new PointF(r.Left + r.Width / 2f, r.Top),
        ResizeHandle.Bottom => new PointF(r.Left + r.Width / 2f, r.Bottom),
        ResizeHandle.TopLeft => new PointF(r.Left, r.Top),
        ResizeHandle.TopRight => new PointF(r.Right, r.Top),
        ResizeHandle.BottomLeft => new PointF(r.Left, r.Bottom),
        ResizeHandle.BottomRight => new PointF(r.Right, r.Bottom),
        _ => default,
    };

    private static Cursor CursorFor(ResizeHandle handle) => handle switch
    {
        ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
        ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
        ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
        ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.Default,
    };

    private ResizeHandle HitCanvasHandle(PointF css, SKRectI bounds)
    {
        var r = ImageRectCss(bounds);
        var best = ResizeHandle.None;
        var bestDist = HandleHitRadius;
        foreach (var handle in Handles)
        {
            var d = Dist(css, HandlePoint(r, handle));
            if (d < bestDist)
            {
                bestDist = d;
                best = handle;
            }
        }
        return best;
    }

    private RectangleF BlockMoveIconRect(ImageAnnotation block)
    {
        var r = ImageRectCss(block.Rect);
        var x = MathF.Max(r.Left + MoveIconInset, r.Right - MoveIconSize - MoveIconInset);
        var y = r.Top + MoveIconInset;
        return new RectangleF(x, y, MoveIconSize, MoveIconSize);
    }

    private bool HitBlockMoveIcon(PointF css, out ImageAnnotation? block)
    {
        block = _ws.ActiveBlock;
        return block != null && BlockMoveIconRect(block).Contains(css);
    }

    private RectangleF TextFrameRect(TextAnnotation text) =>
        ImageRectCss(AnnotationGeometry.Bounds(text));

    /// <summary>The move handle sits just above the text frame so it never covers the words.</summary>
    private static RectangleF TextMoveIconRect(RectangleF frame) =>
        new(MathF.Max(frame.Left, frame.Right - MoveIconSize), MathF.Max(0f, frame.Top - MoveIconSize - 2f),
            MoveIconSize, MoveIconSize);

    /// <summary>Whether a point in CSS pixels grabs the selected text: its move handle, or its frame in the text tool.</summary>
    private bool HitActiveText(PointF css, TextAnnotation text) =>
        TextMoveIconRect(TextFrameRect(text)).Contains(css) ||
        (_ws.Tool == PaintTool.Text && TextFrameRect(text).Contains(css));

    private void BeginTextMove(SKPoint imagePoint)
    {
        if (_ws.ActiveText is not { } text) return;
        _drag = DragKind.MoveText;
        _movingTextId = text.Id;
        _textStartPos = text.Position;
        _dragStart = imagePoint;
        _textBodyHover = true;
        _textMoveHover = true;
        Capture = true;
        UpdateCursor();
        Invalidate();
    }

    private ResizeHandle HitPendingHandle(PointF css, ImageAnnotation block)
    {
        var r = ImageRectCss(block.Rect);
        var radius = MathF.Min(HandleHitRadius, MathF.Max(3f, MathF.Min(r.Width, r.Height) * 0.3f));
        var best = ResizeHandle.None;
        var bestDist = radius;
        foreach (var handle in Handles)
        {
            var d = Dist(css, HandlePoint(r, handle));
            if (d < bestDist)
            {
                bestDist = d;
                best = handle;
            }
        }
        return best;
    }

    private ImageAnnotation? HitPendingBlock(SKPoint p)
    {
        var blocks = _ws.PendingPasteBlocks;
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            var block = blocks[i];
            var r = block.Rect;
            if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom)
                return block;
        }
        return null;
    }

    private void UpdatePasteHover(PointF css)
    {
        var button = _pasteConfirmRect.Contains(css) ? 1 : _pasteCancelRect.Contains(css) ? -1 : 0;
        var selected = _ws.SelectedPendingBlock;
        var handle = selected != null ? HitPendingHandle(css, selected) : ResizeHandle.None;
        var body = handle == ResizeHandle.None && HitPendingBlock(ToImage(css)) != null;
        if (button == _pasteButtonHover && handle == _pasteHoverHandle && body == _pasteBodyHover)
            return;
        _pasteButtonHover = button;
        _pasteHoverHandle = handle;
        _pasteBodyHover = body;
        UpdateCursor();
        Invalidate();
    }

    private static SKRect ComputePendingResizeRect(SKRect original, ResizeHandle handle, SKPoint start, SKPoint cur)
    {
        var dx = MathF.Round(cur.X - start.X);
        var dy = MathF.Round(cur.Y - start.Y);
        var left = MathF.Round(original.Left);
        var top = MathF.Round(original.Top);
        var right = MathF.Round(original.Right);
        var bottom = MathF.Round(original.Bottom);
        var changesLeft = handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft;
        var changesRight = handle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight;
        var changesTop = handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight;
        var changesBottom = handle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight;
        if (changesLeft) left = Math.Clamp(left + dx, 0f, right - 1f);
        if (changesRight) right = Math.Clamp(right + dx, left + 1f, left + PaintOps.MaxCanvasSide);
        if (changesTop) top = Math.Clamp(top + dy, 0f, bottom - 1f);
        if (changesBottom) bottom = Math.Clamp(bottom + dy, top + 1f, top + PaintOps.MaxCanvasSide);
        return new SKRect(left, top, right, bottom);
    }

    private void ApplyPasteDrag(SKPoint p)
    {
        if (_pasteBlockId == Guid.Empty) return;
        if (_drag == DragKind.MovePaste)
        {
            var dx = p.X - _dragStart.X;
            var dy = p.Y - _dragStart.Y;
            var width = _pasteStartRect.Width;
            var height = _pasteStartRect.Height;
            var left = MathF.Max(0f, MathF.Round(_pasteStartRect.Left + dx));
            var top = MathF.Max(0f, MathF.Round(_pasteStartRect.Top + dy));
            _ws.UpdatePendingBlockRect(_pasteBlockId, new SKRect(left, top, left + width, top + height));
            return;
        }
        if (_drag == DragKind.ResizePaste)
        {
            var rect = ComputePendingResizeRect(_pasteStartRect, _pasteResizeHandle, _dragStart, p);
            _ws.UpdatePendingBlockRect(_pasteBlockId, rect);
        }
    }

    private static SKRectI ComputeResizeBounds(SKRectI original, ResizeHandle handle, SKPoint start, SKPoint cur)
    {
        var dx = (int)MathF.Round(cur.X - start.X);
        var dy = (int)MathF.Round(cur.Y - start.Y);
        int left = original.Left, top = original.Top, right = original.Right, bottom = original.Bottom;
        var changesLeft = handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft;
        var changesRight = handle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight;
        var changesTop = handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight;
        var changesBottom = handle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight;
        if (changesLeft) left = Math.Clamp(left + dx, right - PaintOps.MaxCanvasSide, right - 1);
        if (changesRight) right = Math.Clamp(right + dx, left + 1, left + PaintOps.MaxCanvasSide);
        if (changesTop) top = Math.Clamp(top + dy, bottom - PaintOps.MaxCanvasSide, bottom - 1);
        if (changesBottom) bottom = Math.Clamp(bottom + dy, top + 1, top + PaintOps.MaxCanvasSide);
        return new SKRectI(left, top, right, bottom);
    }

    private static bool InsideImage(PaintState state, SKPoint p) =>
        p.X >= 0 && p.Y >= 0 && p.X < state.Width && p.Y < state.Height;

    private static SKPoint ClampToImage(PaintState state, SKPoint p) =>
        new(Math.Clamp(p.X, 0, state.Width), Math.Clamp(p.Y, 0, state.Height));

    private static float Dist(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static float Dist(PointF a, PointF b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);
    private static Color Backdrop(UiTheme theme) => ChromeStyle.Mixed(theme.BgCanvas, theme.BorderStrong, 0.42f);

    // View ------------------------------------------------------------------

    public void FitToWindow()
    {
        _fitMode = true;
        FitCore();
        Invalidate();
        _ws.RefreshStatus();
    }

    private void FitCore()
    {
        var state = _ws.State;
        if (state == null)
        {
            _zoom = 1f;
            _offset = default;
            return;
        }
        var s = ChromeStyle.Scale(this);
        var cw = Width / s;
        var ch = Height / s;
        if (_ws.HasPendingPaste)
        {
            var preview = _ws.PastePreviewBounds;
            var side = FitPad;
            var availW = cw - side * 2;
            var availH = ch - PasteReserveTop - side;
            var z = cw > 1 && ch > 1 && availW > 1 && availH > 1
                ? MathF.Min(1f, MathF.Min(availW / preview.Width, availH / preview.Height))
                : 1f;
            if (!float.IsFinite(z) || z <= 0) z = 1f;
            _zoom = Math.Clamp(z, MinZoom, MaxZoom);
            _offset = new SKPoint((cw - preview.Width * _zoom) / 2,
                PasteReserveTop + MathF.Max(0, (availH - preview.Height * _zoom) / 2));
            return;
        }
        var (dw, dh) = DisplaySize(state, ActiveRotation);
        var fit = cw > 1 && ch > 1
            ? MathF.Min(1f, MathF.Min((cw - FitPad * 2) / dw, (ch - FitPad * 2) / dh))
            : 1f;
        if (!float.IsFinite(fit) || fit <= 0) fit = 1f;
        _zoom = Math.Clamp(fit, MinZoom, MaxZoom);
        _offset = new SKPoint((cw - dw * _zoom) / 2, (ch - dh * _zoom) / 2);
    }

    public void ZoomBy(float factor, PointF? anchorCss = null)
    {
        var state = _ws.State;
        if (state == null) return;
        var s = ChromeStyle.Scale(this);
        var anchor = anchorCss ?? new PointF(Width / s / 2, Height / s / 2);
        var z = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        var local = new SKPoint((anchor.X - _offset.X) / _zoom, (anchor.Y - _offset.Y) / _zoom);
        _zoom = z;
        _offset = new SKPoint(anchor.X - local.X * _zoom, anchor.Y - local.Y * _zoom);
        _fitMode = false;
        Invalidate();
        _ws.RefreshStatus();
    }

    public void ZoomTo(float zoom)
    {
        if (_ws.State == null) return;
        var s = ChromeStyle.Scale(this);
        var anchor = new PointF(Width / s / 2, Height / s / 2);
        var local = new SKPoint((anchor.X - _offset.X) / _zoom, (anchor.Y - _offset.Y) / _zoom);
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _offset = new SKPoint(anchor.X - local.X * _zoom, anchor.Y - local.Y * _zoom);
        _fitMode = false;
        Invalidate();
        _ws.RefreshStatus();
    }

    public void OnDocumentLoaded()
    {
        CancelDraft();
        _fitMode = true;
        _viewRotation = 0;
        _hoverImg = null;
        _editHover = false;
        _editDown = false;
        _rotateHover = 0;
        _rotateDown = 0;
        _rotateLeftRect = RectangleF.Empty;
        _rotateRightRect = RectangleF.Empty;
        FitCore();
        UpdateCursor();
        Invalidate();
    }

    /// <summary>The canvas framing, kept while its window is not shown.</summary>
    public PaintWorkspace.CanvasView SaveView() => new(_zoom, _offset, _fitMode, _viewRotation);

    /// <summary>Shows another window's document: its saved framing, or a fresh fit.</summary>
    public void OnDocumentSwitched(PaintWorkspace.CanvasView? view)
    {
        CancelDraft();
        _hoverImg = null;
        _editHover = false;
        _editDown = false;
        _rotateHover = 0;
        _rotateDown = 0;
        _rotateLeftRect = RectangleF.Empty;
        _rotateRightRect = RectangleF.Empty;
        if (view is { } v)
        {
            _zoom = v.Zoom;
            _offset = v.Offset;
            _fitMode = v.FitMode;
            _viewRotation = v.Rotation;
            if (_fitMode) FitCore();
        }
        else
        {
            _fitMode = true;
            _viewRotation = 0;
            FitCore();
        }
        UpdateCursor();
        Invalidate();
    }

    public void OnViewingChanged()
    {
        CancelDraft();
        _editHover = false;
        _editDown = false;
        _rotateHover = 0;
        _rotateDown = 0;
        _rotateLeftRect = RectangleF.Empty;
        _rotateRightRect = RectangleF.Empty;
        _viewRotation = 0;
        _hoverImg = null;
        _ws.SetPointer(null);
        UpdateCursor();
        Invalidate();
    }

    public int TakeViewRotation()
    {
        var rotation = _viewRotation;
        _viewRotation = 0;
        return rotation;
    }

    public void RotateView(int direction)
    {
        var state = _ws.State;
        if (state == null || !_ws.Viewing || direction == 0) return;
        var oldRotation = _viewRotation;
        var next = ((oldRotation + direction) % 4 + 4) % 4;
        if (_fitMode)
        {
            _viewRotation = next;
            FitCore();
        }
        else
        {
            var oldSize = DisplaySize(state, oldRotation);
            var newSize = DisplaySize(state, next);
            var cx = _offset.X + oldSize.Width * _zoom / 2f;
            var cy = _offset.Y + oldSize.Height * _zoom / 2f;
            _viewRotation = next;
            _offset = new SKPoint(cx - newSize.Width * _zoom / 2f, cy - newSize.Height * _zoom / 2f);
        }
        Invalidate();
    }

    public void AfterImageChanged()
    {
        CancelDraft();
        if (_fitMode) FitCore();
        UpdateCursor();
        Invalidate();
        _ws.RefreshStatus();
    }

    public void OnPasteChanged(bool refit)
    {
        CancelDraft();
        _hoverImg = null;
        _ws.SetPointer(null);
        if (refit)
        {
            _fitMode = true;
            _viewRotation = 0;
            FitCore();
        }
        UpdateCursor();
        Invalidate();
        _ws.RefreshStatus();
    }

    public void OnToolChanged() => UpdateCursor();

    public void CancelDraft()
    {
        _drag = DragKind.None;
        _draft = null;
        _stroke = null;
        _eraseBitmap?.Dispose();
        _eraseBitmap = null;
        _rightDown = false;
        _editDown = false;
        _rotateDown = 0;
        _hoverHandle = ResizeHandle.None;
        _blockHover = false;
        _resizeHandle = ResizeHandle.None;
        _resizeBounds = default;
        _movingBlockId = Guid.Empty;
        _blockStartRect = default;
        _blockCurRect = default;
        _movingTextId = Guid.Empty;
        _textStartPos = default;
        _textFlattenRect = RectangleF.Empty;
        _textFlattenHover = false;
        _textMoveHover = false;
        _textBodyHover = false;
        _textButtonDown = 0;
        _previewState = null;
        _pasteHoverHandle = ResizeHandle.None;
        _pasteResizeHandle = ResizeHandle.None;
        _pasteBodyHover = false;
        _pasteBlockId = Guid.Empty;
        _pasteStartRect = default;
        _pasteCancelRect = RectangleF.Empty;
        _pasteConfirmRect = RectangleF.Empty;
        _pasteButtonHover = 0;
        _pasteButtonDown = 0;
        if (Capture) Capture = false;
        UpdateCursor();
    }

    internal void UpdateCursor()
    {
        if (_ws.State == null)
        {
            Cursor = Cursors.Default;
            return;
        }
        if (_ws.Viewing)
        {
            Cursor = _drag == DragKind.Pan ? Cursors.SizeAll : _editHover || _rotateHover != 0 ? Cursors.Hand : Cursors.Default;
            return;
        }
        if (_ws.HasPendingPaste)
        {
            if (_drag == DragKind.Pan)
            {
                Cursor = Cursors.SizeAll;
                return;
            }
            var handle = _drag == DragKind.ResizePaste
                ? _pasteResizeHandle
                : _drag == DragKind.None ? _pasteHoverHandle : ResizeHandle.None;
            if (handle != ResizeHandle.None)
            {
                Cursor = CursorFor(handle);
                return;
            }
            if (_drag == DragKind.MovePaste || (_drag == DragKind.None && _pasteBodyHover))
            {
                Cursor = Cursors.SizeAll;
                return;
            }
            Cursor = _drag == DragKind.None && _pasteButtonHover != 0 ? Cursors.Hand : Cursors.Default;
            return;
        }
        if (_drag == DragKind.Pan || _drag == DragKind.MoveBlock || _blockHover ||
            _drag == DragKind.MoveText || _textMoveHover || _textBodyHover)
        {
            Cursor = Cursors.SizeAll;
            return;
        }
        if (_drag == DragKind.CanvasResize)
        {
            Cursor = CursorFor(_resizeHandle);
            return;
        }
        if (_hoverHandle != ResizeHandle.None)
        {
            Cursor = CursorFor(_hoverHandle);
            return;
        }
        if (_textFlattenHover || _textButtonDown != 0)
        {
            Cursor = Cursors.Hand;
            return;
        }
        Cursor = _ws.Tool switch
        {
            PaintTool.Text => Cursors.IBeam,
            PaintTool.Pen or PaintTool.Eraser or PaintTool.Fill or PaintTool.Picker => Cursors.Cross,
            _ => Cursors.Cross,
        };
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_fitMode) FitCore();
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        _surface?.Dispose();
        _surface = null;
        _bitmap = null;
        if (_fitMode) FitCore();
        Invalidate();
    }

    // Painting --------------------------------------------------------------

    private bool EnsureSurface(int w, int h)
    {
        if (_surface != null && _bitmap != null && _bitmap.PixelWidth == w && _bitmap.PixelHeight == h) return true;
        _surface?.Dispose();
        _surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        _bitmap = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32, null);
        return _surface != null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var w = Width;
        var h = Height;
        if (w <= 0 || h <= 0) return;
        var theme = ThemeManager.Active;
        var s = ChromeStyle.Scale(this);
        var backdrop = Backdrop(theme);
        using (var bg = new SolidBrush(backdrop)) g.FillRectangle(bg, 0, 0, w, h);
        var state = _ws.State;
        if (state == null)
        {
            _editRect = RectangleF.Empty;
            _rotateLeftRect = RectangleF.Empty;
            _rotateRightRect = RectangleF.Empty;
            _pasteCancelRect = RectangleF.Empty;
            _pasteConfirmRect = RectangleF.Empty;
            ChromeStyle.BeginScale(g, this);
            PaintStartScreen(g, w / s, h / s, theme);
            return;
        }
        state = _previewState ?? state;
        var ds = (float)(DeviceDpi / 96.0);
        var sc = s * ds;
        var wPx = Math.Max(1, (int)Math.Round(w * ds));
        var hPx = Math.Max(1, (int)Math.Round(h * ds));
        if (!EnsureSurface(wPx, hPx)) return;
        var canvas = _surface!.Canvas;
        canvas.Clear(ToSk(backdrop));

        var sx = _offset.X * sc;
        var sy = _offset.Y * sc;
        var scaleDev = _zoom * sc;
        var rotation = ActiveRotation;
        var previewing = _ws.HasPendingPaste;
        int dispW, dispH;
        if (previewing)
        {
            var preview = _ws.PastePreviewBounds;
            dispW = preview.Width;
            dispH = preview.Height;
        }
        else
        {
            (dispW, dispH) = DisplaySize(state, rotation);
        }
        var resizing = _drag == DragKind.CanvasResize && _resizeBounds.Width > 0 && _resizeBounds.Height > 0;
        var bounds = resizing
            ? new SKRect(_resizeBounds.Left, _resizeBounds.Top, _resizeBounds.Right, _resizeBounds.Bottom)
            : new SKRect(0, 0, dispW, dispH);
        var imgDev = new SKRect(sx + bounds.Left * scaleDev, sy + bounds.Top * scaleDev,
            sx + bounds.Right * scaleDev, sy + bounds.Bottom * scaleDev);
        var light = theme.BgCanvas.R + theme.BgCanvas.G + theme.BgCanvas.B > 380;
        var c1 = light ? new SKColor(255, 255, 255) : new SKColor(0x3B, 0x3F, 0x46);
        var c2 = light ? new SKColor(0xE4, 0xE4, 0xE4) : new SKColor(0x46, 0x4B, 0x54);
        DrawCheckerboard(canvas, SKRect.Intersect(imgDev, new SKRect(0, 0, wPx, hPx)), sx, sy, CheckerCss * sc, c1, c2);

        canvas.Save();
        canvas.Translate(sx, sy);
        canvas.Scale(scaleDev, scaleDev);
        canvas.ClipRect(bounds);
        var sampling = new SKSamplingOptions(scaleDev >= 1f ? SKFilterMode.Nearest : SKFilterMode.Linear);
        if (_eraseBitmap != null)
        {
            var full = new SKRect(0, 0, state.Width, state.Height);
            canvas.DrawBitmap(_eraseBitmap, full, full, sampling, null);
        }
        else
        {
            if (rotation != 0)
            {
                canvas.Save();
                switch (rotation)
                {
                    case 1:
                        canvas.Translate(dispW, 0);
                        canvas.RotateDegrees(90);
                        break;
                    case 2:
                        canvas.Translate(dispW, dispH);
                        canvas.RotateDegrees(180);
                        break;
                    case 3:
                        canvas.Translate(0, dispH);
                        canvas.RotateDegrees(-90);
                        break;
                }
            }
            PaintRenderer.Draw(canvas, state, sampling);
            if (previewing)
            {
                foreach (var block in _ws.PendingPasteBlocks)
                    AnnotationPainter.DrawImage(canvas, block);
            }
            if (_draft != null) AnnotationPainter.Draw(canvas, _draft, state.Base);
            if (rotation != 0) canvas.Restore();
        }
        canvas.Restore();

        if (_drag is DragKind.Crop or DragKind.Cut or DragKind.Copy) DrawCropOverlay(canvas, state, sc, wPx, hPx, ds);
        canvas.Flush();

        using (var image = _surface.Snapshot())
        {
            var bmp = _bitmap!;
            bmp.Lock();
            try
            {
                image.ReadPixels(new SKImageInfo(wPx, hPx, SKColorType.Bgra8888, SKAlphaType.Premul),
                    bmp.BackBuffer, bmp.BackBufferStride, 0, 0);
                bmp.AddDirtyRect(new System.Windows.Int32Rect(0, 0, wPx, hPx));
            }
            finally
            {
                bmp.Unlock();
            }
        }
        g.DrawImage(_bitmap!, new RectangleF(0, 0, w, h));
        if (_ws.Viewing)
        {
            DrawEditButton(g, w / s, theme);
        }
        else
        {
            _editRect = RectangleF.Empty;
            _rotateLeftRect = RectangleF.Empty;
            _rotateRightRect = RectangleF.Empty;
            DrawCanvasOverlays(g, w / s, h / s, theme, state);
        }
    }

    private void DrawCanvasOverlays(UiGraphics g, float wCss, float hCss, UiTheme theme, PaintState state)
    {
        ChromeStyle.BeginScale(g, this);
        if (_ws.HasPendingPaste)
        {
            DrawPendingPasteOverlays(g, wCss, theme);
            return;
        }
        _pasteCancelRect = RectangleF.Empty;
        _pasteConfirmRect = RectangleF.Empty;
        _textFlattenRect = RectangleF.Empty;
        var resizing = _drag == DragKind.CanvasResize && _resizeBounds.Width > 0 && _resizeBounds.Height > 0;
        var bounds = resizing ? _resizeBounds : new SKRectI(0, 0, state.Width, state.Height);
        var r = ImageRectCss(bounds);
        if (resizing)
        {
            using var pen = new Pen(theme.Accent, 1.5f);
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
        foreach (var handle in Handles)
        {
            var point = HandlePoint(r, handle);
            var hot = resizing ? handle == _resizeHandle : handle == _hoverHandle;
            var box = new RectangleF(point.X - HandleSize / 2f, point.Y - HandleSize / 2f, HandleSize, HandleSize);
            ChromeStyle.Box(g, box, 2f, hot ? theme.Accent : theme.BgElev, hot ? theme.AccentStrong : theme.Accent, 1.2f);
        }
        if (!resizing && _ws.ActiveBlockIn(state) is { } block)
            DrawBlockMoveIcon(g, theme, block);
        if (!resizing && _ws.ActiveTextIn(state) is { } text)
            DrawTextSelection(g, wCss, hCss, theme, text);
        if (resizing)
        {
            var label = Loc.F("{0} × {1} px", bounds.Width, bounds.Height);
            var font = ChromeStyle.Ui(11.5f, bold: true);
            var tw = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width);
            var lx = Math.Clamp(r.Right + 8f, 4f, MathF.Max(4f, wCss - tw - 20f));
            var ly = Math.Clamp(r.Bottom + 8f, 4f, MathF.Max(4f, hCss - 26f));
            var pill = new RectangleF(lx, ly, tw + 16f, 24f);
            ChromeStyle.Box(g, pill, 4f, theme.BgElev, theme.Border);
            ChromeStyle.Text(g, label, font, theme.Fg, pill, StringAlignment.Center, ellipsis: false);
        }
    }

    private void DrawPendingPasteOverlays(UiGraphics g, float wCss, UiTheme theme)
    {
        var selected = _ws.SelectedPendingBlock;
        foreach (var block in _ws.PendingPasteBlocks)
        {
            var r = ImageRectCss(block.Rect);
            if (selected != null && block.Id == selected.Id)
            {
                using var pen = new Pen(theme.Accent, 2f);
                g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            }
            else
            {
                using var pen = new Pen(theme.Accent, 1.2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
                g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            }
        }
        if (selected != null)
        {
            var r = ImageRectCss(selected.Rect);
            foreach (var handle in Handles)
            {
                var point = HandlePoint(r, handle);
                var hot = (_drag == DragKind.ResizePaste && handle == _pasteResizeHandle) ||
                          (_drag == DragKind.None && handle == _pasteHoverHandle);
                var box = new RectangleF(point.X - HandleSize / 2f, point.Y - HandleSize / 2f, HandleSize, HandleSize);
                ChromeStyle.Box(g, box, 2f, hot ? theme.Accent : theme.BgElev,
                    hot ? theme.AccentStrong : theme.Accent, 1.2f);
            }
        }
        DrawPasteBar(g, wCss, theme);
    }

    private void DrawPasteBar(UiGraphics g, float wCss, UiTheme theme)
    {
        const string hint = "Pasted pictures: drag to move, drag handles to resize or stretch; paste more or click OK.";
        const string cancelLabel = "Cancel";
        const string okLabel = "OK";
        var font = ChromeStyle.Ui(12f);
        var buttonFont = ChromeStyle.Ui(12f, bold: true);
        var hintW = (float)Math.Ceiling(ChromeStyle.Measure(g, hint, font).Width);
        var cancelW = MathF.Max(64f, (float)Math.Ceiling(ChromeStyle.Measure(g, cancelLabel, buttonFont).Width) + 24f);
        var okW = MathF.Max(56f, (float)Math.Ceiling(ChromeStyle.Measure(g, okLabel, buttonFont).Width) + 24f);
        const float pad = 10f, gap = 8f;
        var barW = pad + hintW + gap * 2 + cancelW + okW + pad;
        if (barW > wCss - 16f)
            barW = MathF.Max(pad * 2 + cancelW + okW + gap * 2, wCss - 16f);
        var barX = MathF.Max(8f, (wCss - barW) / 2f);
        var bar = new RectangleF(barX, PasteBarTop, barW, PasteBarHeight);
        ChromeStyle.Box(g, bar, 8f, theme.BgElev, theme.BorderStrong);
        var hintRect = new RectangleF(bar.X + pad, bar.Y,
            MathF.Max(0f, barW - pad * 2 - cancelW - okW - gap * 2), PasteBarHeight);
        ChromeStyle.Text(g, hint, font, theme.FgMuted, hintRect, StringAlignment.Near, ellipsis: true);
        const float buttonH = 26f;
        var cancelRect = new RectangleF(hintRect.Right + gap, bar.Y + (PasteBarHeight - buttonH) / 2f, cancelW, buttonH);
        var okRect = new RectangleF(cancelRect.Right + gap, bar.Y + (PasteBarHeight - buttonH) / 2f, okW, buttonH);
        _pasteCancelRect = cancelRect;
        _pasteConfirmRect = okRect;
        var cancelHot = _pasteButtonHover == -1 || _pasteButtonDown == -1;
        var okHot = _pasteButtonHover == 1 || _pasteButtonDown == 1;
        ChromeStyle.Box(g, cancelRect, 6f, cancelHot ? theme.BgHover : theme.BgPanel,
            cancelHot ? theme.Accent : theme.BorderStrong);
        ChromeStyle.Text(g, cancelLabel, buttonFont, theme.Fg, cancelRect, StringAlignment.Center, ellipsis: false);
        var okFill = okHot ? theme.AccentStrong : theme.Accent;
        ChromeStyle.Box(g, okRect, 6f, okFill, okFill);
        ChromeStyle.Text(g, okLabel, buttonFont, theme.AccentFg, okRect, StringAlignment.Center, ellipsis: false);
    }

    private void DrawBlockMoveIcon(UiGraphics g, UiTheme theme, ImageAnnotation block)
    {
        var rect = BlockMoveIconRect(block);
        var hot = _blockHover || _drag == DragKind.MoveBlock;
        ChromeStyle.Box(g, rect, rect.Width / 2f, hot ? theme.Accent : theme.BgElev,
            hot ? theme.AccentStrong : theme.Accent, 1.5f);
        ChromeStyle.Icon(g, "move", RectangleF.Inflate(rect, -5f, -5f), hot ? theme.AccentFg : theme.Fg);
    }

    /// <summary>
    /// The selected text block stays an object: a dashed frame, a move handle above it and a
    /// "bake into picture" button below it. Only that button, or the same command in the
    /// right-click menu, turns the text into pixels.
    /// </summary>
    private void DrawTextSelection(UiGraphics g, float wCss, float hCss, UiTheme theme, TextAnnotation text)
    {
        var frame = TextFrameRect(text);
        var moving = _drag == DragKind.MoveText || _previewState != null;
        using (var pen = new Pen(moving ? theme.AccentStrong : theme.Accent, 1.4f)
               {
                   DashStyle = System.Drawing.Drawing2D.DashStyle.Dash,
               })
            g.DrawRectangle(pen, frame.X - 2f, frame.Y - 2f, frame.Width + 4f, frame.Height + 4f);
        var handle = TextMoveIconRect(frame);
        var handleHot = _textMoveHover || _drag == DragKind.MoveText;
        ChromeStyle.Box(g, handle, handle.Width / 2f, handleHot ? theme.Accent : theme.BgElev,
            handleHot ? theme.AccentStrong : theme.Accent, 1.5f);
        ChromeStyle.Icon(g, "move", RectangleF.Inflate(handle, -5f, -5f), handleHot ? theme.AccentFg : theme.Fg);
        var label = Loc.T("Bake into picture");
        var font = ChromeStyle.Ui(11.5f, bold: true);
        var textW = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width);
        var pillW = textW + 20f;
        var x = Math.Clamp(frame.Right - pillW, 4f, MathF.Max(4f, wCss - pillW - 4f));
        var y = Math.Clamp(frame.Bottom + 6f, 4f, MathF.Max(4f, hCss - 26f));
        var pill = new RectangleF(x, y, pillW, 24f);
        _textFlattenRect = pill;
        var pillHot = _textFlattenHover || _textButtonDown == 1;
        ChromeStyle.Box(g, pill, 6f, pillHot ? theme.Accent : theme.BgElev,
            pillHot ? theme.AccentStrong : theme.Accent, 1.2f);
        ChromeStyle.Text(g, label, font, pillHot ? theme.AccentFg : theme.Fg, pill, StringAlignment.Center,
            ellipsis: false);
    }

    private void DrawEditButton(UiGraphics g, float wCss, UiTheme theme)
    {
        var font = ChromeStyle.Ui(13, bold: true);
        ChromeStyle.BeginScale(g, this);
        const string label = "Edit";
        const float iconSize = 16, gap = 8, padX = 14, height = 38;
        var textW = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width);
        var width = padX * 2 + iconSize + gap + textW;
        var rect = new RectangleF(MathF.Max(12f, wCss - 22f - width), 16f, width, height);
        _editRect = rect;
        var fill = _editHover ? theme.AccentStrong : theme.Accent;
        ChromeStyle.Box(g, rect, 8f, fill, fill);
        ChromeStyle.Icon(g, "pencil", new RectangleF(rect.X + padX, rect.Y + (height - iconSize) / 2, iconSize, iconSize), theme.AccentFg);
        ChromeStyle.Text(g, label, font, theme.AccentFg,
            new RectangleF(rect.X + padX + iconSize + gap, rect.Y, textW + 2, height), StringAlignment.Near, ellipsis: false);
        const float rotateHeight = 36f, rotateGap = 8f;
        var rotateY = rect.Bottom + 8f;
        var rotateWidth = MathF.Floor((rect.Width - rotateGap) / 2f);
        _rotateLeftRect = new RectangleF(rect.X, rotateY, rotateWidth, rotateHeight);
        _rotateRightRect = new RectangleF(rect.Right - rotateWidth, rotateY, rotateWidth, rotateHeight);
        DrawViewIconButton(g, theme, _rotateLeftRect, "rotate-ccw", _rotateHover == -1);
        DrawViewIconButton(g, theme, _rotateRightRect, "rotate-cw", _rotateHover == 1);
    }

    private static void DrawViewIconButton(UiGraphics g, UiTheme theme, RectangleF rect, string icon, bool hot)
    {
        var fill = hot ? theme.AccentStrong : theme.BgElev;
        var border = hot ? theme.AccentStrong : theme.BorderStrong;
        var fg = hot ? theme.AccentFg : theme.Fg;
        ChromeStyle.Box(g, rect, 8f, fill, border);
        const float iconSize = 18f;
        ChromeStyle.Icon(g, icon,
            new RectangleF(rect.X + (rect.Width - iconSize) / 2f, rect.Y + (rect.Height - iconSize) / 2f, iconSize, iconSize), fg);
    }

    private static void DrawCheckerboard(SKCanvas canvas, SKRect visible, float originX, float originY, float cell, SKColor c1, SKColor c2)
    {
        if (visible.Width <= 0 || visible.Height <= 0 || cell <= 0) return;
        var ix0 = (int)MathF.Floor((visible.Left - originX) / cell);
        var iy0 = (int)MathF.Floor((visible.Top - originY) / cell);
        var ix1 = (int)MathF.Ceiling((visible.Right - originX) / cell);
        var iy1 = (int)MathF.Ceiling((visible.Bottom - originY) / cell);
        using var p1 = new SKPaint { Color = c1, Style = SKPaintStyle.Fill };
        using var p2 = new SKPaint { Color = c2, Style = SKPaintStyle.Fill };
        for (var iy = iy0; iy < iy1; iy++)
        for (var ix = ix0; ix < ix1; ix++)
        {
            var r = SKRect.Intersect(new SKRect(originX + ix * cell, originY + iy * cell, originX + (ix + 1) * cell, originY + (iy + 1) * cell), visible);
            if (r.Width <= 0 || r.Height <= 0) continue;
            canvas.DrawRect(r, ((ix + iy) & 1) == 0 ? p1 : p2);
        }
    }

    private void DrawCropOverlay(SKCanvas canvas, PaintState state, float sc, float wPx, float hPx, float ds)
    {
        var r = ShapeRect(_dragStart, _dragCur, false);
        var crop = SKRect.Intersect(r, new SKRect(0, 0, state.Width, state.Height));
        if (crop.Width < 0.5f || crop.Height < 0.5f) return;
        var scaleDev = _zoom * sc;
        var dev = new SKRect(_offset.X * sc + crop.Left * scaleDev, _offset.Y * sc + crop.Top * scaleDev,
            _offset.X * sc + crop.Right * scaleDev, _offset.Y * sc + crop.Bottom * scaleDev);
        float w = wPx, h = hPx;
        using var dim = new SKPaint { Color = new SKColor(0, 0, 0, 110), Style = SKPaintStyle.Fill };
        canvas.DrawRect(new SKRect(0, 0, w, MathF.Max(0, dev.Top)), dim);
        canvas.DrawRect(new SKRect(0, MathF.Min(h, dev.Bottom), w, h), dim);
        canvas.DrawRect(new SKRect(0, MathF.Max(0, dev.Top), MathF.Max(0, dev.Left), MathF.Min(h, dev.Bottom)), dim);
        canvas.DrawRect(new SKRect(MathF.Min(w, dev.Right), MathF.Max(0, dev.Top), w, MathF.Min(h, dev.Bottom)), dim);
        using var frame = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * ds, IsAntialias = true };
        canvas.DrawRect(dev, frame);
        using var effect = SKPathEffect.CreateDash(new float[] { 6 * ds, 4 * ds }, 0);
        using var dash = new SKPaint { Color = new SKColor(0x1E, 0x88, 0xE5), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * ds, IsAntialias = true, PathEffect = effect };
        canvas.DrawRect(dev, dash);
    }

    private void PaintStartScreen(UiGraphics g, float wCss, float hCss, UiTheme theme)
    {
        _startRects.Clear();
        var title = "No picture open";
        var titleFont = ChromeStyle.Ui(18, bold: true);
        var cy = MathF.Max(36, hCss / 2 - 82);
        ChromeStyle.Text(g, title, titleFont, theme.Fg, new RectangleF(0, cy, wCss, 30), StringAlignment.Center, ellipsis: false);
        ChromeStyle.Text(g, "Create a new picture, open an image file, or paste from the clipboard to start painting.", ChromeStyle.Ui(12.5f), theme.FgMuted,
            new RectangleF(0, cy + 32, wCss, 22), StringAlignment.Center, ellipsis: false);
        const float bw = 172, bh = 40, gap = 14;
        var bx = (wCss - (bw * 3 + gap * 2)) / 2;
        var by = cy + 74;
        var newR = new RectangleF(bx, by, bw, bh);
        var openR = new RectangleF(bx + bw + gap, by, bw, bh);
        var pasteR = new RectangleF(bx + (bw + gap) * 2, by, bw, bh);
        _startRects.Add((newR, 0));
        _startRects.Add((openR, 1));
        _startRects.Add((pasteR, 2));
        PaintStartButton(g, theme, newR, "New picture", "file-plus", true, _startHot == 0);
        PaintStartButton(g, theme, openR, "Open picture...", "folder-open", false, _startHot == 1);
        PaintStartButton(g, theme, pasteR, "Paste from clipboard", "paste", false, _startHot == 2);
        ChromeStyle.Text(g, "Supported: PNG, JPG, BMP, GIF and WebP.", ChromeStyle.Ui(11.5f), theme.FgFaint,
            new RectangleF(0, by + bh + 18, wCss, 20), StringAlignment.Center, ellipsis: false);
    }

    private static void PaintStartButton(UiGraphics g, UiTheme theme, RectangleF r, string label, string icon, bool primary, bool hot)
    {
        Color fill, border, fg;
        if (primary)
        {
            fill = hot ? theme.AccentStrong : theme.Accent;
            border = fill;
            fg = theme.AccentFg;
        }
        else
        {
            fill = hot ? theme.BgHover : theme.BgPanel;
            border = theme.BorderStrong;
            fg = theme.Fg;
        }
        ChromeStyle.Box(g, r, 6, fill, border);
        var font = ChromeStyle.Ui(13, bold: true);
        var tw = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width);
        const float iconSz = 16, gap = 8;
        var x = r.X + (r.Width - (iconSz + gap + tw)) / 2;
        ChromeStyle.Icon(g, icon, new RectangleF(x, r.Y + (r.Height - iconSz) / 2, iconSz, iconSz), fg);
        ChromeStyle.Text(g, label, font, fg, new RectangleF(x + iconSz + gap, r.Y, tw + 2, r.Height), StringAlignment.Near, ellipsis: false);
    }

    private int StartHit(PointF css)
    {
        for (var i = 0; i < _startRects.Count; i++)
            if (_startRects[i].Rect.Contains(css)) return _startRects[i].Action;
        return -1;
    }

    // Input -----------------------------------------------------------------

    private float EraserWidth() => MathF.Max(10f, _ws.StrokeWidth * 4f);

    private bool ShiftDown => (ModifierKeys & Keys.Shift) != 0;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        var s = ChromeStyle.Scale(this);
        var css = new PointF(e.X / s, e.Y / s);
        if (e.Button == MouseButtons.Right)
        {
            _rightDown = true;
            _rightStartCss = css;
            return;
        }
        var state = _ws.State;
        if (state == null) return;
        if (_ws.Viewing)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_editRect.Contains(css))
                {
                    _editDown = true;
                    return;
                }
                var rotate = RotateHit(css);
                if (rotate != 0)
                {
                    _rotateDown = rotate;
                    return;
                }
            }
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle)
            {
                _drag = DragKind.Pan;
                _panLastCss = css;
                Capture = true;
                UpdateCursor();
            }
            return;
        }
        if (e.Button == MouseButtons.Middle)
        {
            _drag = DragKind.Pan;
            _panLastCss = css;
            Capture = true;
            UpdateCursor();
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (_ws.HasPendingPaste)
        {
            if (_pasteConfirmRect.Contains(css))
            {
                _pasteButtonDown = 1;
                _pasteButtonHover = 1;
                Capture = true;
                UpdateCursor();
                Invalidate();
                return;
            }
            if (_pasteCancelRect.Contains(css))
            {
                _pasteButtonDown = -1;
                _pasteButtonHover = -1;
                Capture = true;
                UpdateCursor();
                Invalidate();
                return;
            }
            _dragStart = ToImage(css);
            _dragStartCss = css;
            var selected = _ws.SelectedPendingBlock;
            if (selected != null)
            {
                var resizeHandle = HitPendingHandle(css, selected);
                if (resizeHandle != ResizeHandle.None)
                {
                    _drag = DragKind.ResizePaste;
                    _pasteResizeHandle = resizeHandle;
                    _pasteHoverHandle = resizeHandle;
                    _pasteBodyHover = false;
                    _pasteBlockId = selected.Id;
                    _pasteStartRect = selected.Rect;
                    Capture = true;
                    UpdateCursor();
                    Invalidate();
                    return;
                }
            }
            var hit = HitPendingBlock(_dragStart);
            if (hit != null)
            {
                if (selected == null || selected.Id != hit.Id)
                    _ws.SelectPendingBlock(hit.Id);
                hit = _ws.SelectedPendingBlock ?? hit;
                _drag = DragKind.MovePaste;
                _pasteBlockId = hit.Id;
                _pasteStartRect = hit.Rect;
                _pasteHoverHandle = ResizeHandle.None;
                _pasteBodyHover = true;
                _pasteButtonHover = 0;
                Capture = true;
                UpdateCursor();
                Invalidate();
                return;
            }
            _ws.SelectPendingBlock(null);
            _pasteHoverHandle = ResizeHandle.None;
            _pasteBodyHover = false;
            _pasteButtonHover = 0;
            UpdateCursor();
            Invalidate();
            return;
        }
        _dragStartCss = css;
        var p = ToImage(css);
        _dragStart = p;
        _dragCur = p;
        if (_ws.ActiveTextIn(state) is { } activeText)
        {
            if (_textFlattenRect.Contains(css))
            {
                _textButtonDown = 1;
                _textFlattenHover = true;
                Capture = true;
                UpdateCursor();
                Invalidate();
                return;
            }
            if (HitActiveText(css, activeText))
            {
                BeginTextMove(p);
                return;
            }
        }
        if (_ws.Tool == PaintTool.Text)
        {
            if (_ws.TextAt(p) is { } hit)
            {
                _ws.SelectText(hit);
                if (e.Clicks > 1)
                {
                    _ws.EditActiveText();
                    return;
                }
                BeginTextMove(p);
                return;
            }
            if (InsideImage(state, p))
            {
                _ws.SelectText(null);
                _ws.AddTextAt(ClampToImage(state, p));
                return;
            }
        }
        else if (_ws.ActiveTextIn(state) != null)
        {
            // Another tool was picked up while a text stayed selected: clicking the canvas puts
            // the tools back in charge and lets the text be baked from its button until then.
            _ws.SelectText(null);
        }
        if (HitBlockMoveIcon(css, out var block))
        {
            _drag = DragKind.MoveBlock;
            _movingBlockId = block!.Id;
            _blockStartRect = block.Rect;
            _blockCurRect = block.Rect;
            _blockHover = true;
            _hoverHandle = ResizeHandle.None;
            Capture = true;
            UpdateCursor();
            return;
        }
        var handle = HitCanvasHandle(css, new SKRectI(0, 0, state.Width, state.Height));
        if (handle != ResizeHandle.None)
        {
            _drag = DragKind.CanvasResize;
            _resizeHandle = handle;
            _resizeOriginal = new SKRectI(0, 0, state.Width, state.Height);
            _resizeBounds = _resizeOriginal;
            _hoverHandle = ResizeHandle.None;
            _blockHover = false;
            Capture = true;
            UpdateCursor();
            Invalidate();
            return;
        }
        switch (_ws.Tool)
        {
            case PaintTool.Pen:
                _drag = DragKind.Pen;
                _stroke = new List<SKPoint> { p };
                _draft = new PenAnnotation(new List<SKPoint>(_stroke), _ws.Color, _ws.StrokeWidth);
                Capture = true;
                Invalidate();
                break;
            case PaintTool.Eraser:
                _drag = DragKind.Erase;
                _eraseBitmap = PaintRenderer.Render(state);
                _eraseLast = p;
                PixelTools.StrokePath(_eraseBitmap, new[] { p }, SKColors.Transparent, EraserWidth(), erase: true);
                Capture = true;
                Invalidate();
                break;
            case PaintTool.Fill:
                if (InsideImage(state, p)) _ws.FillAt(p);
                break;
            case PaintTool.Picker:
                if (InsideImage(state, p)) _ws.PickAt(p);
                break;
            case PaintTool.Text:
                if (InsideImage(state, p)) _ws.AddTextAt(ClampToImage(state, p));
                break;
            case PaintTool.Number:
                if (InsideImage(state, p)) _ws.AddNumberAt(ClampToImage(state, p));
                break;
            case PaintTool.Copy:
                _drag = DragKind.Copy;
                Capture = true;
                Invalidate();
                break;
            case PaintTool.Cut:
                _drag = DragKind.Cut;
                Capture = true;
                Invalidate();
                break;
            case PaintTool.Crop:
                _drag = DragKind.Crop;
                Capture = true;
                Invalidate();
                break;
            default:
                _drag = DragKind.Shape;
                _draft = BuildDraft(p, p, false);
                Capture = true;
                Invalidate();
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var css = new PointF(e.X / s, e.Y / s);
        var state = _ws.State;
        if (state == null)
        {
            var hit = StartHit(css);
            if (hit != _startHot)
            {
                _startHot = hit;
                Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            return;
        }
        if (_ws.Viewing)
        {
            var overEdit = _editRect.Contains(css);
            var overRotate = RotateHit(css);
            if (overEdit != _editHover || overRotate != _rotateHover)
            {
                _editHover = overEdit;
                _rotateHover = overRotate;
                UpdateCursor();
                Invalidate();
            }
            if (_drag == DragKind.Pan)
            {
                _offset = new SKPoint(_offset.X + (css.X - _panLastCss.X), _offset.Y + (css.Y - _panLastCss.Y));
                _panLastCss = css;
                _fitMode = false;
                Invalidate();
            }
            base.OnMouseMove(e);
            return;
        }
        if (_ws.HasPendingPaste)
        {
            if (_drag == DragKind.Pan)
            {
                _offset = new SKPoint(_offset.X + (css.X - _panLastCss.X), _offset.Y + (css.Y - _panLastCss.Y));
                _panLastCss = css;
                _fitMode = false;
                Invalidate();
            }
            else if (_drag == DragKind.MovePaste || _drag == DragKind.ResizePaste)
            {
                ApplyPasteDrag(ToImage(css));
            }
            else if (_drag == DragKind.None)
            {
                UpdatePasteHover(css);
            }
            base.OnMouseMove(e);
            return;
        }
        var p = ToImage(css);
        if (_drag == DragKind.None)
        {
            var overBlock = _ws.ActiveBlockIn(state) is { } active && BlockMoveIconRect(active).Contains(css);
            var overHandle = overBlock
                ? ResizeHandle.None
                : HitCanvasHandle(css, new SKRectI(0, 0, state.Width, state.Height));
            var overBakeText = _textFlattenRect != RectangleF.Empty && _textFlattenRect.Contains(css);
            var overMoveText = _ws.ActiveTextIn(state) is { } text && HitActiveText(css, text) &&
                               !overBakeText;
            if (overBlock != _blockHover || overHandle != _hoverHandle || overBakeText != _textFlattenHover ||
                overMoveText != _textMoveHover || overMoveText != _textBodyHover)
            {
                _blockHover = overBlock;
                _hoverHandle = overHandle;
                _textFlattenHover = overBakeText;
                _textMoveHover = overMoveText;
                _textBodyHover = overMoveText;
                UpdateCursor();
                Invalidate();
            }
        }
        if (InsideImage(state, p))
        {
            var ip = new SKPoint(MathF.Floor(p.X), MathF.Floor(p.Y));
            if (_hoverImg != ip)
            {
                _hoverImg = ip;
                _ws.SetPointer(ip);
            }
        }
        else if (_hoverImg != null)
        {
            _hoverImg = null;
            _ws.SetPointer(null);
        }
        switch (_drag)
        {
            case DragKind.Pan:
                _offset = new SKPoint(_offset.X + (css.X - _panLastCss.X), _offset.Y + (css.Y - _panLastCss.Y));
                _panLastCss = css;
                _fitMode = false;
                Invalidate();
                break;
            case DragKind.Pen:
                if (_stroke != null && Dist(_stroke[^1], p) >= MathF.Max(0.05f, 0.6f / _zoom))
                {
                    _stroke.Add(p);
                    _draft = new PenAnnotation(_stroke.ToArray(), _ws.Color, _ws.StrokeWidth);
                    Invalidate();
                }
                break;
            case DragKind.Erase:
                if (_eraseBitmap != null)
                {
                    PixelTools.StrokeLine(_eraseBitmap, _eraseLast, p, SKColors.Transparent, EraserWidth(), erase: true);
                    _eraseLast = p;
                    Invalidate();
                }
                break;
            case DragKind.Shape:
                _dragCur = p;
                _draft = BuildDraft(_dragStart, p, ShiftDown);
                Invalidate();
                break;
            case DragKind.Crop:
            case DragKind.Cut:
            case DragKind.Copy:
                _dragCur = p;
                Invalidate();
                break;
            case DragKind.MoveBlock:
                if (_ws.ActiveBlockIn(state) is { } moving)
                {
                    var dx = p.X - _dragStart.X;
                    var dy = p.Y - _dragStart.Y;
                    _blockCurRect = PaintOps.ClampImageRect(new SKRect(
                        _blockStartRect.Left + dx, _blockStartRect.Top + dy,
                        _blockStartRect.Left + dx + moving.Image.Width, _blockStartRect.Top + dy + moving.Image.Height),
                        state.Width, state.Height);
                    _previewState = state.ReplaceAnnotation(moving, moving.WithRect(_blockCurRect));
                    Invalidate();
                }
                break;
            case DragKind.CanvasResize:
                _dragCur = p;
                _resizeBounds = ComputeResizeBounds(_resizeOriginal, _resizeHandle, _dragStart, p);
                Invalidate();
                break;
            case DragKind.MoveText:
                if (_ws.ActiveTextIn(state) is { } movingText)
                {
                    var wanted = new SKPoint(MathF.Round(_textStartPos.X + (p.X - _dragStart.X)),
                        MathF.Round(_textStartPos.Y + (p.Y - _dragStart.Y)));
                    var placed = AnnotationGeometry.ClampTextPosition(state, movingText, wanted);
                    _previewState = placed == movingText.Position
                        ? null
                        : state.ReplaceAnnotation(movingText, movingText.WithPosition(placed));
                    Invalidate();
                }
                break;
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var css = new PointF(e.X / s, e.Y / s);
        if (e.Button == MouseButtons.Right)
        {
            if (_rightDown)
            {
                _rightDown = false;
                if (Dist(css, _rightStartCss) < 4f && IsHandleCreated)
                {
                    var rightPoint = ToImage(css);
                    if (!_ws.Viewing && _ws.TextAt(rightPoint) is { } text)
                    {
                        _ws.SelectText(text);
                        _ws.ShowTextContextMenu(_ws.ActiveText ?? text, PointToScreen(e.Location));
                    }
                    else _ws.ShowCanvasContextMenu(PointToScreen(e.Location));
                }
            }
            return;
        }
        var state = _ws.State;
        if (state == null)
        {
            if (e.Button == MouseButtons.Left)
            {
                var hit = StartHit(css);
                _startHot = -1;
                if (hit == 0) _ws.NewPicture();
                else if (hit == 1) _ws.OpenPicture();
                else if (hit == 2) _ws.PasteFromClipboard();
            }
            return;
        }
        if (_ws.Viewing)
        {
            if (_rotateDown != 0)
            {
                var rotate = _rotateDown;
                _rotateDown = 0;
                if (e.Button == MouseButtons.Left && RotateHit(css) == rotate)
                {
                    if (Capture) Capture = false;
                    _drag = DragKind.None;
                    _ws.Rotate(rotate);
                    UpdateCursor();
                }
                return;
            }
            if (_editDown)
            {
                _editDown = false;
                if (e.Button == MouseButtons.Left && _editRect.Contains(css))
                {
                    if (Capture) Capture = false;
                    _drag = DragKind.None;
                    _editHover = false;
                    _ws.SetViewing(false);
                }
                return;
            }
            if (_drag == DragKind.Pan && e.Button is MouseButtons.Left or MouseButtons.Middle)
            {
                _drag = DragKind.None;
                if (Capture) Capture = false;
                UpdateCursor();
            }
            return;
        }
        if (_ws.HasPendingPaste)
        {
            if (e.Button == MouseButtons.Middle)
            {
                if (_drag == DragKind.Pan)
                {
                    _drag = DragKind.None;
                    if (Capture) Capture = false;
                    UpdateCursor();
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (_pasteButtonDown != 0)
            {
                var button = _pasteButtonDown;
                _pasteButtonDown = 0;
                if (Capture) Capture = false;
                _pasteButtonHover = 0;
                if (button == 1 && _pasteConfirmRect.Contains(css))
                {
                    _ws.ConfirmPaste();
                    return;
                }
                if (button == -1 && _pasteCancelRect.Contains(css))
                {
                    _ws.CancelPaste();
                    return;
                }
                UpdateCursor();
                Invalidate();
                return;
            }
            if (_drag is DragKind.MovePaste or DragKind.ResizePaste)
            {
                ApplyPasteDrag(ToImage(css));
                _drag = DragKind.None;
                _pasteResizeHandle = ResizeHandle.None;
                _pasteBlockId = Guid.Empty;
                _pasteStartRect = default;
                _dragStart = default;
                if (Capture) Capture = false;
                UpdatePasteHover(css);
                UpdateCursor();
                Invalidate();
                return;
            }
            if (_drag == DragKind.Pan)
            {
                _drag = DragKind.None;
                if (Capture) Capture = false;
                UpdateCursor();
            }
            return;
        }
        if (_textButtonDown != 0)
        {
            var pressed = _textButtonDown;
            _textButtonDown = 0;
            if (Capture) Capture = false;
            _textFlattenHover = false;
            if (pressed == 1 && e.Button == MouseButtons.Left && _textFlattenRect.Contains(css))
                _ws.FlattenActiveText();
            UpdateCursor();
            Invalidate();
            return;
        }
        if (e.Button != MouseButtons.Left || _drag == DragKind.None) return;
        var kind = _drag;
        var up = ToImage(css);
        if (Capture) Capture = false;
        switch (kind)
        {
            case DragKind.Pan:
                _drag = DragKind.None;
                UpdateCursor();
                break;
            case DragKind.Pen:
            {
                var pts = _stroke?.ToArray() ?? Array.Empty<SKPoint>();
                _stroke = null;
                _draft = null;
                _drag = DragKind.None;
                Invalidate();
                if (pts.Length > 0) _ws.CommitAnnotation(new PenAnnotation(pts, _ws.Color, _ws.StrokeWidth));
                break;
            }
            case DragKind.Erase:
            {
                var bmp = _eraseBitmap;
                _eraseBitmap = null;
                _drag = DragKind.None;
                Invalidate();
                if (bmp != null) _ws.CommitErase(bmp);
                break;
            }
            case DragKind.Shape:
            {
                var d = _draft;
                _draft = null;
                _drag = DragKind.None;
                Invalidate();
                if (d != null && ShapeBigEnough(d)) _ws.CommitAnnotation(d);
                break;
            }
            case DragKind.Crop:
            {
                _dragCur = up;
                _drag = DragKind.None;
                Invalidate();
                var r = ShapeRect(_dragStart, _dragCur, false);
                var left = (int)MathF.Floor(Math.Max(0, r.Left));
                var top = (int)MathF.Floor(Math.Max(0, r.Top));
                var right = (int)MathF.Ceiling(Math.Min(state.Width, r.Right));
                var bottom = (int)MathF.Ceiling(Math.Min(state.Height, r.Bottom));
                if (right - left >= 2 && bottom - top >= 2 &&
                    !(left == 0 && top == 0 && right == state.Width && bottom == state.Height))
                    _ws.CommitCrop(new SKRectI(left, top, right, bottom));
                break;
            }
            case DragKind.Cut:
            {
                _dragCur = up;
                _drag = DragKind.None;
                Invalidate();
                if (Dist(css, _dragStartCss) < ClickSlopCss)
                {
                    _ws.CommitCutAnnotationAt(up);
                    break;
                }
                var r = ShapeRect(_dragStart, _dragCur, false);
                var left = (int)MathF.Floor(Math.Max(0, r.Left));
                var top = (int)MathF.Floor(Math.Max(0, r.Top));
                var right = (int)MathF.Ceiling(Math.Min(state.Width, r.Right));
                var bottom = (int)MathF.Ceiling(Math.Min(state.Height, r.Bottom));
                if (right - left >= 1 && bottom - top >= 1)
                    _ws.CommitCut(new SKRectI(left, top, right, bottom));
                break;
            }
            case DragKind.Copy:
            {
                _dragCur = up;
                _drag = DragKind.None;
                Invalidate();
                if (Dist(css, _dragStartCss) < ClickSlopCss)
                {
                    _ws.CommitCopyAnnotationAt(up);
                    break;
                }
                var r = ShapeRect(_dragStart, _dragCur, false);
                var left = (int)MathF.Floor(Math.Max(0, r.Left));
                var top = (int)MathF.Floor(Math.Max(0, r.Top));
                var right = (int)MathF.Ceiling(Math.Min(state.Width, r.Right));
                var bottom = (int)MathF.Ceiling(Math.Min(state.Height, r.Bottom));
                if (right - left >= 1 && bottom - top >= 1)
                    _ws.CommitCopy(new SKRectI(left, top, right, bottom));
                break;
            }
            case DragKind.MoveBlock:
            {
                _dragCur = up;
                var id = _movingBlockId;
                var moving = _ws.ActiveBlockIn(state);
                _previewState = null;
                _movingBlockId = Guid.Empty;
                _drag = DragKind.None;
                if (moving != null)
                {
                    var dx = up.X - _dragStart.X;
                    var dy = up.Y - _dragStart.Y;
                    var final = PaintOps.ClampImageRect(new SKRect(
                        _blockStartRect.Left + dx, _blockStartRect.Top + dy,
                        _blockStartRect.Left + dx + moving.Image.Width, _blockStartRect.Top + dy + moving.Image.Height),
                        state.Width, state.Height);
                    _blockCurRect = final;
                    if (final.Left != _blockStartRect.Left || final.Top != _blockStartRect.Top)
                        _ws.CommitBlockMove(id, final);
                    else
                    {
                        UpdateCursor();
                        Invalidate();
                    }
                }
                else
                {
                    UpdateCursor();
                    Invalidate();
                }
                _blockStartRect = default;
                _blockCurRect = default;
                break;
            }
            case DragKind.MoveText:
            {
                _dragCur = up;
                var textId = _movingTextId;
                var textStart = _textStartPos;
                _previewState = null;
                _movingTextId = Guid.Empty;
                _drag = DragKind.None;
                _textBodyHover = false;
                _textMoveHover = false;
                if (textId != Guid.Empty)
                {
                    var wanted = new SKPoint(MathF.Round(textStart.X + (up.X - _dragStart.X)),
                        MathF.Round(textStart.Y + (up.Y - _dragStart.Y)));
                    _ws.CommitTextMove(textId, wanted);
                }
                UpdateCursor();
                Invalidate();
                break;
            }
            case DragKind.CanvasResize:
            {
                _dragCur = up;
                var bounds = ComputeResizeBounds(_resizeOriginal, _resizeHandle, _dragStart, up);
                var original = _resizeOriginal;
                _drag = DragKind.None;
                _resizeHandle = ResizeHandle.None;
                _resizeBounds = default;
                _resizeOriginal = default;
                _hoverHandle = ResizeHandle.None;
                _blockHover = false;
                if (bounds != original) _ws.CommitCanvasResize(bounds);
                UpdateCursor();
                Invalidate();
                break;
            }
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_ws.State == null) return;
        var s = ChromeStyle.Scale(this);
        ZoomBy(e.Delta > 0 ? 1.15f : 1f / 1.15f, new PointF(e.X / s, e.Y / s));
        base.OnMouseWheel(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_startHot >= 0)
        {
            _startHot = -1;
            Invalidate();
        }
        if (_editHover || _rotateHover != 0 || _rotateDown != 0)
        {
            _editHover = false;
            _rotateHover = 0;
            _rotateDown = 0;
            UpdateCursor();
            Invalidate();
        }
        if (_hoverHandle != ResizeHandle.None || _blockHover)
        {
            _hoverHandle = ResizeHandle.None;
            _blockHover = false;
            UpdateCursor();
            Invalidate();
        }
        if (_textFlattenHover || _textMoveHover || _textBodyHover)
        {
            _textFlattenHover = false;
            _textMoveHover = false;
            _textBodyHover = false;
            UpdateCursor();
            Invalidate();
        }
        if (_pasteHoverHandle != ResizeHandle.None || _pasteBodyHover || _pasteButtonHover != 0)
        {
            _pasteHoverHandle = ResizeHandle.None;
            _pasteBodyHover = false;
            _pasteButtonHover = 0;
            UpdateCursor();
            Invalidate();
        }
        if (_hoverImg != null)
        {
            _hoverImg = null;
            _ws.SetPointer(null);
        }
        base.OnMouseLeave(e);
    }

    // Drafts ----------------------------------------------------------------

    private Annotation? BuildDraft(SKPoint a, SKPoint b, bool constrain)
    {
        var state = _ws.State;
        if (state == null) return null;
        var color = _ws.Color;
        var width = _ws.StrokeWidth;
        SKColor? fill = _ws.FillShapes ? color : null;
        switch (_ws.Tool)
        {
            case PaintTool.Line:
                return new LineAnnotation(a, ConstrainLine(a, b, constrain), color, width);
            case PaintTool.Arrow:
                return new ArrowAnnotation(a, ConstrainLine(a, b, constrain), color, width);
            case PaintTool.Rect:
                return new RectAnnotation(ShapeRect(a, b, constrain), color, width, fill);
            case PaintTool.Ellipse:
                return new EllipseAnnotation(ShapeRect(a, b, constrain), color, width, fill);
            case PaintTool.Highlight:
                return new HighlightAnnotation(ShapeRect(a, b, false), PaintWorkspace.HighlightColor);
            case PaintTool.Mosaic:
            {
                var block = Math.Clamp((int)MathF.Round(MathF.Min(state.Width, state.Height) / 14f), 3, 96);
                return new MosaicAnnotation(ShapeRect(a, b, false), block);
            }
            case PaintTool.Blur:
            {
                var sigma = Math.Clamp(MathF.Min(state.Width, state.Height) / 18f, 2f, 40f);
                return new BlurAnnotation(ShapeRect(a, b, false), sigma);
            }
        }
        return null;
    }

    private static SKPoint ConstrainLine(SKPoint a, SKPoint b, bool constrain)
    {
        if (!constrain) return b;
        float dx = b.X - a.X, dy = b.Y - a.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.001f) return b;
        var step = MathF.PI / 4f;
        var angle = MathF.Round(MathF.Atan2(dy, dx) / step) * step;
        return new SKPoint(a.X + MathF.Cos(angle) * len, a.Y + MathF.Sin(angle) * len);
    }

    private static SKRect ShapeRect(SKPoint a, SKPoint b, bool square)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (square)
        {
            var side = MathF.Max(MathF.Abs(dx), MathF.Abs(dy));
            dx = MathF.CopySign(side, dx == 0 ? 1 : dx);
            dy = MathF.CopySign(side, dy == 0 ? 1 : dy);
        }
        var x0 = MathF.Min(a.X, a.X + dx);
        var y0 = MathF.Min(a.Y, a.Y + dy);
        return new SKRect(x0, y0, x0 + MathF.Abs(dx), y0 + MathF.Abs(dy));
    }

    private static bool ShapeBigEnough(Annotation a) => a switch
    {
        LineAnnotation l => Dist(l.Start, l.End) >= 2f,
        ArrowAnnotation ar => Dist(ar.Start, ar.End) >= 2f,
        RectAnnotation r => r.Rect.Width >= 2f && r.Rect.Height >= 2f,
        EllipseAnnotation e => e.Rect.Width >= 2f && e.Rect.Height >= 2f,
        HighlightAnnotation h => h.Rect.Width >= 2f && h.Rect.Height >= 2f,
        MosaicAnnotation m => m.Rect.Width >= 6f && m.Rect.Height >= 6f,
        BlurAnnotation b => b.Rect.Width >= 6f && b.Rect.Height >= 6f,
        _ => true,
    };
}
