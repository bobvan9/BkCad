// The application shell: WinForms + SkiaSharp around the editor (the
// reference app.js, reduced to the desktop essentials so far).

using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Commands;
using BkCad.Geometry;
using BkCad.Io;
using BkCad.Rendering;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using CadEditor = BkCad.Editor.Editor;

namespace BkCad.App;

public sealed class MainForm : Form
{
    private readonly Camera _cam = new();
    private readonly Painter _painter;
    private readonly OverlayPainter _overlay = new();
    private readonly CanvasRenderer _renderer;
    private readonly ShellUi _ui;
    private readonly ShellApp _app;
    private readonly CadEditor _editor;
    private EditorDoc _doc;
    private IDisposable _changeSub;
    private readonly List<(double Cx, double Cy, double Scale)> _viewStack = new();

    private readonly CadCanvas _canvas;
    private readonly Label _promptLabel;
    private readonly TextBox _cmd;
    private readonly FlowLayoutPanel _options;
    private readonly TableLayoutPanel _promptRow;
    private readonly Panel _bottom;
    private readonly RichTextBox _log;
    private readonly ToolStripStatusLabel _statusCoords;
    private readonly ToolStripStatusLabel _statusInfo;
    private readonly ToolStripStatusLabel _statusToast;
    private readonly ToolStripButton _osnapBtn;
    private readonly ToolStripButton _orthoBtn;
    private readonly ToolStripButton _polarBtn;
    private readonly ToolStripButton _gridBtn;
    private readonly ToolStripButton _dynBtn;
    private readonly ToolStripButton _lwBtn;
    private readonly System.Windows.Forms.Timer _toastTimer;
    private TextBox? _textEditor;
    private TaskCompletionSource<string?>? _textTcs;
    private bool _finishingText;

