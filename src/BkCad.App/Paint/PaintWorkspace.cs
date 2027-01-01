// The Paint workspace: picture state, history, file commands (open/save/export/batch
// compress), transforms (rotate/flip/resize/merge), annotation commits and keyboard.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.App.Translate;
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
        new(0x00, 0x00, 0x00),
        new(0xFF, 0xFF, 0xFF),
        new(0x80, 0x80, 0x80),
        new(0xE5, 0x39, 0x35),
        new(0xFB, 0x8C, 0x00),
        new(0xFD, 0xD8, 0x35),
        new(0x43, 0xA0, 0x47),
        new(0x00, 0xAC, 0xC1),
        new(0x1E, 0x88, 0xE5),
        new(0x8E, 0x24, 0xAA),
        new(0xD8, 0x1B, 0x60),
        new(0x6D, 0x4C, 0x41),
    };

    public static readonly SKColor DefaultColor = Palette[3];

    public static readonly string[] PaletteNames =
    {
        "Black", "White", "Gray", "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Purple", "Pink", "Brown",
    };

    private const float StatusH = PaintStatusBar.HeightCss;
    private const int DefaultQuality = 85;

    private readonly PaintCanvas _canvas;
    private Dictionary<ModuleShortcutAction, HotkeyGesture> _shortcuts = null!;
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
    public bool Dirty => _history != null &&
                         (!ReferenceEquals(_history.Current, _savedState) || HasPendingPaste);
    public bool HasPendingPaste => _paste is { Blocks.Count: > 0 };
    public IReadOnlyList<ImageAnnotation> PendingPasteBlocks =>
        _paste?.Blocks as IReadOnlyList<ImageAnnotation> ?? Array.Empty<ImageAnnotation>();
    public ImageAnnotation? SelectedPendingBlock
    {
        get
        {
            if (_paste is not { SelectedId: { } id } session) return null;
            foreach (var block in session.Blocks)
                if (block.Id == id) return block;
            return null;
        }
    }
    public SKRectI PastePreviewBounds
    {
        get
        {
            var state = State;
            long width = state?.Width ?? 0;
            long height = state?.Height ?? 0;
            if (_paste is { } session)
            {
                foreach (var block in session.Blocks)
                {
                    width = Math.Max(width, (long)MathF.Ceiling(block.Rect.Right));
                    height = Math.Max(height, (long)MathF.Ceiling(block.Rect.Bottom));
                }
            }
            return new SKRectI(0, 0, (int)Math.Max(1, width), (int)Math.Max(1, height));
        }
    }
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
    public ImageAnnotation? ActiveBlock => ActiveBlockIn(State);

    internal ImageAnnotation? ActiveBlockIn(PaintState? state)
    {
        if (state == null || _active.ActivePasteId is not { } id) return null;
        foreach (var annotation in state.Annotations)
            if (annotation is ImageAnnotation block && block.Id == id) return block;
        return null;
    }

    public PaintWorkspace()
    {
        DoubleBuffered = true;
        BackColor = ModuleTheme.Ui(ModuleKind.Pic).BgApp;
        _shortcuts = AppStore.LoadModuleShortcuts()[ModuleKind.Pic];
        _active = CreateWindow();
        _windows.Add(_active);
        _idleTabs = new IdleTabCloser<PictureWindow>(
            () => _idleTabMinutes,
            w => ReferenceEquals(w, _active),
            w => !w.Dirty,
            w => CloseWindow(w));
        _idleTabs.Track(_active);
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

    public void ApplyShortcuts(IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        _shortcuts = ModuleShortcuts.Normalize(ModuleKind.Pic, shortcuts);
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

    private DialogResult RunDialog(AppFormDialog dialog)
    {
        AppTheme.SyncChoice(ThemeManager.Mode);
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
        _active.Paste?.DisposeImages();
        _active.Paste = null;
        _viewing = viewOnly && !dirty;
        _history = new PaintHistory(state);
        _savedState = dirty ? null : state;
        _path = path;
        _format = format;
        _title = title;
        _nextNumber = 1;
        _pointerText = "";
        _active.HasView = false;
        _active.ActivePasteId = null;
        _active.ActiveTextId = null;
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
        var viewRotation = on ? 0 : _canvas.TakeViewRotation();
        _viewing = on;
        _pointerText = "";
        if (on)
        {
            _canvas.CancelDraft();
            _tool = PaintTool.Pen;
        }
        else if (viewRotation != 0)
        {
            PushTransform(viewRotation switch
            {
                1 => b => ImageTransforms.Rotate90(b, true),
                2 => ImageTransforms.Rotate180,
                _ => b => ImageTransforms.Rotate90(b, false),
            });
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

    /// <summary>Adds a captured screenshot as an unsaved picture window ready for editing.</summary>
    public void OpenCapturedImage(SKBitmap bitmap)
    {
        if (_history != null) AddWindow();
        LoadDocument(new PaintState(bitmap), UniqueTitle(Loc.T("Screenshot") + ".png"), null, null, dirty: true);
        AppLog.Info($"Opened captured picture: {bitmap.Width}x{bitmap.Height}");
    }

    /// <summary>
    /// A title no other open picture window uses, numbered the way Paint does: screenshot.png,
    /// screenshot2.png, screenshot3.png… so two captures never share a name and can never
    /// overwrite each other on save.
    /// </summary>
    private string UniqueTitle(string name)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in _windows) taken.Add(w.Title);
        if (!taken.Contains(name)) return name;
        var extension = Path.GetExtension(name);
        var stem = extension.Length > 0 ? name[..^extension.Length] : name;
        for (var n = 2; n < 10000; n++)
        {
            var candidate = stem + n.ToString(CultureInfo.InvariantCulture) + extension;
            if (!taken.Contains(candidate)) return candidate;
        }
        return name;
    }

    public void NewPicture() => NewBlank(1200, 800, SKColors.White);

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
        LoadPath(path, viewOnly: true);
    }

    private bool LoadPath(string path, bool viewOnly)
    {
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
            return false;
        }
        if (_history != null) AddWindow();
        // A picture opened from disk or the shell starts as a pure viewing page, until Edit.
        LoadDocument(new PaintState(bitmap), Path.GetFileName(path), path, ImageFile.FormatFromPath(path), viewOnly: viewOnly);
        AppLog.Info($"Opened picture: {path}");
        return true;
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
        if (HasPendingPaste)
        {
            if (!ConfirmPaste()) return false;
            state = State;
            if (state == null) return false;
        }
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
        if (State == null || _viewing) return;
        if (HasPendingPaste && !ConfirmPaste()) return;
        var state = State;
        if (state == null) return;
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

    public void Rotate(int direction)
    {
        if (_viewing)
        {
            _canvas.RotateView(direction);
            return;
        }
        if (HasPendingPaste && !ConfirmPaste()) return;
        PushTransform(b => ImageTransforms.Rotate90(b, direction > 0));
    }

    public void Flip(bool horizontal)
    {
        if (HasPendingPaste && !ConfirmPaste()) return;
        PushTransform(b => ImageTransforms.Flip(b, horizontal));
    }

    public void RotateByAngle()
    {
        if (State == null || _viewing) return;
        if (HasPendingPaste && !ConfirmPaste()) return;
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
        if (HasPendingPaste)
        {
            if (!ConfirmPaste()) return;
            state = State;
            if (state == null) return;
        }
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
        if (HasPendingPaste && !ConfirmPaste()) return;
        var state = State;
        if (state == null || _viewing) return;
        PushState(PaintOps.Transform(state, transform), imageChanged: true);
    }

    public void MergePictures()
    {
        if (_viewing) return;
        if (HasPendingPaste && !ConfirmPaste()) return;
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

    /// <summary>Cuts a rectangle out of the picture into the clipboard and clears it to transparent.</summary>
    public void CommitCut(SKRectI rect)
    {
        var state = State;
        if (state == null || _viewing) return;
        rect.Intersect(new SKRectI(0, 0, state.Width, state.Height));
        if (rect.Width <= 0 || rect.Height <= 0) return;
        PaintState next;
        SKBitmap cut;
        try
        {
            next = PaintOps.CutRegion(state, rect, out cut);
        }
        catch (ArgumentOutOfRangeException)
        {
            return;
        }
        string payload;
        try
        {
            payload = PaintClipboardContent.SerializeRegion(cut, state.Width, state.Height, rect);
        }
        catch
        {
            cut.Dispose();
            next.Base.Dispose();
            throw;
        }
        try
        {
            PaintClipboard.SetImage(cut, payload);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            cut.Dispose();
            next.Base.Dispose();
            AppLog.Warn("PIC: clipboard cut failed; the clipboard may be busy.", ex);
            return;
        }
        catch
        {
            cut.Dispose();
            next.Base.Dispose();
            throw;
        }
        cut.Dispose();
        PushState(next, imageChanged: true);
        AppLog.Info($"Cut picture region: {rect.Width}x{rect.Height}");
    }

    /// <summary>Copies a rectangle of the picture to the clipboard without changing the picture.</summary>
    public void CommitCopy(SKRectI rect)
    {
        var state = State;
        if (state == null || _viewing) return;
        rect.Intersect(new SKRectI(0, 0, state.Width, state.Height));
        if (rect.Width <= 0 || rect.Height <= 0) return;
        SKBitmap copy;
        try
        {
            copy = PaintOps.CopyRegion(state, rect);
        }
        catch (ArgumentOutOfRangeException)
        {
            return;
        }
        string payload;
        try
        {
            payload = PaintClipboardContent.SerializeRegion(copy, state.Width, state.Height, rect);
        }
        catch
        {
            copy.Dispose();
            throw;
        }
        try
        {
            PaintClipboard.SetImage(copy, payload);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            copy.Dispose();
            AppLog.Warn("PIC: clipboard copy failed; the clipboard may be busy.", ex);
            return;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
        copy.Dispose();
        AppLog.Info($"Copied picture region: {rect.Width}x{rect.Height}");
    }

    /// <summary>Copies the topmost annotation under a point as an editable record.</summary>
    public void CommitCopyAnnotationAt(SKPoint point)
    {
        var state = State;
        if (state == null || _viewing) return;
        var annotation = AnnotationGeometry.HitTest(state, point);
        if (annotation == null) return;
        if (!TryWriteAnnotationClipboard(state, annotation)) return;
        AppLog.Info($"Copied picture annotation: {annotation.GetType().Name}");
    }

    /// <summary>Cuts the topmost annotation under a point into the clipboard.</summary>
    public void CommitCutAnnotationAt(SKPoint point)
    {
        var state = State;
        if (state == null || _viewing) return;
        var annotation = AnnotationGeometry.HitTest(state, point);
        if (annotation == null) return;
        if (!TryWriteAnnotationClipboard(state, annotation)) return;
        if (_active.ActivePasteId is { } id && annotation is ImageAnnotation image && image.Id == id)
            _active.ActivePasteId = null;
        var next = PaintOps.RemoveAnnotation(state, annotation);
        if (ReferenceEquals(next, state)) return;
        PushState(next);
        AppLog.Info($"Cut picture annotation: {annotation.GetType().Name}");
    }

    private static bool TryWriteAnnotationClipboard(PaintState state, Annotation annotation)
    {
        try
        {
            var payload = PaintClipboardContent.SerializeAnnotations(new[] { annotation }, state.Width, state.Height);
            PaintClipboard.SetPayload(payload, PaintClipboardContent.PlainText(annotation));
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppLog.Warn("PIC: clipboard copy failed; the clipboard may be busy.", ex);
            return false;
        }
    }

    /// <summary>Frames the picture in a new canvas; <paramref name="bounds"/> is in old image pixels.</summary>
    public void CommitCanvasResize(SKRectI bounds)
    {
        var state = State;
        if (state == null || _viewing) return;
        if (bounds.Width < 1 || bounds.Height < 1) return;
        if (bounds.Left == 0 && bounds.Top == 0 && bounds.Width == state.Width && bounds.Height == state.Height) return;
        if (bounds.Width > PaintOps.MaxCanvasSide || bounds.Height > PaintOps.MaxCanvasSide ||
            (long)bounds.Width * bounds.Height > ImageCodec.MaxPixels) return;
        PaintState next;
        try
        {
            next = PaintOps.ResizeCanvas(state, bounds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return;
        }
        _canvas.OnCanvasResized(bounds.Left, bounds.Top);
        PushState(next, imageChanged: true);
        AppLog.Info($"Resized canvas: {state.Width}x{state.Height} -> {next.Width}x{next.Height}");
    }

    /// <summary>Moves the active pasted block to a new top-left inside the canvas.</summary>
    public void CommitBlockMove(Guid id, SKRect rect)
    {
        var state = State;
        if (state == null || _viewing) return;
        ImageAnnotation? block = null;
        foreach (var annotation in state.Annotations)
            if (annotation is ImageAnnotation image && image.Id == id)
            {
                block = image;
                break;
            }
        if (block == null) return;
        var sized = new SKRect(rect.Left, rect.Top, rect.Left + block.Image.Width, rect.Top + block.Image.Height);
        var clamped = PaintOps.ClampImageRect(sized, state.Width, state.Height);
        if (clamped.Left == block.Rect.Left && clamped.Top == block.Rect.Top) return;
        PushState(state.ReplaceAnnotation(block, block.WithRect(clamped)));
    }

    private static MenuItem Sep() => new() { Separator = true };

    internal List<MenuItem> BuildCanvasContextMenu()
    {
        var hasImage = _history != null;
        var editing = hasImage && !_viewing;
        MenuItem Item(string label, string icon, Action action, bool enabled = true, string? shortcut = null) => new()
        {
            Label = Loc.T(label),
            Icon = MenuIcon.FromName(icon),
            Action = action,
            Disabled = !enabled,
            Shortcut = shortcut,
        };
        var items = new List<MenuItem>
        {
            Item("Paste", "paste", PasteFromClipboard),
        };
        if (!hasImage)
        {
            items.Add(Sep());
            items.Add(Item("Open picture...", "folder-open", OpenPicture));
            items.Add(Item("New picture", "file-plus", NewPicture));
            return items;
        }
        items.Add(Item("Copy", "copy", CopyToClipboard));
        items.Add(Item("Cut", "cut", () => SetTool(PaintTool.Cut), editing));
        items.Add(Sep());
        items.Add(Item("Save", "save", () => Save(), editing, _shortcuts[ModuleShortcutAction.Save].Format()));
        items.Add(Item("Save As...", "save-all", () => SaveAs(), editing, _shortcuts[ModuleShortcutAction.SaveAs].Format()));
        items.Add(Sep());
        items.Add(Item("Rotate left 90°", "rotate-ccw", () => Rotate(-1), hasImage));
        items.Add(Item("Rotate right 90°", "rotate-cw", () => Rotate(1), hasImage));
        items.Add(Item("Rotate by angle...", "rotate", RotateByAngle, editing));
        items.Add(Item("Flip horizontal", "flip-horizontal", () => Flip(true), editing));
        items.Add(Item("Flip vertical", "flip-vertical", () => Flip(false), editing));
        items.Add(Sep());
        items.Add(Item("Resize picture...", "scale", ResizePicture, editing));
        items.Add(Sep());
        items.Add(Item("Zoom in", "zoom-in", ZoomIn));
        items.Add(Item("Zoom out", "zoom-out", ZoomOut));
        items.Add(Item("Fit to window", "maximize", FitToWindow));
        items.Add(Item("Actual size", "expand", ActualSize));
        return items;
    }

    public void ShowCanvasContextMenu(Point screenPoint)
    {
        Tooltips.Hide();
        var owner = FindForm();
        if (owner == null) return;
        MenuPopup.ShowMenu(owner, BuildCanvasContextMenu(), new Rectangle(screenPoint.X, screenPoint.Y, 0, 0),
            theme: ModuleTheme.Ui(ModuleKind.Pic));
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
        if (_history == null || _viewing || HasPendingPaste || !_history.Undo()) return;
        _canvas.AfterImageChanged();
        NotifyTitle();
    }

    public void Redo()
    {
        if (_history == null || _viewing || HasPendingPaste || !_history.Redo()) return;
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
            PaintClipboard.SetImage(flat);
            AppLog.Info("Copied picture to clipboard");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppLog.Warn("PIC: clipboard copy failed; the clipboard may be busy.", ex);
        }
    }

    public void PasteFromClipboard()
    {
        try
        {
            var content = PaintClipboardContent.Parse(PaintClipboard.ReadPayload());
            if (content != null)
            {
                PasteContent(content);
                return;
            }
            var pasted = PaintClipboard.ReadBitmap();
            if (pasted != null)
            {
                if (_history != null && !_viewing) AddPendingBitmap(pasted);
                else PasteAsNewPastedDocument(pasted);
                return;
            }
            var files = PaintClipboard.ImageFiles();
            foreach (var file in files)
            {
                if (FindFileWindow(file) is { } open) SwitchTo(open);
                else LoadPath(file, viewOnly: true);
            }
            if (files.Length == 0) AppLog.Info("PIC: the clipboard holds no picture.");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppLog.Warn("PIC: clipboard paste failed; the clipboard may be busy.", ex);
        }
    }

    private void PasteContent(PaintClipboardContent content)
    {
        if (content.Type == PaintClipboardContentType.Region)
        {
            PasteRegion(content);
            return;
        }
        if (content.Annotations.Count == 0) return;
        if (_history != null && !_viewing)
        {
            var state = State!;
            var bounds = AnnotationGeometry.Bounds(content.Annotations);
            var delta = AnnotationGeometry.PlacementDelta(bounds, state.Width, state.Height);
            var next = state;
            foreach (var annotation in content.Annotations)
                next = PaintOps.AddAnnotation(next, AnnotationGeometry.Translate(annotation, delta.X, delta.Y));
            PushState(next);
            AppLog.Info($"Pasted picture annotations: {content.Annotations.Count}");
            return;
        }
        var bitmap = new SKBitmap(new SKImageInfo(content.SourceWidth, content.SourceHeight,
            SKColorType.Rgba8888, SKAlphaType.Premul));
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        if (_history != null) AddWindow();
        LoadDocument(new PaintState(bitmap, content.Annotations), Loc.T("Pasted picture"), null, null, dirty: true);
        AppLog.Info($"Pasted picture annotations: {content.Annotations.Count}");
    }

    private void PasteRegion(PaintClipboardContent content)
    {
        var region = content.Bitmap;
        if (region == null) return;
        if (_history != null && !_viewing)
        {
            AddPendingBitmap(region);
            return;
        }
        PasteAsNewPastedDocument(region);
    }

    private void PasteAsNewPastedDocument(SKBitmap bitmap)
    {
        if (_history != null) AddWindow();
        SKBitmap placeholder;
        try
        {
            placeholder = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(placeholder);
            canvas.Clear(SKColors.Transparent);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        try
        {
            LoadDocument(new PaintState(placeholder), Loc.T("Pasted picture"), null, null, dirty: true);
        }
        catch
        {
            placeholder.Dispose();
            bitmap.Dispose();
            throw;
        }
        _active.Paste = new PasteSession { DiscardDocumentOnCancel = true };
        AddPendingBitmap(bitmap);
    }

    private void AddPendingBitmap(SKBitmap bitmap)
    {
        var state = State;
        if (state == null || _viewing || bitmap.Width < 1 || bitmap.Height < 1)
        {
            bitmap.Dispose();
            return;
        }
        var session = _paste;
        var created = session == null;
        session ??= new PasteSession();
        int x;
        if (session.DiscardDocumentOnCancel && session.Blocks.Count == 0)
        {
            x = 0;
        }
        else
        {
            float maxRight = state.Width;
            foreach (var existing in session.Blocks) maxRight = MathF.Max(maxRight, existing.Rect.Right);
            x = (int)MathF.Ceiling(maxRight);
        }
        long width = Math.Max(state.Width, (long)x + bitmap.Width);
        long height = Math.Max(state.Height, bitmap.Height);
        foreach (var existing in session.Blocks)
        {
            width = Math.Max(width, (long)MathF.Ceiling(existing.Rect.Right));
            height = Math.Max(height, (long)MathF.Ceiling(existing.Rect.Bottom));
        }
        if (width > PaintOps.MaxCanvasSide || height > PaintOps.MaxCanvasSide ||
            width * height > ImageCodec.MaxPixels)
        {
            bitmap.Dispose();
            AppLog.Warn("PIC: pasted picture would make the canvas too large.");
            return;
        }
        var block = new ImageAnnotation(new SKRect(x, 0, x + bitmap.Width, bitmap.Height), bitmap, Guid.NewGuid());
        session.Blocks.Add(block);
        session.SelectedId = block.Id;
        if (created) _active.Paste = session;
        _active.ActivePasteId = null;
        _canvas.OnPasteChanged(refit: true);
        RefreshTabs();
        RefreshStatus();
        NotifyTitle();
        AppLog.Info($"Pasted picture ready for adjustment at {x},0: {bitmap.Width}x{bitmap.Height}");
    }

    public void SelectPendingBlock(Guid? id)
    {
        if (_paste is not { } session) return;
        Guid? selected = null;
        if (id is { } wanted)
            foreach (var block in session.Blocks)
                if (block.Id == wanted)
                {
                    selected = wanted;
                    break;
                }
        if (session.SelectedId == selected) return;
        session.SelectedId = selected;
        _canvas.UpdateCursor();
        _canvas.Invalidate();
    }

    public bool UpdatePendingBlockRect(Guid id, SKRect rect)
    {
        var state = State;
        var session = _paste;
        if (state == null || session == null || _viewing) return false;
        var index = -1;
        for (var i = 0; i < session.Blocks.Count; i++)
            if (session.Blocks[i].Id == id)
            {
                index = i;
                break;
            }
        if (index < 0) return false;
        float left = MathF.Round(rect.Left), top = MathF.Round(rect.Top);
        float right = MathF.Round(rect.Right), bottom = MathF.Round(rect.Bottom);
        if (right < left) (left, right) = (right, left);
        if (bottom < top) (top, bottom) = (bottom, top);
        if (left < 0)
        {
            right -= left;
            left = 0;
        }
        if (top < 0)
        {
            bottom -= top;
            top = 0;
        }
        if (right - left < 1) right = left + 1;
        if (bottom - top < 1) bottom = top + 1;
        if (right > PaintOps.MaxCanvasSide || bottom > PaintOps.MaxCanvasSide) return false;
        long width = Math.Max(state.Width, (long)right);
        long height = Math.Max(state.Height, (long)bottom);
        for (var i = 0; i < session.Blocks.Count; i++)
        {
            if (i == index) continue;
            var other = session.Blocks[i];
            width = Math.Max(width, (long)MathF.Ceiling(other.Rect.Right));
            height = Math.Max(height, (long)MathF.Ceiling(other.Rect.Bottom));
        }
        if (width > PaintOps.MaxCanvasSide || height > PaintOps.MaxCanvasSide ||
            width * height > ImageCodec.MaxPixels) return false;
        session.Blocks[index] = session.Blocks[index].WithRect(new SKRect(left, top, right, bottom));
        _canvas.Invalidate();
        return true;
    }

    public bool ConfirmPaste()
    {
        var state = State;
        var session = _paste;
        if (state == null || session == null || session.Blocks.Count == 0) return false;
        PaintState next;
        try
        {
            next = PaintOps.ComposeBlocks(state, session.Blocks);
        }
        catch (ArgumentOutOfRangeException)
        {
            AppLog.Warn("PIC: pasted pictures would make the canvas too large.");
            return false;
        }
        var discardDocument = session.DiscardDocumentOnCancel;
        _active.Paste = null;
        _active.ActivePasteId = null;
        session.DisposeImages();
        if (discardDocument && _history != null)
        {
            // The placeholder document only existed to host the pending pictures; start its
            // history at the confirmed result so Undo does not reveal the 1x1 scaffold.
            _history.Reset(next);
            _savedState = null;
            _canvas.CancelDraft();
            _canvas.AfterImageChanged();
        }
        else
        {
            PushState(next, imageChanged: true);
        }
        RefreshTabs();
        RefreshStatus();
        NotifyTitle();
        AppLog.Info($"Applied pasted pictures: {next.Width}x{next.Height}");
        return true;
    }

    public bool CancelPaste()
    {
        var session = _paste;
        if (session == null || session.Blocks.Count == 0) return false;
        var discard = session.DiscardDocumentOnCancel;
        _active.Paste = null;
        _active.ActivePasteId = null;
        session.DisposeImages();
        if (discard)
        {
            if (_windows.Count > 1) RemoveWindow(_active);
            else ClearDocument();
        }
        else
        {
            _canvas.AfterImageChanged();
            RefreshTabs();
            RefreshStatus();
            NotifyTitle();
        }
        AppLog.Info("Cancelled pasted pictures");
        return true;
    }

    private bool CutActiveBlock()
    {
        var state = State;
        var block = ActiveBlock;
        if (state == null || _viewing || block == null) return false;
        var x = (int)MathF.Round(block.Rect.Left);
        var y = (int)MathF.Round(block.Rect.Top);
        var rect = new SKRectI(x, y, x + block.Image.Width, y + block.Image.Height);
        try
        {
            var payload = PaintClipboardContent.SerializeRegion(block.Image, state.Width, state.Height, rect);
            PaintClipboard.SetImage(block.Image, payload);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            AppLog.Warn("PIC: clipboard cut failed; the clipboard may be busy.", ex);
            return false;
        }
        _active.ActivePasteId = null;
        var next = PaintOps.RemoveAnnotation(state, block);
        if (ReferenceEquals(next, state)) return false;
        PushState(next);
        AppLog.Info($"Cut pasted picture block: {block.Image.Width}x{block.Image.Height}");
        return true;
    }

    // Keyboard --------------------------------------------------------------

    public bool HandleKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (HasPendingPaste)
        {
            if (key == Keys.Escape)
            {
                CancelPaste();
                return true;
            }
            if (key == Keys.Enter)
            {
                ConfirmPaste();
                return true;
            }
        }
        if (key == Keys.Escape)
        {
            if (_viewing)
            {
                SetViewing(false);
                return true;
            }
            if (ActiveText != null)
            {
                SelectText(null);
                return true;
            }
            _canvas.CancelDraft();
            _canvas.Invalidate();
            return true;
        }
        if (key == Keys.Delete && !HasPendingPaste && ActiveText != null)
        {
            DeleteActiveText();
            return true;
        }
        if (!_viewing)
        {
            if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Undo, keyData))
            {
                if (!HasPendingPaste) Undo();
                return true;
            }
            if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Redo, keyData))
            {
                if (!HasPendingPaste) Redo();
                return true;
            }
            if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.Save, keyData))
            {
                Save();
                return true;
            }
            if (ModuleShortcuts.Matches(_shortcuts, ModuleShortcutAction.SaveAs, keyData))
            {
                SaveAs();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.Z) &&
                _shortcuts[ModuleShortcutAction.Redo] == ModuleShortcuts.Default(ModuleKind.Pic, ModuleShortcutAction.Redo))
            {
                Redo();
                return true;
            }
        }
        if ((keyData & Keys.Alt) != 0) return false;
        if ((keyData & Keys.Control) != 0)
        {
            if (key == Keys.C)
            {
                if (HasDocument) CopyToClipboard();
                return true;
            }
            if (key == Keys.X)
            {
                if (HasPendingPaste) return true;
                if (HasDocument && !_viewing && !CutActiveBlock())
                    SetTool(PaintTool.Cut);
                return true;
            }
            if (key == Keys.V)
            {
                PasteFromClipboard();
                return true;
            }
            if (key == Keys.Tab)
            {
                if (_windows.Count > 1) Cycle((keyData & Keys.Shift) != 0 ? -1 : 1);
                return true;
            }
        }
        return false;
    }
}
