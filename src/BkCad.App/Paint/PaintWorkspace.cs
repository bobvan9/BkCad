// The Paint workspace: picture state, history, file commands (open/save/export/batch
// compress), transforms (rotate/flip/resize/merge), annotation commits and keyboard.

using System.Drawing.Imaging;
using System.Globalization;
using BkCad.App.Chrome;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Imaging;
using SkiaSharp;
using ImageFormat = BkCad.Imaging.ImageFormat;

namespace BkCad.App.Paint;

internal sealed partial class PaintWorkspace : Panel
{
    public const string OpenPictureFilter =
        "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PNG (*.png)|*.png|JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP (*.bmp)|*.bmp|GIF (*.gif)|*.gif|WebP (*.webp)|*.webp|All files (*.*)|*.*";

    public const string SavePictureFilter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg|WebP (*.webp)|*.webp";

    public static readonly SKColor HighlightColor = new(255, 226, 0, 0x78);

    public static readonly SKColor[] Palette =
    {
        new(0xFF, 0x00, 0x00, 0x00),
        new(0xFF, 0xFF, 0xFF, 0xFF),
        new(0xFF, 0x80, 0x80, 0x80),
        new(0xFF, 0xE5, 0x39, 0x35),
        new(0xFF, 0xFB, 0x8C, 0x00),
        new(0xFF, 0xFD, 0xD8, 0x35),
        new(0xFF, 0x43, 0xA0, 0x47),
        new(0xFF, 0x00, 0xAC, 0xC1),
        new(0xFF, 0x1E, 0x88, 0xE5),
        new(0xFF, 0x8E, 0x24, 0xAA),
        new(0xFF, 0xD8, 0x1B, 0x60),
        new(0xFF, 0x6D, 0x4C, 0x41),
    };

    public static readonly string[] PaletteNames =
    {
        "Black", "White", "Gray", "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Purple", "Pink", "Brown",
    };

    private const float StatusH = PaintStatusBar.HeightCss;
    private const int DefaultQuality = 85;

    private readonly PaintCanvas _canvas;
    private readonly RibbonBar _ribbon;
    private readonly PaintStatusBar _status;
    private string _pointerText = "";

    public event Action<string, bool>? TitleChanged;

    /// <summary>Raised when the workspace switches between the pure viewing page and editing.</summary>
    public event Action? ViewingChanged;

    public PaintCanvas Canvas => _canvas;
    /// <summary>A picture opened from disk shows a pure viewing page until Edit brings the tools.</summary>
    public bool Viewing => _viewing;
    public PaintState? State => _history?.Current;
    public bool HasDocument => _history != null;
    public bool Dirty => _history != null && !ReferenceEquals(_history.Current, _savedState);
    public bool CanUndo => _history?.CanUndo ?? false;
    public bool CanRedo => _history?.CanRedo ?? false;
    public PaintTool Tool => _tool;
    public SKColor Color => _color;
    public float StrokeWidth => _strokeWidth;
    public bool FillShapes => _fillShapes;
    public string? FilePath => _path;
    public ImageFormat? Format => _format;
    public string Title => _title;
    public string PointerText => _pointerText;

    public PaintWorkspace()
    {
        DoubleBuffered = true;
        BackColor = ModuleTheme.Ui(ModuleKind.Pic).BgApp;
        _active = CreateWindow();
        _windows.Add(_active);
        _tabs = new WindowTabBar(this) { Visible = false, AccessibleName = Loc.T("Picture windows"), Module = ModuleKind.Pic };
        _canvas = new PaintCanvas(this);
        _ribbon = new RibbonBar
        {
            AccessibleName = Loc.T("Paint tools"),
            Theme = static () => ModuleTheme.Ui(ModuleKind.Pic),
        };
        _ribbon.SetTabs(PaintRibbon.Build(this));
        _ribbon.HeightChanged += LayoutChrome;
        _status = new PaintStatusBar(this);
        Controls.Add(_tabs);
        Controls.Add(_canvas);
        Controls.Add(_ribbon);
        Controls.Add(_status);
        _ribbon.Visible = false;
        _status.Visible = false;
        Resize += (_, _) => LayoutChrome();
    }

    public void Activate()
    {
        LayoutChrome();
        _canvas.Focus();
    }