    public MainForm(Drawing drawing, string name)
    {
        Text = "BkCad";
        MinimumSize = new Size(900, 600);
        Size = new Size(1400, 900);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _cam.SetSize(800, 600);
        _painter = new Painter(_cam);
        _renderer = new CanvasRenderer(this);
        _ui = new ShellUi(this);
        _app = new ShellApp(this);
        _editor = new CadEditor(_renderer, _cam, _overlay, _ui, CommandRegistry.BuildRegistry())
        {
            App = _app,
        };
        _doc = new EditorDoc { Drawing = drawing, Index = new SpatialIndex(drawing), Name = name };
        _changeSub = Watch(drawing);

        // Layout: canvas on top, the command line under it, the status bar at the very bottom.
        _canvas = new CadCanvas(this) { Dock = DockStyle.Fill, TabStop = true };
        _promptLabel = new Label
        {
            Text = "Command:",
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 8, 4, 0),
            Font = new Font("Consolas", 10),
        };
        _cmd = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 10),
            BackColor = SystemColors.Window,
        };
        _options = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Padding = new Padding(4, 2, 6, 2),
        };
        _promptRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
        };
        _promptRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _promptRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _promptRow.Controls.Add(_promptLabel, 0, 0);
        _promptRow.Controls.Add(_cmd, 1, 0);
        _bottom = new Panel { Dock = DockStyle.Fill };
        _bottom.Controls.Add(_options);
        _bottom.Controls.Add(_promptRow);

        _log = new RichTextBox
        {
            Dock = DockStyle.Bottom,
            Height = 110,
            ReadOnly = true,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(24, 28, 34),
            ForeColor = Color.Gainsboro,
            Font = new Font("Consolas", 9),
            HideSelection = false,
        };

        var status = new StatusStrip { SizingGrip = false, BackColor = Color.FromArgb(240, 240, 240) };
        _statusCoords = new ToolStripStatusLabel("X: 0.0000   Y: 0.0000") { AutoSize = true };
        _statusInfo = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _statusToast = new ToolStripStatusLabel("") { AutoSize = true };
        _osnapBtn = Toggle("OSNAP", () => _editor.Settings.Osnap = !_editor.Settings.Osnap);
        _orthoBtn = Toggle("ORTHO", () => _editor.Settings.Ortho = !_editor.Settings.Ortho);
        _polarBtn = Toggle("POLAR", () => _editor.Settings.Polar = !_editor.Settings.Polar);
        _gridBtn = Toggle("GRID", () => _editor.Settings.Grid = !_editor.Settings.Grid);
        _dynBtn = Toggle("DYN", () => _editor.Settings.Dyn = !_editor.Settings.Dyn);
        _lwBtn = Toggle("LWT", () => _editor.Settings.LwDisplay = !_editor.Settings.LwDisplay);
        status.Items.Add(_statusCoords);
        status.Items.Add(new ToolStripSeparator());
        status.Items.Add(_statusInfo);
        status.Items.Add(_statusToast);
        status.Items.Add(new ToolStripSeparator());
        status.Items.Add(_osnapBtn);
        status.Items.Add(_orthoBtn);
        status.Items.Add(_polarBtn);
        status.Items.Add(_gridBtn);
        status.Items.Add(_dynBtn);
        status.Items.Add(_lwBtn);

        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.Controls.Add(_canvas, 0, 0);
        main.Controls.Add(_bottom, 0, 1);
        main.Controls.Add(status, 0, 2);
        Controls.Add(main);

        _toastTimer = new System.Windows.Forms.Timer { Interval = 2600 };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _statusToast.Text = "";
        };

        _editor.Attach(_doc);
        _cmd.KeyDown += CmdKeyDown;
        _canvas.MouseLeave += (_, _) => _editor.PointerLeave("mouse");
        Load += (_, _) =>
        {
            _cam.SetSize(Math.Max(1, _canvas.ClientSize.Width), Math.Max(1, _canvas.ClientSize.Height));
            LayoutCommandBar();
            _editor.ZoomExtents();
            UpdateToggles();
            _cmd.Focus();
            LogLine("Ready. Type a command; Enter repeats the last one.", "muted");
        };
    }

    private IDisposable Watch(Drawing drawing) => drawing.On(change =>
    {
        if (!ReferenceEquals(drawing, _doc.Drawing)) return;
        _doc.Index.ApplyChange(change);
        if (_editor.Selection.Count > 0)
        {
            var alive = _editor.Selection.Where(id => drawing.Entities.Contains(id)).ToList();
            if (alive.Count != _editor.Selection.Count) _editor.SetSelection(alive);
        }
        UpdateTitle();
    });

    private ToolStripButton Toggle(string text, Action toggle)
    {
        var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text };
        b.Click += (_, _) =>
        {
            toggle();
            UpdateToggles();
            _canvas.Invalidate();
        };
        return b;
    }

    private void UpdateToggles()
    {
        var s = _editor.Settings;
        _osnapBtn.Checked = s.Osnap;
        _orthoBtn.Checked = s.Ortho;
        _polarBtn.Checked = s.Polar;
        _gridBtn.Checked = s.Grid;
        _dynBtn.Checked = s.Dyn;
        _lwBtn.Checked = s.LwDisplay;
    }

    // Painting ---------------------------------------------------------------

    internal void RenderScene(SKCanvas canvas, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        _cam.SetSize(width, height);
        _painter.Options.Grid = _editor.Settings.Grid;
        _painter.Options.LwDisplay = _editor.Settings.LwDisplay;
        _painter.Draw(canvas, _doc.Drawing, 1, _renderer.Selection, _renderer.Hover,
            DrawPreviews, _renderer.DragMatrix, _renderer.Hidden);
        _overlay.Render(canvas, width, height, 1);
    }

    private void DrawPreviews(IDisplaySink sink, EmitContext ctx)
    {
        foreach (var pe in _renderer.Preview)
        {
            var ent = _renderer.PreviewMatrix is { } m ? Transform.TransformEntity(pe, m) : pe;
            foreach (var item in _painter.RecordEntity(ent, ctx))
            {
                switch (item)
                {
                    case LineItem l:
                        sink.Line(l.Pts, l.Closed, l.Style);
                        break;
                    case FillItem f:
                        sink.Fill(f.Rings, f.Style);
                        break;
                }
            }
        }
    }

    internal void InvalidateCanvas() => _canvas.Invalidate();

    // Command line -----------------------------------------------------------

    private void CmdKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            var text = _cmd.Text;
            _cmd.Text = "";
            _editor.Submit(text);
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            _cmd.Text = "";
            _editor.CancelAll();
            _canvas.Invalidate();
        }
        else if (e.KeyCode == Keys.Up)
        {
            e.SuppressKeyPress = true;
            if (_editor.LastCommand != null) _cmd.Text = _editor.LastCommand;
        }
    }

    internal string InputText => _cmd.Text;

    internal void SetInputText(string text)
    {
        _cmd.Text = text;
        _cmd.SelectionStart = text.Length;
    }

    internal void ShowPrompt(string? text, IReadOnlyList<PromptOption>? options, string? defaultLabel)
    {
        _promptLabel.Text = text == null
            ? "Command:"
            : defaultLabel != null && options is { Count: > 0 }
                ? $"{text} <{defaultLabel}>:"
                : $"{text}:";
        _options.SuspendLayout();
        _options.Controls.Clear();
        if (options != null)
        {
            foreach (var o in options)
            {
                var b = new Button
                {
                    Text = o.Label,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = new Padding(8, 2, 8, 2),
                    Margin = new Padding(0, 2, 6, 2),
                    FlatStyle = FlatStyle.System,
                };
                var key = o.Key;
                b.Click += (_, _) =>
                {
                    _editor.Submit(key);
                    _cmd.Focus();
                };
                _options.Controls.Add(b);
            }
        }
        _options.ResumeLayout();
        LayoutCommandBar();
    }

    private void LayoutCommandBar()
    {
        _bottom.Height = _promptRow.PreferredSize.Height + _options.PreferredSize.Height;
    }

    internal void LogLine(string text, string kind)
    {
        var color = kind switch
        {
            "error" => Color.FromArgb(255, 120, 120),
            "muted" => Color.FromArgb(150, 155, 165),
            "result" => Color.FromArgb(150, 220, 160),
            "command" => Color.FromArgb(120, 170, 255),
            "input" => Color.FromArgb(220, 220, 220),
            _ => Color.Gainsboro,
        };
        _log.SelectionStart = _log.TextLength;
        _log.SelectionLength = 0;
        _log.SelectionColor = color;
        _log.AppendText(text + "\n");
        _log.SelectionColor = Color.Gainsboro;
        _log.ScrollToCaret();
        if (_log.Lines.Length > 400)
        {
            var keep = _log.Lines.Skip(_log.Lines.Length - 300).ToArray();
            _log.Text = string.Join("\n", keep);
            _log.ScrollToCaret();
        }
    }

    internal void ShowCoords(double x, double y, Pt? basePoint)
    {
        var h = _doc.Drawing.Header;
        var text = $"X: {Units.FormatLinear(x, h)}   Y: {Units.FormatLinear(y, h)}";
        if (basePoint is { } b)
            text += $"   dX: {Units.FormatLinear(x - b.X, h)}   dY: {Units.FormatLinear(y - b.Y, h)}";
        _statusCoords.Text = text;
    }

    internal void ShowToast(string message)
    {
        _statusToast.Text = message;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    internal void CommandChanged(CommandDef? def)
    {
        _statusInfo.Text = def?.Label ?? "Ready";
        UpdateTitle();
    }

    internal void SelectionChanged()
    {
        var n = _editor.Selection.Count;
        _statusInfo.Text = n > 0 ? $"{n} selected" : (_editor.Active?.Def.Label ?? "Ready");
    }

    internal void UpdateTitle()
    {
        var star = _doc.Drawing.Modified ? " *" : "";
        Text = $"BkCad - {_doc.Name}{star}";
    }

    internal void ShowContextMenu(double x, double y, IReadOnlyList<MenuEntry>? items)
    {
        if (items == null)
        {
            items =
            [
                new() { Label = "Undo", Shortcut = "Ctrl+Z", Action = Undo },
                new() { Label = "Redo", Shortcut = "Ctrl+Y", Action = Redo },
                MenuEntry.Sep(),
                new() { Label = "Zoom extents", Action = () => _editor.ZoomExtents() },
                new() { Label = "Select all", Action = () => _editor.SetSelection(_editor.AllEditable()) },
            ];
        }
        var menu = new ContextMenuStrip();
        void Add(IEnumerable<MenuEntry> entries, ToolStripItemCollection into)
        {
            foreach (var e in entries)
            {
                if (e.Separator)
                {
                    into.Add(new ToolStripSeparator());
                    continue;
                }
                var mi = new ToolStripMenuItem(e.Label ?? "");
                if (e.Shortcut != null) mi.ShortcutKeyDisplayString = e.Shortcut;
                if (e.Action != null)
                {
                    var action = e.Action;
                    mi.Click += (_, _) => action();
                }
                if (e.Submenu is { Count: > 0 })
                {
                    Add(e.Submenu, mi.DropDownItems);
                }
                into.Add(mi);
            }
        }
        Add(items, menu.Items);
        menu.Show(_canvas, new Point((int)x, (int)y));
    }

    // In-place text editing --------------------------------------------------

    internal bool FinishTextEditor()
    {
        if (_textEditor == null) return false;
        FinishText(commit: true);
        return true;
    }

    private void FinishText(bool commit)
    {
        var text = _textEditor;
        if (text == null || _finishingText) return;
        _finishingText = true;
        var value = text.Text;
        _textEditor = null;
        _canvas.Controls.Remove(text);
        text.Dispose();
        _finishingText = false;
        var tcs = _textTcs;
        _textTcs = null;
        tcs?.TrySetResult(commit ? value : null);
        _cmd.Focus();
        _canvas.Invalidate();
    }

    internal Task<string?> EditText(TextEditOptions opts)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var s = _cam.ToScreen(opts.Anchor.X, opts.Anchor.Y);
        var text = new TextBox
        {
            Text = opts.Initial,
            Multiline = opts.Multiline,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(250, 250, 250),
            Font = new Font("Segoe UI", (float)Math.Clamp(opts.Height * _cam.Scale * 0.75, 8, 48)),
            Location = new Point((int)s.X, (int)s.Y),
            Width = Math.Max(120, opts.Multiline && opts.Width > 0 ? (int)(opts.Width * _cam.Scale) : 260),
            Height = Math.Max(24, (int)(opts.Height * _cam.Scale * 1.4)),
        };
        _textEditor = text;
        _textTcs = tcs;
        text.TextChanged += (_, _) => opts.OnChange?.Invoke(text.Text);
        text.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && (!opts.Multiline || e.Control))
            {
                e.SuppressKeyPress = true;
                FinishText(commit: true);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                FinishText(commit: false);
            }
        };
        text.LostFocus += (_, _) =>
        {
            if (_textEditor == text && !_finishingText) FinishText(commit: true);
        };
        _canvas.Controls.Add(text);
        text.BringToFront();
        text.Focus();
        text.SelectAll();
        return tcs.Task;
    }

    internal void EditEntity(int id)
    {
        // The properties panel arrives later; for now report the picked object.
        var e = _doc.Drawing.Get(id);
        if (e == null) return;
        LogLine($"{e.Type} (id {id}) on layer \"{e.Layer}\"", "result");
    }

    // History and views ------------------------------------------------------

    internal void Undo()
    {
        var label = _doc.Drawing.Undo();
        if (label == null)
        {
            LogLine("Nothing to undo.", "muted");
            return;
        }
        AfterHistory();
        LogLine($"Undo: {label}", "muted");
    }

    internal void Redo()
    {
        var label = _doc.Drawing.Redo();
        if (label == null)
        {
            LogLine("Nothing to redo.", "muted");
            return;
        }
        AfterHistory();
        LogLine($"Redo: {label}", "muted");
    }

    private void AfterHistory()
    {
        var alive = _editor.Selection.Where(id => _doc.Drawing.Entities.Contains(id)).ToList();
        _editor.SetSelection(alive);
        _editor.DrawOverlay();
        _canvas.Invalidate();
        UpdateTitle();
    }

    internal void PushView()
    {
        _viewStack.Add((_cam.Cx, _cam.Cy, _cam.Scale));
        if (_viewStack.Count > 64) _viewStack.RemoveAt(0);
    }

    internal void ZoomPrevious()
    {
        if (_viewStack.Count == 0)
        {
            LogLine("No previous view.", "muted");
            return;
        }
        var (cx, cy, scale) = _viewStack[^1];
        _viewStack.RemoveAt(_viewStack.Count - 1);
        _cam.SetState(cx, cy, scale);
        _editor.ViewChanged();
    }

    // Shell commands ---------------------------------------------------------

    internal Task RunAppCommand(string method, object? args)
    {
        switch (method)
        {
            case "newDrawing":
            case "closeDrawing":
                OpenDrawing(new Drawing(), "Drawing1");
                LogLine("New drawing.", "muted");
                break;
            case "open":
                OpenFile();
                break;
            case "save":
                SaveDrawing(false);
                break;
            case "saveAs":
                SaveDrawing(true);
                break;
            case "importFile":
                OpenFile("Import DXF or DWG", "DXF/DWG (*.dxf;*.dwg)|*.dxf;*.dwg|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg");
                break;
            case "exportDxf":
                ExportAs("dxf");
                break;
            case "exportDwg":
                ExportAs("dwg");
                break;
            case "toggleSetting" when args as string == "grid":
                _editor.Settings.Grid = !_editor.Settings.Grid;
                UpdateToggles();
                _canvas.Invalidate();
                break;
            default:
                LogLine($"{method}: this panel is not available yet.", "muted");
                break;
        }
        return Task.CompletedTask;
    }

    internal void OpenDrawing(Drawing drawing, string name, string? file = null)
    {
        _changeSub.Dispose();
        _doc = new EditorDoc { Drawing = drawing, Index = new SpatialIndex(drawing), Name = name, File = file };
        _changeSub = Watch(drawing);
        _editor.Attach(_doc);
        _editor.ZoomExtents();
        UpdateTitle();
    }

    private void OpenFile(string title = "Open drawing",
        string filter = "Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad|DXF (*.dxf)|*.dxf|DWG (*.dwg)|*.dwg|BkCad drawing (*.cad)|*.cad|All files (*.*)|*.*")
    {
        using var dlg = new OpenFileDialog { Title = title, Filter = filter };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var path = dlg.FileName;
        try
        {
            var kind = NativeFile.FileKind(path);
            var drawing = kind switch
            {
                "native" => NativeFile.Decode(File.ReadAllBytes(path)),
                "dxf" or "dwg" => Dxf.ImportFile(path),
                _ => throw new InvalidDataException("Choose a .dwg, .dxf or .cad file."),
            };
            OpenDrawing(drawing, NativeFile.BaseName(path), path);
            LogLine($"Opened {Path.GetFileName(path)} ({drawing.Entities.Count} objects)", "muted");
        }
        catch (Exception ex)
        {
            LogLine($"Could not open the file. {ex.Message}", "error");
        }
    }

    private void SaveDrawing(bool saveAs)
    {
        var path = _doc.File;
        if (saveAs || path == null || NativeFile.FileKind(path) is not ("dxf" or "dwg"))
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Save drawing",
                Filter = "DWG (*.dwg)|*.dwg|DXF (*.dxf)|*.dxf|BkCad drawing (*.cad)|*.cad",
                FileName = _doc.Name,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }
        try
        {
            if (NativeFile.FileKind(path) == "native") File.WriteAllBytes(path, NativeFile.Encode(_doc.Drawing));
            else Dxf.ExportFile(_doc.Drawing, path);
            _doc.File = path;
            _doc.Name = NativeFile.BaseName(path);
            _doc.Drawing.MarkSaved();
            UpdateTitle();
            LogLine($"Saved {Path.GetFileName(path)}", "muted");
        }
        catch (Exception ex)
        {
            LogLine($"Could not save the file. {ex.Message}", "error");
        }
    }

    private void ExportAs(string kind)
    {
        using var dlg = new SaveFileDialog
        {
            Title = kind == "dxf" ? "Export DXF" : "Export DWG",
            Filter = kind == "dxf" ? "DXF (*.dxf)|*.dxf" : "DWG (*.dwg)|*.dwg",
            FileName = _doc.Name + NativeFile.KindExt(kind),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Dxf.ExportFile(_doc.Drawing, dlg.FileName);
            LogLine($"Exported {Path.GetFileName(dlg.FileName)}", "muted");
        }
        catch (Exception ex)
        {
            LogLine($"Could not export the file. {ex.Message}", "error");
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _changeSub.Dispose();
        base.OnFormClosed(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Z))
        {
            Undo();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Y))
        {
            Redo();
            return true;
        }
        if (keyData == (Keys.Control | Keys.S))
        {
            SaveDrawing(false);
            return true;
        }
        if (keyData == (Keys.Control | Keys.O))
        {
            OpenFile();
            return true;
        }
        if (keyData == (Keys.Control | Keys.N))
        {
            _ = RunAppCommand("newDrawing", null);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Input ------------------------------------------------------------------

    internal void CanvasKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            _editor.CancelAll();
            _canvas.Invalidate();
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Delete)
        {
            if (_editor.Selection.Count > 0) _ = _editor.RunAsync("ERASE");
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.F3)
        {
            _editor.Settings.Osnap = !_editor.Settings.Osnap;
            UpdateToggles();
            e.SuppressKeyPress = true;
        }
    }

    internal void CanvasKeyPress(KeyPressEventArgs e)
    {
        if (char.IsLetterOrDigit(e.KeyChar) || e.KeyChar is ' ' or '-' or '_')
        {
            _cmd.Focus();
            _cmd.Text += e.KeyChar;
            _cmd.SelectionStart = _cmd.Text.Length;
            e.Handled = true;
        }
    }

    internal void Pointer(PointerInfo info, bool down, bool up, bool doubleClick)
    {
        if (down) _editor.PointerDown(info);
        else if (doubleClick) _editor.DoubleClick(info);
        else if (up) _editor.PointerUp(info);
        else _editor.PointerMove(info);
    }

    internal void WheelAt(PointerInfo info) => _editor.Wheel(info);

    internal void ContextMenuAt(double sx, double sy) => _editor.ContextMenuAt(sx, sy);

    /// <summary>The editor (inspection and tests).</summary>
    public CadEditor Ed => _editor;

    // Nested helpers ---------------------------------------------------------

    private sealed class CadCanvas : SKControl
    {
        private readonly MainForm _f;

        public CadCanvas(MainForm f)
        {
            _f = f;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Color.FromArgb(33, 38, 46);
        }

        protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
        {
            _f.RenderScene(e.Surface.Canvas, e.Info.Width, e.Info.Height);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            _f.Pointer(ToInfo(e, e.Button), down: true, up: false, doubleClick: e.Clicks == 2);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _f.Pointer(ToInfo(e, MouseButtons.None), down: false, up: false, doubleClick: false);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) _f.ContextMenuAt(e.X, e.Y);
            else _f.Pointer(ToInfo(e, e.Button), down: false, up: true, doubleClick: false);
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var info = ToInfo(e, MouseButtons.None);
            info.DeltaY = e.Delta;
            _f.WheelAt(info);
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Delete or Keys.Escape or Keys.F3 || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            _f.CanvasKeyDown(e);
            if (!e.SuppressKeyPress) base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            _f.CanvasKeyPress(e);
            if (!e.Handled) base.OnKeyPress(e);
        }

        private PointerInfo ToInfo(MouseEventArgs e, MouseButtons button) => new()
        {
            PointerId = 1,
            PointerType = "mouse",
            Button = button switch
            {
                MouseButtons.Left => 0,
                MouseButtons.Middle => 1,
                MouseButtons.Right => 2,
                _ => -1,
            },
            ShiftKey = ModifierKeys.HasFlag(Keys.Shift),
            CtrlKey = ModifierKeys.HasFlag(Keys.Control),
            Sx = e.X,
            Sy = e.Y,
        };
    }

    private sealed class CanvasRenderer : EditorRenderer
    {
        private readonly MainForm _f;
        public HashSet<int> Selection = new();
        public List<Entity> Preview = new();
        public Matrix2D? PreviewMatrix;
        public Matrix2D? DragMatrix;
        public HashSet<int>? Hidden;
        public int? Hover;

        public CanvasRenderer(MainForm f) => _f = f;

        public override void SetSelection(IReadOnlySet<int> ids)
        {
            Selection = new HashSet<int>(ids);
            _f.InvalidateCanvas();
        }

        public override void SetPreview(IReadOnlyList<Entity>? entities, Matrix2D? matrix = null)
        {
            Preview = entities != null ? new List<Entity>(entities) : new List<Entity>();
            PreviewMatrix = matrix;
            _f.InvalidateCanvas();
        }

        public override void SetDragMatrix(Matrix2D? matrix)
        {
            DragMatrix = matrix;
            _f.InvalidateCanvas();
        }

        public override void SetHidden(IReadOnlySet<int>? ids)
        {
            Hidden = ids != null ? new HashSet<int>(ids) : null;
            _f.InvalidateCanvas();
        }

        public override void SetHover(int? id)
        {
            Hover = id;
            _f.InvalidateCanvas();
        }

        public override void RebuildAll() => _f.InvalidateCanvas();

        public override void Invalidate() => _f.InvalidateCanvas();
    }

    private sealed class ShellUi : EditorUi
    {
        private readonly MainForm _f;
        public ShellUi(MainForm f) => _f = f;

        public override void Prompt(string? text, IReadOnlyList<PromptOption>? options = null, string? defaultLabel = null)
            => _f.ShowPrompt(text, options, defaultLabel);

        public override void Log(string text, string kind = "info") => _f.LogLine(text, kind);

        public override void Coords(double x, double y, Pt? basePoint = null) => _f.ShowCoords(x, y, basePoint);

        public override string Input() => _f.InputText;

        public override void SetInput(string text) => _f.SetInputText(text);

        public override void Status() { }

        public override void ContextMenu(double x, double y, IReadOnlyList<MenuEntry>? items) =>
            _f.ShowContextMenu(x, y, items);

        public override void Toast(string message) => _f.ShowToast(message);

        public override void ViewChanged() => _f.InvalidateCanvas();

        public override void CommandChanged(CommandDef? def) => _f.CommandChanged(def);

        public override void SelectionChanged() => _f.SelectionChanged();

        public override void EditEntity(int id) => _f.EditEntity(id);

        public override bool FinishTextEditor() => _f.FinishTextEditor();

        public override Task<string?> EditText(TextEditOptions opts) => _f.EditText(opts);

        public override (double Left, double Top, double Right, double Bottom)? ViewInsets() =>
            (0, 0, 0, _f._bottom.Height);

        public override double UcsLift() => 0;

        public override void Panning(bool on) => _f._canvas.Cursor = on ? Cursors.Hand : Cursors.Cross;

        public override void Post(Action action)
        {
            if (_f.IsHandleCreated) _f.BeginInvoke(() =>
            {
                action();
                _f.InvalidateCanvas();
            });
            else action();
        }
    }

    private sealed class ShellApp : EditorApp
    {
        private readonly MainForm _f;
        public ShellApp(MainForm f) => _f = f;

        public override void PushView() => _f.PushView();
        public override void ZoomPrevious() => _f.ZoomPrevious();
        public override void Undo() => _f.Undo();
        public override void Redo() => _f.Redo();
        public override Task RunAppCommand(string method, object? args) => _f.RunAppCommand(method, args);
    }
}