    private void LayoutChrome()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        var barH = _tabs.Visible ? (int)MathF.Ceiling(WindowTabBar.HeightCss * s) : 0;
        if (_history == null)
        {
            _ribbon.Visible = false;
            _status.Visible = false;
            _tabs.SetBounds(0, 0, w, barH);
            _canvas.SetBounds(0, barH, w, Math.Max(10, h - barH));
            return;
        }
        var tbH = _viewing ? 0 : (int)MathF.Ceiling(_ribbon.HeightCss * s);
        var stH = (int)MathF.Ceiling(StatusH * s);
        _ribbon.Visible = !_viewing;
        _status.Visible = true;
        if (!_viewing) _ribbon.SetBounds(0, 0, w, tbH);
        _tabs.SetBounds(0, tbH, w, barH);
        _status.SetBounds(0, h - stH, w, stH);
        _canvas.SetBounds(0, tbH + barH, w, Math.Max(10, h - tbH - barH - stH));
    }

    public void OnAppThemeChanged()
    {
        BackColor = ModuleTheme.Ui(ModuleKind.Pic).BgApp;
        _ribbon.Invalidate();
        _status.Invalidate();
        _tabs.Invalidate();
        _canvas.Invalidate();
    }

    public void OnLanguageChanged()
    {
        RefreshStatus();
        _ribbon.AccessibleName = Loc.T("Paint tools");
        _tabs.AccessibleName = Loc.T("Picture windows");
        _ribbon.Invalidate();
        _tabs.Invalidate();
        _canvas.Invalidate();
    }

    public void RefreshStatus()
    {
        _status.RefreshState();
        _ribbon.RefreshState();
    }

    public void SetPointer(SKPoint? point)
    {
        var text = point is { } q && !_viewing ? Loc.F("{0}, {1} px", (int)q.X, (int)q.Y) : "";
        if (text == _pointerText) return;
        _pointerText = text;
        _status.RefreshState();
    }

    private void NotifyTitle() => TitleChanged?.Invoke(_title, Dirty);

    private DialogResult RunDialog(ThreeDFormDialog dialog)
    {
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        return dialog.ShowDialog(FindForm());
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.##", CultureInfo.InvariantCulture) + " MB";
    }

    // Documents -------------------------------------------------------------

    public void LoadDocument(PaintState state, string title, string? path, ImageFormat? format, bool dirty = false,
        bool viewOnly = false)
    {
        _viewing = viewOnly && !dirty;
        _history = new PaintHistory(state);
        _savedState = dirty ? null : state;
        _path = path;
        _format = format;
        _title = title;
        _nextNumber = 1;
        _pointerText = "";
        _active.HasView = false;
        _canvas.OnDocumentLoaded();
        RefreshTabs();
        RefreshStatus();
        NotifyTitle();
        NotifyViewingIfChanged();
    }

    /// <summary>Switches between the pure viewing page and the editing tools.</summary>
    public void SetViewing(bool on)
    {
        if (_history == null || _viewing == on) return;
        _viewing = on;
        _pointerText = "";
        if (on)
        {
            _canvas.CancelDraft();
            _tool = PaintTool.Pen;
        }
        _canvas.OnViewingChanged();
        RefreshTabs();
        RefreshStatus();
        _canvas.Invalidate();
        if (!on) _canvas.Focus();
        NotifyViewingIfChanged();
    }

    /// <summary>Closes the active window's picture without asking; the last window returns to the start screen.</summary>
    public void CloseDocument()
    {
        if (_history == null) return;
        if (_windows.Count > 1) RemoveWindow(_active);
        else ClearDocument();
    }

    public void NewBlank(int width, int height, SKColor background)
    {
        if (_history != null) AddWindow();
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(background);
        LoadDocument(new PaintState(bmp), Loc.T("Untitled.png"), null, null);
    }

    public void NewBlankDefault() => NewBlank(1024, 768, SKColors.White);

    public void NewPicture()
    {
        if (_viewing) return;
        (int Width, int Height, SKColor Background)? picked;
        using (var dlg = new PaintNewDialog())
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            picked = dlg.Result;
        }
        if (picked is { } r) NewBlank(r.Width, r.Height, r.Background);
    }

    public void OpenPicture()
    {
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Open picture"),
            Filter = Loc.T(OpenPictureFilter),
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        OpenPath(dlg.FileName);
    }

    public void OpenPath(string path)
    {
        if (FindFileWindow(path) is { } open)
        {
            SwitchTo(open);
            return;
        }
        SKBitmap bitmap;
        try
        {
            bitmap = ImageCodec.Decode(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            AppLog.Error($"Could not open picture: {path}", ex);
            MessageBox.Show(FindForm(), Loc.F("Could not open the picture. {0}", ex.Message), Loc.T("PIC"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (_history != null) AddWindow();
        // A picture opened from disk or the shell starts as a pure viewing page, until Edit.
        LoadDocument(new PaintState(bitmap), Path.GetFileName(path), path, ImageFile.FormatFromPath(path), viewOnly: true);
        AppLog.Info($"Opened picture: {path}");
    }

    public bool Save()
    {
        if (State == null || _viewing) return false;
        if (_path == null || _format == null) return SaveAs();
        return SaveTo(_path, _format.Value, DefaultQuality);
    }

    public bool SaveAs()
    {
        if (State == null || _viewing) return false;
        var format = _format ?? GuessFormat(_path ?? _title);
        using var dlg = new SaveFileDialog
        {
            Title = Loc.T("Save picture as"),
            Filter = Loc.T(SavePictureFilter),
            DefaultExt = ImageFile.Extension(format).TrimStart('.'),
            AddExtension = true,
            FileName = _path != null ? Path.GetFileName(_path) : _title,
            FilterIndex = format switch { ImageFormat.Jpeg => 2, ImageFormat.Webp => 3, _ => 1 },
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return false;
        var chosen = dlg.FilterIndex switch { 2 => ImageFormat.Jpeg, 3 => ImageFormat.Webp, _ => ImageFormat.Png };
        var target = dlg.FileName;
        if (ImageFile.FormatFromPath(target) != chosen) target = Path.ChangeExtension(target, ImageFile.Extension(chosen));
        return SaveTo(target, chosen, DefaultQuality);
    }

    private static ImageFormat GuessFormat(string name) =>
        ImageFile.FormatFromPath(name) ?? ImageFormat.Png;

    public bool SaveTo(string path, ImageFormat format, int quality)
    {
        var state = State;
        if (state == null) return false;
        try
        {
            var flat = PaintRenderer.Flatten(state);
            byte[] bytes;
            try
            {
                bytes = ImageCodec.Encode(flat, format, quality);
            }
            finally
            {
                flat.Dispose();
            }
            File.WriteAllBytes(path, bytes);
            _path = path;
            _format = format;
            _title = Path.GetFileName(path);
            _savedState = _history!.Current;
            RefreshStatus();
            NotifyTitle();
            AppLog.Info($"Saved picture: {path}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Error($"Could not save picture: {path}", ex);
            MessageBox.Show(FindForm(), Loc.F("Could not save the picture. {0}", ex.Message), Loc.T("PIC"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    // Export and batch compress ----------------------------------------------

    private static (int W, int H, long Bytes) MeasureExport(SKBitmap flat, ExportOptions opt)
    {
        var longEdge = Math.Max(flat.Width, flat.Height);
        SKBitmap? scaled = null;
        try
        {
            var src = flat;
            if (opt.MaxLongEdge > 0 && longEdge > opt.MaxLongEdge)
            {
                scaled = ImageTransforms.ResizeToFit(flat, opt.MaxLongEdge);
                src = scaled;
            }
            var bytes = ImageCodec.Encode(src, opt.Format, opt.Quality);
            return (src.Width, src.Height, bytes.Length);
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    private static byte[] EncodeExport(SKBitmap flat, ExportOptions opt)
    {
        var longEdge = Math.Max(flat.Width, flat.Height);
        if (opt.MaxLongEdge > 0 && longEdge > opt.MaxLongEdge)
        {
            using var scaled = ImageTransforms.ResizeToFit(flat, opt.MaxLongEdge);
            return ImageCodec.Encode(scaled, opt.Format, opt.Quality);
        }
        return ImageCodec.Encode(flat, opt.Format, opt.Quality);
    }

    private string DefaultExportName(ImageFormat format)
    {
        var stem = _path != null ? Path.GetFileNameWithoutExtension(_path) : Path.GetFileNameWithoutExtension(_title);
        if (string.IsNullOrWhiteSpace(stem)) stem = "picture";
        return stem + "_export" + ImageFile.Extension(format);
    }

    public void ExportPicture()
    {
        var state = State;
        if (state == null || _viewing) return;
        using var flat = PaintRenderer.Flatten(state);
        ExportOptions? picked;
        using (var dlg = new PaintExportDialog(state.Width, state.Height, _format ?? ImageFormat.Png, 0,
            opt => MeasureExport(flat, opt)))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            picked = dlg.Options;
        }
        if (picked is not { } o) return;
        using var save = new SaveFileDialog
        {
            Title = Loc.T("Export picture"),
            Filter = Loc.F("{0} (*{1})|*{1}", ImageFile.DisplayName(o.Format), ImageFile.Extension(o.Format)),
            DefaultExt = ImageFile.Extension(o.Format).TrimStart('.'),
            AddExtension = true,
            FileName = DefaultExportName(o.Format),
        };
        if (save.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllBytes(save.FileName, EncodeExport(flat, o));
            AppLog.Info($"Exported picture: {save.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Error($"Could not export picture: {save.FileName}", ex);
            MessageBox.Show(FindForm(), Loc.F("Could not save the picture. {0}", ex.Message), Loc.T("PIC"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public void BatchCompress()
    {
        using var open = new OpenFileDialog
        {
            Title = Loc.T("Batch compress"),
            Multiselect = true,
            Filter = Loc.T(OpenPictureFilter),
        };
        if (open.ShowDialog(FindForm()) != DialogResult.OK || open.FileNames.Length == 0) return;
        ExportOptions? picked;
        using (var dlg = new PaintExportDialog(0, 0, ImageFormat.Jpeg, open.FileNames.Length))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            picked = dlg.Options;
        }
        if (picked is not { } o) return;
        using var folder = new FolderBrowserDialog
        {
            Description = Loc.T("Choose the folder for the compressed pictures"),
            UseDescriptionForTitle = true,
        };
        if (folder.ShowDialog(FindForm()) != DialogResult.OK) return;
        var dir = folder.SelectedPath;
        int done = 0, failed = 0;
        long before = 0, after = 0;
        foreach (var file in open.FileNames)
        {
            try
            {
                var beforeLen = new FileInfo(file).Length;
                using var src = ImageCodec.Decode(file);
                var bytes = EncodeExport(src, o);
                var name = Path.GetFileNameWithoutExtension(file) + ImageFile.Extension(o.Format);
                File.WriteAllBytes(UniquePath(dir, name), bytes);
                before += beforeLen;
                after += bytes.Length;
                done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                AppLog.Warn($"PIC: picture could not be compressed: {file}", ex);
                failed++;
            }
        }
        var message = Loc.F("Compressed {0} pictures, size {1} → {2}.", done, FormatBytes(before), FormatBytes(after));
        if (failed > 0) message += " " + Loc.F("{0} files could not be processed.", failed);
        MessageBox.Show(FindForm(), message, Loc.T("Batch compress"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static string UniquePath(string dir, string fileName)
    {
        var path = Path.Combine(dir, fileName);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    // Transforms ------------------------------------------------------------

    public void Rotate(int direction) =>
        PushTransform(b => ImageTransforms.Rotate90(b, direction > 0));

    public void Flip(bool horizontal) =>
        PushTransform(b => ImageTransforms.Flip(b, horizontal));

    public void RotateByAngle()
    {
        if (State == null || _viewing) return;
        float? angle;
        using (var dlg = new PaintRotateDialog())
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            angle = dlg.Result;
        }
        if (angle is { } a && MathF.Abs(a % 360f) > 0.001f)
            PushTransform(b => ImageTransforms.RotateArbitrary(b, a, SKColors.Transparent));
    }

    public void ResizePicture()
    {
        var state = State;
        if (state == null || _viewing) return;
        (int Width, int Height)? size;
        using (var dlg = new PaintResizeDialog(state.Width, state.Height))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            size = dlg.Result;
        }
        if (size is { } sz && (sz.Width != state.Width || sz.Height != state.Height))
            PushTransform(b => ImageTransforms.Resize(b, sz.Width, sz.Height));
    }

    private void PushTransform(Func<SKBitmap, SKBitmap> transform)
    {
        var state = State;
        if (state == null || _viewing) return;
        PushState(PaintOps.Transform(state, transform), imageChanged: true);
    }

    public void MergePictures()
    {
        if (_viewing) return;
        var state = State;
        MergeRequest? request;
        using (var dlg = new PaintMergeDialog(_title, state?.Width ?? 0, state?.Height ?? 0, state != null))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            request = dlg.Result;
        }
        if (request is not { } r) return;
        var sources = new List<SKBitmap>();
        try
        {
            if (r.IncludeCurrent && state != null) sources.Add(PaintRenderer.Flatten(state));
            foreach (var file in r.Files) sources.Add(ImageCodec.Decode(file));
            var merged = ImageMerge.Merge(sources, r.Options);
            foreach (var s in sources) s.Dispose();
            sources.Clear();
            if (_history != null) AddWindow();
            LoadDocument(new PaintState(merged), Loc.T("Merged"), null, null, dirty: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            AppLog.Error("PIC: pictures could not be merged.", ex);
            MessageBox.Show(FindForm(), Loc.F("Could not merge the pictures. {0}", ex.Message), Loc.T("PIC"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            foreach (var s in sources) s.Dispose();
        }
    }

    // Editing ---------------------------------------------------------------

    private void PushState(PaintState next, bool imageChanged = false)
    {
        if (_history == null || _viewing) return;
        _history.Push(next);
        _canvas.CancelDraft();
        if (imageChanged)
        {
            _canvas.AfterImageChanged();
        }
        else
        {
            _canvas.Invalidate();
            RefreshStatus();
        }
        NotifyTitle();
    }

    public void CommitAnnotation(Annotation annotation)
    {
        var state = State;
        if (state == null) return;
        PushState(PaintOps.AddAnnotation(state, annotation));
    }

    public void CommitErase(SKBitmap working)
    {
        if (_history == null || _viewing)
        {
            working.Dispose();
            return;
        }
        PushState(new PaintState(working));
    }

    public void CommitCrop(SKRectI rect)
    {
        var state = State;
        if (state == null || _viewing) return;
        if (rect.Width <= 0 || rect.Height <= 0) return;
        if (rect.Left == 0 && rect.Top == 0 && rect.Width == state.Width && rect.Height == state.Height) return;
        PushState(PaintOps.Transform(state, b => ImageTransforms.Crop(b, rect)), imageChanged: true);
    }

    public void FillAt(SKPoint point)
    {
        var state = State;
        if (state == null || _viewing) return;
        var x = (int)MathF.Floor(point.X);
        var y = (int)MathF.Floor(point.Y);
        if (x < 0 || y < 0 || x >= state.Width || y >= state.Height) return;
        var color = _color;
        PushState(PaintOps.EditPixels(state, b => PixelTools.FloodFill(b, x, y, color)));
    }

    public void PickAt(SKPoint point)
    {
        var state = State;
        if (state == null || _viewing) return;
        var x = (int)MathF.Floor(point.X);
        var y = (int)MathF.Floor(point.Y);
        if (x < 0 || y < 0 || x >= state.Width || y >= state.Height) return;
        using var flat = PaintRenderer.Flatten(state);
        var c = PixelTools.Pick(flat, x, y);
        if (c.Alpha == 0) return;
        SetColor(new SKColor(c.Red, c.Green, c.Blue, 255));
    }

    public void AddTextAt(SKPoint position)
    {
        var state = State;
        if (state == null || _viewing) return;
        var defaultSize = Math.Clamp(MathF.Round(MathF.Min(state.Width, state.Height) * 0.04f), 14f, 96f);
        (string Text, float FontSize, bool Bold)? result;
        using (var dlg = new PaintTextDialog(defaultSize))
        {
            if (RunDialog(dlg) != DialogResult.OK) return;
            result = dlg.Result;
        }
        if (result is { } r)
            CommitAnnotation(new TextAnnotation(position, r.Text, r.FontSize, _color, r.Bold));
    }

    public void AddNumberAt(SKPoint position)
    {
        var state = State;
        if (state == null || _viewing) return;
        var radius = Math.Clamp(MathF.Round(MathF.Min(state.Width, state.Height) * 0.025f), 12f, 40f);
        var number = _nextNumber++;
        CommitAnnotation(new NumberAnnotation(position, number, radius, _color));
    }

    public void Undo()
    {
        if (_history == null || _viewing || !_history.Undo()) return;
        _canvas.AfterImageChanged();
        NotifyTitle();
    }

    public void Redo()
    {
        if (_history == null || _viewing || !_history.Redo()) return;
        _canvas.AfterImageChanged();
        NotifyTitle();
    }

    // Tool state ------------------------------------------------------------

    public void SetTool(PaintTool tool)
    {
        if (_viewing || _tool == tool) return;
        _tool = tool;
        _canvas.CancelDraft();
        _canvas.OnToolChanged();
        _canvas.Invalidate();
        _ribbon.RefreshState();
    }

    public void SetColor(SKColor color)
    {
        if (color.Alpha == 0 || _viewing) return;
        _color = new SKColor(color.Red, color.Green, color.Blue, 255);
        _ribbon.RefreshState();
        _canvas.Invalidate();
    }

    public void SetStrokeWidth(float width)
    {
        if (_viewing) return;
        _strokeWidth = Math.Clamp(width, 1f, 64f);
        _ribbon.RefreshState();
    }

    public void ToggleFillShapes()
    {
        if (_viewing) return;
        _fillShapes = !_fillShapes;
        _ribbon.RefreshState();
        _canvas.Invalidate();
    }

    public void ZoomIn() => _canvas.ZoomBy(1.25f);
    public void ZoomOut() => _canvas.ZoomBy(1f / 1.25f);
    public void FitToWindow() => _canvas.FitToWindow();
    public void ActualSize() => _canvas.ZoomTo(1f);

    // Clipboard -------------------------------------------------------------

    public void CopyToClipboard()
    {
        var state = State;
        if (state == null) return;
        try
        {
            using var flat = PaintRenderer.Flatten(state);
            using var bmp = ToGdiBitmap(flat);
            Clipboard.SetDataObject(bmp, true);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppLog.Warn("PIC: clipboard copy failed; the clipboard may be busy.", ex);
        }
    }

    public void PasteFromClipboard()
    {
        if (_viewing) return;
        try
        {
            if (!Clipboard.ContainsImage()) return;
            using var img = Clipboard.GetImage();
            if (img == null) return;
            var bmp = FromGdiBitmap(img);
            if (bmp == null) return;
            if (_history != null) AddWindow();
            LoadDocument(new PaintState(bmp), Loc.T("Pasted picture"), null, null, dirty: true);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppLog.Warn("PIC: clipboard paste failed; the clipboard may be busy or hold no bitmap.", ex);
        }
    }

    private static Bitmap ToGdiBitmap(SKBitmap src)
    {
        int w = src.Width, h = src.Height;
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        unsafe
        {
            var sp = (uint*)src.GetPixels().ToPointer();
            int ss = src.RowBytes / 4;
            var dp = (byte*)data.Scan0.ToPointer();
            int ds = data.Stride;
            for (var y = 0; y < h; y++)
            {
                var srow = sp + y * ss;
                var drow = dp + y * ds;
                for (var x = 0; x < w; x++)
                {
                    var p = srow[x];
                    var a = p >> 24;
                    var r = p & 0xFF;
                    var g = p >> 8 & 0xFF;
                    var b = p >> 16 & 0xFF;
                    if (a > 0 && a < 255)
                    {
                        r = Math.Min(255u, (r * 255 + a / 2) / a);
                        g = Math.Min(255u, (g * 255 + a / 2) / a);
                        b = Math.Min(255u, (b * 255 + a / 2) / a);
                    }
                    drow[x * 4] = (byte)b;
                    drow[x * 4 + 1] = (byte)g;
                    drow[x * 4 + 2] = (byte)r;
                    drow[x * 4 + 3] = (byte)a;
                }
            }
        }
        bmp.UnlockBits(data);
        return bmp;
    }

    private static SKBitmap? FromGdiBitmap(Image img)
    {
        int w = img.Width, h = img.Height;
        if (w <= 0 || h <= 0 || (long)w * h > ImageCodec.MaxPixels) return null;
        using var argb = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(argb)) g.DrawImageUnscaled(img, 0, 0);
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var data = argb.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        unsafe
        {
            var dp = (uint*)dst.GetPixels().ToPointer();
            int ds = dst.RowBytes / 4;
            var sp = (byte*)data.Scan0.ToPointer();
            int ss = data.Stride;
            for (var y = 0; y < h; y++)
            {
                var srow = sp + y * ss;
                var drow = dp + y * ds;
                for (var x = 0; x < w; x++)
                {
                    uint b = srow[x * 4], g = srow[x * 4 + 1], r = srow[x * 4 + 2], a = srow[x * 4 + 3];
                    drow[x] = a << 24 | (b * a / 255) << 16 | (g * a / 255) << 8 | (r * a / 255);
                }
            }
        }
        argb.UnlockBits(data);
        return dst;
    }

    // Keyboard --------------------------------------------------------------

    public bool HandleKey(Keys keyData)
    {
        var ctrl = (keyData & Keys.Control) != 0;
        var shift = (keyData & Keys.Shift) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape)
        {
            if (_viewing)
            {
                SetViewing(false);
                return true;
            }
            _canvas.CancelDraft();
            _canvas.Invalidate();
            return true;
        }
        if (alt) return false;
        if (ctrl)
        {
            if (key == Keys.Tab)
            {
                if (_windows.Count > 1) Cycle(shift ? -1 : 1);
                return true;
            }
            if (shift)
            {
                if (key == Keys.S)
                {
                    if (!_viewing) SaveAs();
                    return true;
                }
                return false;
            }
            switch (key)
            {
                case Keys.Z: if (!_viewing) Undo(); return true;
                case Keys.Y: if (!_viewing) Redo(); return true;
                case Keys.S: if (!_viewing) Save(); return true;
                case Keys.O: OpenPicture(); return true;
                case Keys.N: if (!_viewing) NewPicture(); return true;
                case Keys.C: CopyToClipboard(); return true;
                case Keys.V: if (!_viewing) PasteFromClipboard(); return true;
                case Keys.Add:
                case Keys.Oemplus: ZoomIn(); return true;
                case Keys.Subtract:
                case Keys.OemMinus: ZoomOut(); return true;
                case Keys.D0:
                case Keys.NumPad0: FitToWindow(); return true;
                case Keys.D1:
                case Keys.NumPad1: ActualSize(); return true;
            }
            return false;
        }
        if (shift) return false;
        if (State == null) return false;
        if (_viewing)
        {
            // The pure viewing page keeps only scrolling, zooming and the zoom shortcuts.
            switch (key)
            {
                case Keys.F: FitToWindow(); return true;
                case Keys.Add:
                case Keys.Oemplus: ZoomIn(); return true;
                case Keys.Subtract:
                case Keys.OemMinus: ZoomOut(); return true;
            }
            return false;
        }
        switch (key)
        {
            case Keys.B: SetTool(PaintTool.Pen); return true;
            case Keys.E: SetTool(PaintTool.Eraser); return true;
            case Keys.G: SetTool(PaintTool.Fill); return true;
            case Keys.I: SetTool(PaintTool.Picker); return true;
            case Keys.L: SetTool(PaintTool.Line); return true;
            case Keys.A: SetTool(PaintTool.Arrow); return true;
            case Keys.R: SetTool(PaintTool.Rect); return true;
            case Keys.O: SetTool(PaintTool.Ellipse); return true;
            case Keys.T: SetTool(PaintTool.Text); return true;
            case Keys.H: SetTool(PaintTool.Highlight); return true;
            case Keys.N: SetTool(PaintTool.Number); return true;
            case Keys.M: SetTool(PaintTool.Mosaic); return true;
            case Keys.U: SetTool(PaintTool.Blur); return true;
            case Keys.C: SetTool(PaintTool.Crop); return true;
            case Keys.F: FitToWindow(); return true;
            case Keys.Add:
            case Keys.Oemplus: ZoomIn(); return true;
            case Keys.Subtract:
            case Keys.OemMinus: ZoomOut(); return true;
        }
        return false;
    }
}
