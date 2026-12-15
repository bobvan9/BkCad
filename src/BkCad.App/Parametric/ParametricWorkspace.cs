// The parametric workspace: the WinForms port of the part-modeling window
// (app.ts / shell.ts / fileops.ts): design tree and PropertyManager pane,
// viewport HUD, toasts, status bar and file operations.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Parametric;
using BkCad.Parametric.App;
using BkCad.Parametric.Formats.Sldprt;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Platform;
using BkCad.Parametric.Render;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace : Control
{
    private const float TabsH = 37f;
    private const float StatusH = 26f;
    private const float LeftMin = 200f;
    private const float LeftMax = 520f;

    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] DisplayStyleOrder =
    {
        DisplayStyles.ShadedEdges, DisplayStyles.Shaded, DisplayStyles.HiddenRemoved,
        DisplayStyles.HiddenVisible, DisplayStyles.Wireframe,
    };

    private readonly MainForm _host;
    private readonly ParametricSession _session = new();
    private readonly ParametricViewport _viewport;
    private readonly StartCardControl _start;
    private Settings _settings = AppSettings.Default;
    private bool _activated;
    private bool _loading;
    private PartLocation? _location;
    private (string Path, FileVersion Version)? _known;
    private PartLocation? _savedElsewhere;
    private int _revision;
    private int _documentVersion;
    private CancellationTokenSource? _openRequest;
    private (int Version, Task<bool> Task)? _queuedSave;
    private string _shownColor = "";
    private float _leftW = 280f;
    private string _leftTab = "tree";
    private string _hoverTag = "";
    private string _pressedTab = "";
    private bool _splitDrag;
    private string _statusText = "Ready";
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 5000 };
    private string _rebuildText = "";
    private string _rebuildTitle = "";
    private RectangleF _tabTreeRect, _tabPmRect, _unitsRect, _rebuildRect;
    private string _lastClickKey = "";
    private long _lastClickTick;
    private readonly Dictionary<string, int> _untitledCounts = new() { ["Part"] = 1, ["Assembly"] = 0 };
    private bool _nudged;

    public ParametricWorkspace(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
        BackColor = ParametricTheme.Color("--viewport");

        _viewport = new ParametricViewport(_session)
        {
            PaintOverlay = PaintViewportOverlay,
            OverlayDown = OverlayDownHandler,
            OverlayMove = OverlayMoveHandler,
            OverlayUp = OverlayUpHandler,
            OverlayLeave = OverlayLeaveHandler,
        };
        _viewport.Clicked += OnViewportClick;
        _viewport.ContextRequested += OnViewportContextMenu;
        _viewport.ContextChanged += OnSelectionChange;
        _viewport.GotFocus += (_, _) =>
        {
            if (_treeFocused || _ribbonTabFocused)
            {
                _treeFocused = false;
                _ribbonTabFocused = false;
                Invalidate();
            }
        };

        _filterBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = false,
            Font = ChromeStyle.Ui(12),
            PlaceholderText = "Filter",
            AccessibleName = "Filter the design tree",
            Visible = false,
            TabStop = true,
        };
        _filterBox.TextChanged += (_, _) =>
        {
            var f = _filterBox.Text.Trim().ToLowerInvariant();
            if (f == _filter) return;
            _filter = f;
            InvalidateTree();
        };
        _filterBox.Enter += (_, _) =>
        {
            if (_treeFocused) { _treeFocused = false; Invalidate(); }
        };

        _renameBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = false,
            Font = ChromeStyle.Ui(13),
            Visible = false,
            TabStop = false,
        };
        _renameBox.TextChanged += (_, _) =>
        {
            if (_renamingId != null) { _renameInvalid = false; ApplyTextBoxColors(); }
            Invalidate();
        };
        _renameBox.LostFocus += (_, _) =>
        {
            if (_renamingId != null && !_renameClosing) FinishRename(true);
        };

        _start = new StartCardControl(this) { Visible = false };
        Controls.Add(_viewport);
        Controls.Add(_start);
        Controls.Add(_filterBox);
        Controls.Add(_renameBox);

        WirePanelHooks();
        _session.Store.On(OnStoreChange);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _statusText = DefaultStatus();
            Invalidate();
        };
        _toastTimer.Tick += (_, _) => TickToasts();
        Resize += (_, _) => ArrangeChildren();
    }

    /// <summary>First entry into parametric mode: desktop seams, settings, commands and the start screen.</summary>
    internal void Activate()
    {
        if (_activated) { SyncChrome(); return; }
        ParametricDesktop.Install();
        LoadSettings();
        RegisterCommands();
        _commands.Changed += OnCommandsChanged;
        _activated = true;
        ParametricTheme.SyncChoice(_host.ThemePreference);
        ApplySettingsToViewport();
        _viewport.ApplyTheme();
        ApplyTextBoxColors();
        NewDocument("Part1");
        _start.ShowCard();
        SyncChrome();
        ArrangeChildren();
        Invalidate();
    }

    private void LoadSettings()
    {
        try
        {
            var text = Files.LocalStorage?.GetItem("parametric:settings");
            if (!string.IsNullOrEmpty(text))
            {
                var node = JsonNode.Parse(text);
                _settings = AppSettings.NormalizeSettings(node, AppSettings.Default);
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
        _session.Settings = _settings;
    }

    private void SaveSettings()
    {
        try
        {
            Files.StoreLocally("parametric:settings", JsonSerializer.Serialize(_settings, CamelJson));
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    private void ApplySettingsToViewport()
    {
        _viewport.ShowPlanes = _settings.ShowPlanes;
        _viewport.ShowOrigin = _settings.ShowOrigin;
        _viewport.ShowSketches = _settings.ShowSketches;
        _viewport.InvertZoom = _settings.InvertZoom;
        _session.Settings = _settings;
    }

    /// <summary>app.changeSettings: normalize the patched settings, apply them; the caller saves.</summary>
    internal void ChangeSettings(Func<Settings, Settings> patch)
    {
        var quality = _settings.Quality;
        var next = patch(_settings);
        var node = JsonSerializer.SerializeToNode(next, CamelJson);
        _settings = AppSettings.NormalizeSettings(node, _settings);
        ApplySettingsToViewport();
        _viewport.RefreshStates();
        _viewport.Invalidate();
        _commands.NotifyChanged();
        if (_settings.Quality != quality) RebuildNow();
        _start.Invalidate();
        Invalidate();
    }

    /// <summary>syncChrome: the title bar (and window title) follows the part name and its modified mark.</summary>
    internal void SyncChrome()
    {
        if (!_activated) return;
        _host.SetParametricTitle(_session.DocName, _session.Dirty);
        Invalidate();
    }

    internal bool Ready => _activated;
    internal bool Dirty => _session.Dirty;
    internal bool HasLocation => _location != null;
    internal string DocName => _session.DocName;
    internal ParaCommandRegistry Commands => _commands;

    /// <summary>Hands focus back to the workspace after the title bar search closes.</summary>
    internal void ReturnFocusFromSearch()
    {
        if (!_activated) return;
        if (_start.Visible)
        {
            _start.Focus();
            return;
        }
        if (IsHandleCreated) _viewport.Focus();
    }

    internal void ShowInfoToast(string message) => AddToast("info", null, message, null, 2500);

    private void OnCommandsChanged()
    {
        SyncChrome();
        _viewport.Invalidate();
        Invalidate();
    }

    internal void SyncThemeChoice(ThemeMode mode)
    {
        if (!_activated) return;
        ParametricTheme.SyncChoice(mode);
        _viewport.ApplyTheme();
        ApplyTextBoxColors();
        _start?.Invalidate();
        Invalidate();
    }

    internal void OnAppThemeChanged()
    {
        if (!_activated) return;
        SyncThemeChoice(_host.ThemePreference);
    }

    /// <summary>platform setThemeChoice: stores the choice and keeps the app's own theme mode in step.</summary>
    private void SetThemeChoice(string choice)
    {
        Theme.SetThemeChoice(choice);
        var mode = choice == "light" ? ThemeMode.Light : choice == "dark" ? ThemeMode.Dark : ThemeMode.System;
        if (_host.ThemePreference != mode) _host.SetThemeMode(mode);
        else SyncThemeChoice(mode);
    }

    private void ApplyTextBoxColors()
    {
        _filterBox.BackColor = ParametricTheme.Color("--panel-2");
        _filterBox.ForeColor = ParametricTheme.Color("--text");
        _renameBox.BackColor = ParametricTheme.Color("--panel");
        _renameBox.ForeColor = ParametricTheme.Color("--text");
        _pm?.RefreshColors();
    }

    private static UnitSystem ParseUnits(string s) => s switch
    {
        "CGS" => UnitSystem.CGS,
        "MKS" => UnitSystem.MKS,
        "IPS" => UnitSystem.IPS,
        _ => UnitSystem.MMGS,
    };

    // ---- document lifecycle ----

    private void NewDocument(string? name = null)
    {
        ExitModes();
        var doc = Document.NewDocument(name ?? "Part1", ParseUnits(_settings.DefaultUnits));
        _location = null;
        _loading = true;
        try
        {
            _session.LoadDocument(doc);
        }
        finally
        {
            _loading = false;
        }
        _session.Selection.Clear();
        _session.FitPending = false;
        RebuildNow();
        var cam = _viewport.Camera;
        cam.StopAnimation();
        cam.SetState(cam.FitState(Vec3.Zero, 60));
        _viewport.SetView("trimetric", false, false);
        _start?.HideCard();
        SyncChrome();
        Invalidate();
    }

    private void LoadPartDocument(PartDocument doc, PartLocation? loc)
    {
        ExitModes();
        _location = loc;
        _loading = true;
        try
        {
            _session.LoadDocument(doc);
        }
        finally
        {
            _loading = false;
        }
        _session.Selection.Clear();
        _session.FitPending = true;
        var cam = _viewport.Camera;
        cam.StopAnimation();
        cam.SetState(cam.State() with { Rot = Camera.Views[ViewNames.Trimetric] });
        RebuildNow();
        _start?.HideCard();
        SyncChrome();
        Invalidate();
    }

    private void OnStoreChange(string reason)
    {
        SyncPanelExpressions();
        if (reason == "load")
        {
            _documentVersion++;
            _openRequest?.Cancel();
            _savedElsewhere = null;
            _known = null;
            ApplyModelColor();
            RefreshAll();
        }
        if (reason != "saved") _revision++;
        if (_start != null && reason != "load" && _start.Visible) _start.HideCard();
        if ((_session.Store.Doc.Color ?? "") != _shownColor) ApplyModelColor();
        if (reason == "sketch")
        {
            SyncChrome();
            return;
        }
        if (!_loading && !_closingPanel) RebuildNow();
        InvalidateTree();
        SyncChrome();
        _commands.NotifyChanged();
    }

    private void RefreshAll()
    {
        ShowLeft(_panel != null ? "pm" : "tree");
        InvalidateTree();
        SyncChrome();
        _commands.NotifyChanged();
        _viewport.RefreshStates();
    }

    private void ApplyModelColor()
    {
        _shownColor = _session.Store.Doc.Color ?? "";
        _viewport.ApplyModelColor();
    }

    // ---- rebuild and status ----

    private void RebuildNow()
    {
        BuildResult res;
        try
        {
            var preview = _panel?.Preview();
            res = _session.Rebuild(BuildLimit(), preview, IsCutPreview(preview));
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            return;
        }
        var ms = (long)Math.Floor(res.Ms + 0.5);
        _rebuildText = ms + " ms";
        _rebuildTitle = $"Rebuild took {ms} ms ({ms} ms including transfer)";
        _viewport.SyncModel();
        _panel?.OnBuild(res);
        var panel = _panel;
        if (panel != null)
        {
            if (!string.IsNullOrEmpty(_session.PreviewError)) panel.SetMessage("error", _session.PreviewError);
            else if (!string.IsNullOrEmpty(_session.PreviewWarning)) panel.SetMessage("warn", _session.PreviewWarning);
            else panel.SetMessage(null);
            _viewport.RehoverSoon();
        }
        var errors = _session.FailedStatuses();
        if (errors.Count > 0 && _panel == null)
            SetStatus($"Rebuild error in {_session.Store.Feature(errors[0].Id)?.Name ?? "a feature"}: {errors[0].Error}", true);
        _commands.NotifyChanged();
        InvalidateTree();
        Invalidate();
    }

    internal void SetStatus(string text, bool flash = false)
    {
        _statusText = text;
        _statusTimer.Stop();
        if (flash) _statusTimer.Start();
        Invalidate();
    }

    private void ClearStatus(string? text = null)
    {
        if (text != null && _statusText != text) return;
        _statusTimer.Stop();
        _statusText = DefaultStatus();
        Invalidate();
    }

    private string DefaultStatus() => _panel != null ? _panel.Title : "Ready";

    private void OnSelectionChange()
    {
        InvalidateTree();
        _commands.NotifyChanged();
        if (_panel != null) return;
        var n = _session.Selection.Items.Count;
        if (n == 1) SetStatus(Describe(_session.Selection.Items[0]));
        else if (n > 1) SetStatus($"{n} items selected");
        else SetStatus("Ready");
    }

    internal void FocusViewport()
    {
        if (_start.Visible) return;
        if (_treeFocused || _treeBarFocus || _ribbonTabFocused)
        {
            _treeFocused = false;
            _treeBarFocus = false;
            _ribbonTabFocused = false;
            Invalidate();
        }
        if (IsHandleCreated) _viewport.Focus();
    }

    // ---- layout ----

    private void ArrangeChildren()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var cmPx = (int)Math.Ceiling(RibbonHeightCss * s);
        var vx = (int)Math.Round((_leftW + 2) * s);
        var vw = Math.Max(10, w - vx);
        var vh = Math.Max(10, h - statusPx - cmPx);
        _viewport.SetBounds(vx, cmPx, vw, vh);
        _start.SetBounds(vx, cmPx, vw, vh);
        LayoutFilterBox();
        LayoutPm();
        if (_renamingId != null) PositionRenameBox();
    }

    private void LayoutFilterBox()
    {
        if (!_activated || _leftTab != "tree")
        {
            _filterBox.Visible = false;
            return;
        }
        _filterBox.Visible = true;
        var s = ChromeStyle.Scale(this);
        var innerW = _leftW - 1;
        var x = 37f;
        var w = Math.Max(20f, innerW - 54f);
        const float hCss = 18f;
        _filterBox.SetBounds(
            (int)Math.Round(x * s),
            (int)Math.Round((RibbonHeightCss + 41 + 1 + (24 - hCss) / 2) * s),
            (int)Math.Round(w * s),
            (int)Math.Round(hCss * s));
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        if (!_activated)
        {
            using var empty = new SolidBrush(ParametricTheme.Color("--viewport"));
            g.FillRectangle(empty, 0, 0, w, h);
            return;
        }
        using (var bg = new SolidBrush(ParametricTheme.Color("--viewport"))) g.FillRectangle(bg, 0, 0, w, h);
        var bodyH = h - StatusH;
        PaintRibbon(g, w);
        var cmH = RibbonHeightCss;
        var paneH = Math.Max(1f, bodyH - cmH);
        var innerW = _leftW - 1;
        var saved = g.Save();
        g.TranslateTransform(0, cmH);
        using (var panel = new SolidBrush(ParametricTheme.Color("--panel"))) g.FillRectangle(panel, 0, 0, _leftW, paneH);
        using (var pen = new Pen(ParametricTheme.Color("--border")))
        {
            g.DrawLine(pen, _leftW - 0.5f, 0, _leftW - 0.5f, paneH);
            g.DrawLine(pen, 0, TabsH - 0.5f, innerW, TabsH - 0.5f);
        }
        _tabTreeRect = new RectangleF(6, 4, 34, 28);
        _tabPmRect = new RectangleF(42, 4, 34, 28);
        PaintLeftTab(g, _tabTreeRect, "tree", ParaIcon("tree"));
        PaintLeftTab(g, _tabPmRect, "pm", ParaIcon("settings"));
        if (_leftTab == "tree") PaintTree(g, innerW, paneH);
        else if (_panel == null) PaintPm(g, innerW, paneH);
        if (_splitDrag || _hoverTag == "splitter")
        {
            using var hi = new SolidBrush(ParametricTheme.Color("--accent-border"));
            g.FillRectangle(hi, _leftW - 3, 0, 5, paneH);
        }
        g.Restore(saved);
        PaintStatus(g, w, h, bodyH);
    }

    private void PaintLeftTab(Graphics g, RectangleF r, string id, string icon)
    {
        var active = _leftTab == id;
        var hover = _hoverTag == "tab:" + id;
        if (active)
        {
            ChromeStyle.Fill(g, r, 3, ParametricTheme.Color("--accent-weak"));
            ChromeStyle.Stroke(g, r, 3, ParametricTheme.Color("--accent-border"));
        }
        else if (hover)
        {
            ChromeStyle.Fill(g, r, 3, ParametricTheme.Color("--hover"));
        }
        var color = active ? ParametricTheme.Color("--accent") : hover ? ParametricTheme.Color("--text") : ParametricTheme.Color("--text-2");
        ChromeStyle.Icon(g, icon, new RectangleF(r.X + (r.Width - 16) / 2, r.Y + (r.Height - 16) / 2, 16, 16), color);
    }

    private void PaintPm(Graphics g, float innerW, float bodyH)
    {
        const string text = "Start a command to see its properties here.";
        var th = (float)Math.Ceiling(WrapHeight(g, text, ChromeStyle.Ui(12), innerW - 24 - 22));
        var r = new RectangleF(12, TabsH + 12, innerW - 24, th + 18);
        ChromeStyle.Box(g, r, 5, ParametricTheme.Color("--accent-weak"), ParametricTheme.Color("--accent-border"));
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ParametricTheme.Color("--text"),
            new RectangleF(r.X + 11, r.Y + 9, r.Width - 22, r.Height - 18), StringAlignment.Near, wrap: true, ellipsis: false);
    }

    private static float WrapHeight(Graphics g, string text, Font font, float width)
    {
        text = Loc.T(text);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
        sf.FormatFlags = 0;
        return g.MeasureString(text, font, (int)Math.Max(1, Math.Floor(width)), sf).Height;
    }

    private void PaintStatus(Graphics g, float w, float h, float bodyH)
    {
        using (var bg = new SolidBrush(ParametricTheme.Color("--chrome"))) g.FillRectangle(bg, 0, bodyH, w, StatusH);
        using (var pen = new Pen(ParametricTheme.Color("--border")))
            g.DrawLine(pen, 0, bodyH + 0.5f, w, bodyH + 0.5f);
        var font = ChromeStyle.Ui(12);
        var cellY = bodyH + 4.5f;
        var units = _session.Store.Doc.Units.ToString();
        var uW = (float)Math.Ceiling(ChromeStyle.Measure(g, units, font).Width) + 20;
        _unitsRect = new RectangleF(w - 6 - uW, cellY, uW, 18);
        var rW = (float)Math.Ceiling(ChromeStyle.Measure(g, _rebuildText, font).Width) + 20;
        _rebuildRect = new RectangleF(_unitsRect.X - rW, cellY, rW, 18);

        ChromeStyle.Text(g, _statusText, font, ParametricTheme.Color("--text-2"),
            new RectangleF(10, bodyH + 1, Math.Max(0, _rebuildRect.X - 14), 25));
        using (var pen = new Pen(ParametricTheme.Color("--border")))
        {
            g.DrawLine(pen, _rebuildRect.X + 0.5f, cellY, _rebuildRect.X + 0.5f, cellY + 18);
            g.DrawLine(pen, _unitsRect.X + 0.5f, cellY, _unitsRect.X + 0.5f, cellY + 18);
        }
        ChromeStyle.Text(g, _rebuildText, font, ParametricTheme.Color("--text-2"),
            new RectangleF(_rebuildRect.X + 10, cellY, _rebuildRect.Width - 20, 18));
        var uHover = _hoverTag == "units";
        if (uHover) ChromeStyle.Fill(g, _unitsRect, 3, ParametricTheme.Color("--hover"));
        ChromeStyle.Text(g, units, font, ParametricTheme.Color(uHover ? "--text" : "--text-2"),
            new RectangleF(_unitsRect.X + 10, cellY, _unitsRect.Width - 10, 18));
    }

    // ---- pointer handling on the pane chrome ----

    private PointF CssPoint(Point loc)
    {
        var s = ChromeStyle.Scale(this);
        return new PointF(loc.X / s, loc.Y / s);
    }

    private float BodyHeightCss => Height / ChromeStyle.Scale(this) - StatusH;

    private bool InTreeBody(PointF p) => p.X < _leftW && p.Y >= RibbonHeightCss + TabsH && p.Y < BodyHeightCss;

    private string CoreHit(PointF p)
    {
        var cmH = RibbonHeightCss;
        if (p.Y >= BodyHeightCss) return _unitsRect.Contains(p) ? "units" : "";
        if (p.Y < cmH) return "";
        var q = new PointF(p.X, p.Y - cmH);
        if (q.Y < TabsH)
        {
            if (_tabTreeRect.Contains(q)) return "tab:tree";
            if (_tabPmRect.Contains(q)) return "tab:pm";
            return "";
        }
        if (p.X >= _leftW - 3 && p.X < _leftW + 2 && p.Y < BodyHeightCss) return "splitter";
        return "";
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = CssPoint(e.Location);
        if (_splitDrag)
        {
            _leftW = Math.Clamp(p.X, LeftMin, LeftMax);
            ArrangeChildren();
            Invalidate();
            _viewport.Invalidate();
            return;
        }
        if (_barDrag)
        {
            DragRollbackBar(p.Y - RibbonHeightCss);
            return;
        }
        var cmH = RibbonHeightCss;
        if (p.Y < cmH)
        {
            if (_hoverTag.Length > 0)
            {
                _hoverTag = "";
                Invalidate();
            }
            TreeMouseLeave();
            RibbonMouseMove(p, PointToScreen(e.Location));
            return;
        }
        if (_ribbonHover.Length > 0)
        {
            _ribbonHover = "";
            Invalidate();
        }
        var q = new PointF(p.X, p.Y - cmH);
        var tag = CoreHit(p);
        if (tag != _hoverTag)
        {
            _hoverTag = tag;
            Invalidate();
        }
        Cursor = tag.StartsWith("tab:", StringComparison.Ordinal) || tag == "units"
            ? Cursors.Hand
            : tag == "splitter" ? Cursors.SizeWE : Cursors.Default;
        if (tag == "tab:tree") Tooltips.Hover(this, new TipSpec("Design tree"), PointToScreen(e.Location));
        else if (tag == "tab:pm") Tooltips.Hover(this, new TipSpec("PropertyManager"), PointToScreen(e.Location));
        else if (tag == "units") Tooltips.Hover(this, new TipSpec("Unit system"), PointToScreen(e.Location));
        else Tooltips.Hide();
        if (InTreeBody(p)) TreeMouseMove(q, PointToScreen(e.Location));
        else TreeMouseLeave();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverTag.Length > 0)
        {
            _hoverTag = "";
            Invalidate();
        }
        Tooltips.Hide();
        TreeMouseLeave();
        RibbonMouseLeave();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        var p = CssPoint(e.Location);
        var cmH = RibbonHeightCss;
        if (p.Y < cmH)
        {
            if (_treeFocused || _treeKeyFocus || _treeBarFocus)
            {
                _treeFocused = false;
                _treeKeyFocus = false;
                _treeBarFocus = false;
            }
            _ribbonTabFocused = RibbonHitAt(p)?.Kind == "rtab";
            RibbonMouseDown(p);
            return;
        }
        _ribbonTabFocused = false;
        var q = new PointF(p.X, p.Y - cmH);
        var tag = CoreHit(p);
        if (tag == "splitter")
        {
            _splitDrag = true;
            Capture = true;
            Invalidate();
            return;
        }
        if (tag.StartsWith("tab:", StringComparison.Ordinal))
        {
            _pressedTab = tag;
            return;
        }
        if (tag == "units")
        {
            _pressedTab = "";
            OpenUnitsMenu();
            return;
        }
        if (InTreeBody(p))
            TreeMouseDown(q, (ModifierKeys & Keys.Shift) != 0, (ModifierKeys & Keys.Control) != 0);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = CssPoint(e.Location);
        if (_splitDrag)
        {
            _splitDrag = false;
            Capture = false;
            Invalidate();
            return;
        }
        if (_barDrag)
        {
            _barDrag = false;
            Capture = false;
            _session.Store.EndBatch();
            return;
        }
        if (_ribbonDown.Length > 0)
        {
            RibbonMouseUp(p);
            return;
        }
        if (e.Button == MouseButtons.Left && _pressedTab.Length > 0)
        {
            var pressed = _pressedTab;
            _pressedTab = "";
            if (CoreHit(p) == pressed) ShowLeft(pressed[4..]);
            return;
        }
        if (e.Button == MouseButtons.Right && InTreeBody(p))
            TreeContextMenu(new PointF(p.X, p.Y - RibbonHeightCss), PointToScreen(e.Location));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // MouseEventArgs carries screen coordinates; route the wheel to the ribbon when it is over it.
        var p = CssPoint(PointToClient(Cursor.Position));
        if (_activated && RibbonWheel(p, e.Delta)) return;
        base.OnMouseWheel(e);
    }

    private void ShowLeft(string tab)
    {
        if (tab == "pm" && _leftTab != "pm") CancelRenameSilently();
        _leftTab = tab;
        if (tab == "pm")
        {
            _treeFocused = false;
            _treeKeyFocus = false;
            _treeBarFocus = false;
        }
        LayoutPm();
        if (tab == "pm" && _panel != null) _pm.ShowPanel(_panel);
        UpdateFilterBox();
        if (tab == "tree") InvalidateTree();
        Invalidate();
    }

    private void UpdateFilterBox()
    {
        var show = _activated && _leftTab == "tree";
        if (_filterBox.Visible == show)
        {
            if (show) LayoutFilterBox();
            return;
        }
        _filterBox.Visible = show;
        if (show) LayoutFilterBox();
    }

    // ---- keyboard entry points (called by MainForm) ----

    internal bool HandleKey(Keys keyData)
    {
        if (!_activated) return false;
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var shift = (keyData & Keys.Shift) != 0;

        if (_start.Visible && _start.Focused && _start.HandleKey(keyData)) return true;

        if (_renameBox.Focused)
        {
            if (!ctrl && !alt)
            {
                if (code == Keys.Return) { RenameKeyEnter(); return true; }
                if (code == Keys.Escape) { FinishRename(false); return true; }
            }
            return false;
        }
        if (_filterBox.Focused)
        {
            if (ctrl && !alt && code == Keys.S)
            {
                _commands.Run("save");
                return true;
            }
            if (!ctrl && !alt && code == Keys.Down)
            {
                FilterMoveDown();
                return true;
            }
            if (!ctrl && !alt && code == Keys.Escape)
            {
                _filterBox.Clear();
                return true;
            }
            return false;
        }
        if (_pm.TextFocus)
        {
            if (ctrl && !alt && code == Keys.S)
            {
                _commands.Run("save");
                return true;
            }
            if (_pm.HandleKey(keyData)) return true;
            // A number field passes on an Esc it had nothing to take back for.
            if (code != Keys.Escape) return false;
        }
        if (code == Keys.Escape && !ctrl && !alt)
        {
            MenuPopup.CloseAllMenus();
            Tooltips.Hide();
            if (_panel != null) { ClosePanel(false); return true; }
            if (_session.Selection.Items.Count > 0) _session.Selection.Clear();
            return true;
        }
        if (_ribbonTabFocused && !ctrl && !alt && code is Keys.Left or Keys.Right or Keys.Home or Keys.End)
        {
            CycleRibbonTab(code);
            return true;
        }
        if (_treeFocused && (code is Keys.Delete or Keys.Back or Keys.Return or Keys.Space or Keys.Up or Keys.Down
            or Keys.Left or Keys.Right or Keys.F2 or Keys.Home or Keys.End
            || (code == Keys.F10 && shift && !ctrl && !alt)))
        {
            HandleTreeKey(keyData);
            return true;
        }
        if (_panel != null && !_treeFocused && !_ribbonTabFocused && _pm.HandleHostKey(keyData)) return true;
        if (_panel == null && !ctrl && !alt && code is (Keys.Delete or Keys.Back))
        {
            var feats = _session.Selection.OfKind(SelKinds.Feature).Select(x => x.Id).ToList();
            if (feats.Count > 0)
            {
                _ = DeleteFeaturesAsync(feats);
                return true;
            }
        }
        if (_panel != null && !ctrl && !alt && code == Keys.Return && !_treeFocused && !_ribbonTabFocused)
        {
            ClosePanel(true);
            return true;
        }
        var cmd = _commands.Match(keyData);
        if (cmd != null && (!cmd.ReleaseShortcut || _commands.IsEnabled(cmd.Id)))
        {
            _commands.Run(cmd.Id);
            return true;
        }
        return false;
    }

    internal bool HandleDialogKey(Keys keyData)
    {
        if (!_activated) return false;
        if (_start.Visible && _start.Focused) return _start.HandleKey(keyData);
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        if (_filterBox.Focused && !ctrl && !alt && code == Keys.Down)
        {
            FilterMoveDown();
            return true;
        }
        return false;
    }

    // ---- menus shared by the pane, the HUD and the viewport ----

    private void OpenUnitsMenu()
    {
        var items = Units.UNIT_SYSTEMS.Values.Select(u => new MenuItem
        {
            Label = u.Label,
            Radio = true,
            Checked = u.Id == _session.Store.Doc.Units,
            Action = () => SetPartUnits(u.Id),
        }).ToList();
        var s = ChromeStyle.Scale(this);
        var pt = PointToScreen(new Point((int)Math.Round(_unitsRect.X * s), (int)Math.Round(_unitsRect.Y * s)));
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host, items, new Rectangle(pt.X, pt.Y, 0, 0), theme: ParametricTheme.Ui());
    }

    private void ShowContextMenu(List<MenuItem> items, Point screenPx)
    {
        var s = ChromeStyle.Scale(_host);
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host, items, new Rectangle(screenPx.X, screenPx.Y - (int)Math.Round(2 * s), 0, 0), theme: ParametricTheme.Ui());
    }

    private static MenuItem Sep() => new() { Separator = true };

    private MenuItem CmdItem(string cid, string? labelOverride = null)
    {
        var c = _commands.Get(cid);
        return new MenuItem
        {
            Label = labelOverride ?? c?.Label ?? cid,
            Icon = c?.Icon == null ? null : MenuIcon.FromName(c.Icon),
            Shortcut = c?.Shortcut == null ? null : ParaCommandRegistry.FormatShortcut(c.Shortcut),
            Disabled = !_commands.IsEnabled(cid),
            Action = () => _commands.Run(cid),
        };
    }

    private List<MenuItem> ViewMenuItems()
    {
        var view = _viewport.Camera.ViewName() ?? "";
        MenuItem ViewItem(string cmd)
        {
            var it = CmdItem(cmd);
            var name = cmd == "normalTo" ? null : cmd[4..].ToLowerInvariant();
            if (name != null)
            {
                it.Checked = name == view;
                it.Radio = true;
            }
            return it;
        }
        return new List<MenuItem>
        {
            ViewItem("viewFront"), ViewItem("viewBack"), ViewItem("viewLeft"),
            ViewItem("viewRight"), ViewItem("viewTop"), ViewItem("viewBottom"),
            Sep(),
            ViewItem("viewIsometric"), ViewItem("viewTrimetric"), ViewItem("viewDimetric"),
            Sep(),
            ViewItem("normalTo"),
        };
    }

    private List<MenuItem> DisplayMenuItems()
    {
        return DisplayStyleOrder.Select(s =>
        {
            var it = CmdItem("style:" + s);
            it.Checked = _viewport.Renderer.DisplayStyle == s;
            it.Radio = true;
            return it;
        }).ToList();
    }

    private List<MenuItem> VisibilityMenuItems()
    {
        string[] ids = { "showPlanes", "showOrigin", "showSketches", "showRelations", "showDimensions" };
        return ids.Select(id => new MenuItem
        {
            Label = _commands.Get(id)?.Label ?? id,
            Checked = _commands.IsChecked(id),
            Action = () => _commands.Run(id),
        }).ToList();
    }

    private void OpenViewMenu()
    {
        var s = ChromeStyle.Scale(_viewport);
        var wCss = _viewport.ClientSize.Width / s;
        var x = _vpMouse?.X ?? wCss / 2;
        var y = _vpMouse?.Y ?? 60;
        var pt = _viewport.PointToScreen(new Point((int)Math.Round(x * s), (int)Math.Round(y * s)));
        ShowContextMenu(ViewMenuItems(), pt);
    }

    private void OpenVisibilityMenu()
    {
        var s = ChromeStyle.Scale(_viewport);
        var wCss = _viewport.ClientSize.Width / s;
        LayoutHud(wCss);
        var x = _hudRect.Left + _hudRect.Width / 2;
        var y = _hudRect.Bottom + 4;
        var pt = _viewport.PointToScreen(new Point((int)Math.Round(x * s), (int)Math.Round(y * s)));
        ShowContextMenu(VisibilityMenuItems(), pt);
    }

    private void CycleDisplayStyle()
    {
        var i = Array.IndexOf(DisplayStyleOrder, _viewport.Renderer.DisplayStyle);
        _commands.Run("style:" + DisplayStyleOrder[(i + 1) % DisplayStyleOrder.Length]);
    }

    private void ShowDesignTree()
    {
        ShowLeft("tree");
        _treeFocused = true;
        _treeKeyFocus = true;
        _treeBarFocus = false;
        _ribbonTabFocused = false;
        if (!_treeRows.Any(r => r.Key == _treeFocusKey)) _treeFocusKey = "part";
        Focus();
        InvalidateTree();
        Invalidate();
    }

    // ---- viewport events ----

    private void OnViewportClick(SelItem? item, bool shift, bool ctrl)
    {
        MenuPopup.CloseAllMenus();
        if (_panel != null)
        {
            if (item != null && _panel.OnPick(item, shift || ctrl))
            {
                _viewport.RefreshStates();
                return;
            }
            if (item == null) return;
        }
        if (_panel == null)
        {
            var key = item != null && (item.Kind == SelKinds.Face || item.Kind == SelKinds.Plane)
                ? item.Kind + ":" + item.Index
                : null;
            var now = Environment.TickCount64;
            if (key != null && key == _lastClickKey && now - _lastClickTick <= 500)
            {
                _lastClickKey = "";
                if (item!.Kind == SelKinds.Face)
                {
                    var f = item.Index >= 0 && item.Index < _session.Faces.Count ? _session.Faces[item.Index] : null;
                    if (f != null) EditFeature(f.Feature);
                    return;
                }
                if (item.Ref?.Kind == "feature")
                {
                    EditFeature(item.Ref.Id ?? "");
                    return;
                }
            }
            if (key != null)
            {
                _lastClickKey = key;
                _lastClickTick = now;
            }
        }
        if (item == null)
        {
            if (!shift && !ctrl) _session.Selection.Clear();
            return;
        }
        if (shift || ctrl) _session.Selection.Toggle(item);
        else _session.Selection.Set(new List<SelItem> { item });
    }

    private void OnViewportContextMenu(SelItem? item, Point screen)
    {
        var items = ContextItemsViewport("viewport");
        if (items.Count > 0) ShowContextMenu(items, screen);
    }

    private void OnFeatureMenu(string id, Point screen) => ShowContextMenu(ContextItemsFeature(id), screen);

    private void OpenReferenceMenu(SelItem item, Point screen) => ShowContextMenu(ContextItemsViewport("reference"), screen);

    private void OpenCommandMenu(string[] ids, Point screen, string label) =>
        ShowContextMenu(ids.Select(id => CmdItem(id)).ToList(), screen);

    private List<MenuItem> ContextItemsFeature(string id)
    {
        var f = _session.Store.Feature(id);
        var items = new List<MenuItem>();
        if (f == null) return items;
        var idx = _session.Store.IndexOf(id);
        var ids = TreeTargets(id);
        var used = SketchesOf(f);
        var shown = IsShown(f);
        var showable = ids.Where(x => Hideable(_session.Store.Feature(x))).ToList();
        items.Add(new MenuItem
        {
            Label = f is SketchFeature ? "Edit Sketch" : "Edit Feature",
            Icon = MenuIcon.FromName(ParaIcon(f is SketchFeature ? "sketch" : "edit")),
            Action = () => EditFeature(id),
        });
        foreach (var sk in used)
        {
            items.Add(new MenuItem
            {
                Label = used.Count == 1 ? "Edit Sketch" : $"Edit {sk.Name}",
                Icon = MenuIcon.FromName(ParaIcon("sketch")),
                Action = () => EditFeature(sk.Id),
            });
        }
        items.Add(new MenuItem { Label = "Rename", Icon = MenuIcon.FromName(ParaIcon("edit")), Shortcut = "F2", Action = () => StartRename(id) });
        items.Add(Sep());
        if (Hideable(f))
        {
            var sh = SurfaceHideItem(f);
            if (sh != null)
            {
                var hide = sh.Value;
                items.Add(new MenuItem
                {
                    Label = hide.Label,
                    Icon = hide.Icon == null ? null : MenuIcon.FromName(hide.Icon),
                    Disabled = hide.Disabled,
                    Action = hide.Run,
                });
            }
            else
            {
                items.Add(new MenuItem
                {
                    Label = shown ? "Hide" : "Show",
                    Icon = MenuIcon.FromName(ParaIcon(shown ? "eyeOff" : "eye")),
                    Action = () => ToggleHidden(showable, shown),
                });
            }
        }
        items.Add(new MenuItem
        {
            Label = f.Suppressed == true ? "Unsuppress" : "Suppress",
            Icon = MenuIcon.FromName(ParaIcon(f.Suppressed == true ? "eye" : "eyeOff")),
            Action = () => ToggleSuppress(ids, f.Suppressed != true),
        });
        items.Add(new MenuItem { Label = "Roll Back to Here", Icon = MenuIcon.FromName(ParaIcon("upToLine")), Action = () => SetRollback(idx) });
        items.Add(new MenuItem
        {
            Label = "Roll to End",
            Icon = MenuIcon.FromName(ParaIcon("downToLine")),
            Disabled = _session.Store.Doc.Rollback == null,
            Action = () => SetRollback(null),
        });
        if (f.Type is FeatureType.sketch or FeatureType.plane)
        {
            items.Add(new MenuItem
            {
                Label = "Normal To",
                Icon = MenuIcon.FromName(ParaIcon("normalTo")),
                Action = () =>
                {
                    var fr = f is SketchFeature sk ? FrameOfSketch(sk) : FrameOfPlane(PlaneRef.OfFeature(id));
                    if (fr != null) _viewport.NormalTo(fr.Value);
                },
            });
        }
        items.Add(Sep());
        items.Add(new MenuItem
        {
            Label = "Delete",
            Icon = MenuIcon.FromName(ParaIcon("trash")),
            Shortcut = "Delete",
            Action = () => { _ = DeleteFeaturesAsync(ids); },
        });
        return items;
    }

    private List<MenuItem> ContextItemsViewport(string target = "viewport")
    {
        var sel = _session.Selection.Items.Count > 0 ? _session.Selection.Items[0] : null;
        var items = new List<MenuItem>();
        if (sel != null)
        {
            var plane = SelectedPlaneRef();
            if (plane != null)
            {
                items.Add(CmdItem("sketch", "Sketch on This"));
                items.Add(CmdItem("normalTo"));
                items.Add(CmdItem("plane", "Offset Plane"));
                items.Add(Sep());
            }
            if (sel.Kind == SelKinds.Face)
            {
                Feature? owner = null;
                if (sel.Index >= 0 && sel.Index < _session.Faces.Count)
                    owner = _session.Store.Feature(_session.Faces[sel.Index].Feature);
                if (owner != null)
                {
                    items.Add(new MenuItem
                    {
                        Label = $"Edit {owner.Name}",
                        Icon = MenuIcon.FromName(ParaIcon("edit")),
                        Action = () => EditFeature(owner.Id),
                    });
                    foreach (var sk in SketchesOf(owner))
                    {
                        items.Add(new MenuItem
                        {
                            Label = $"Edit {sk.Name}",
                            Icon = MenuIcon.FromName(ParaIcon("sketch")),
                            Action = () => EditFeature(sk.Id),
                        });
                    }
                }
                items.Add(CmdItem("fillet"));
                items.Add(CmdItem("chamfer"));
                items.Add(CmdItem("shell"));
                items.Add(CmdItem("measure"));
                items.Add(Sep());
            }
            if (sel.Kind == SelKinds.Edge)
            {
                items.Add(CmdItem("fillet"));
                items.Add(CmdItem("chamfer"));
                items.Add(CmdItem("measure"));
                items.Add(Sep());
            }
        }
        items.Add(CmdItem("zoomFit"));
        items.Add(new MenuItem
        {
            Label = "View Orientation",
            Icon = MenuIcon.FromName(ParaIcon("viewOrientation")),
            Submenu = ViewMenuItems(),
        });
        items.Add(new MenuItem
        {
            Label = "Display Style",
            Icon = MenuIcon.FromName(ParaIcon("shadedEdges")),
            Submenu = DisplayMenuItems(),
        });
        if (target == "reference")
        {
            items.Insert(0, new MenuItem
            {
                Label = "Show/Hide Planes",
                Icon = MenuIcon.FromName(ParaIcon("plane")),
                Action = () => _commands.Run("showPlanes"),
            });
            items.Insert(1, Sep());
        }
        return items;
    }

    // ---- file operations (fileops.ts) ----

    /// <summary>Asks to save unsaved changes before `action`; false keeps the current part as it is.</summary>
    private async Task<bool> ConfirmDiscardAsync(string action)
    {
        if (!_session.Dirty) return true;
        var docVersion = _documentVersion;
        var v = ParaDialog.Show(_host, "Save changes?",
            $"\"{_session.DocName}\" has unsaved changes. Save them before you {action}?",
            new ParaDialogButton { Label = "Cancel", Value = "cancel", Left = true },
            new ParaDialogButton { Label = "Don't save", Value = "discard" },
            new ParaDialogButton { Label = "Save", Value = "save", Primary = true });
        if (docVersion != _documentVersion) return false;
        if (v == "save")
        {
            if (!await SaveAsync() || docVersion != _documentVersion) return false;
            if (_session.Dirty)
            {
                AddToast("warning", null, "More changes were made while saving. They are still open and unsaved.");
                return false;
            }
            return true;
        }
        return v == "discard" && docVersion == _documentVersion;
    }

    /// <summary>nextUntitled: Part2, Part3... skipping names already used by open, local and recent parts.</summary>
    private string NextUntitled(string current, string prefix = "Part")
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current };
        foreach (var r in Files.RecentParts()) taken.Add(r.Name);
        foreach (var localName in Files.LocalPartNames()) taken.Add(localName);
        var n = _untitledCounts.TryGetValue(prefix, out var c) ? c : (prefix == "Assembly" ? 0 : 1);
        string name;
        do
        {
            n++;
            name = prefix + n;
        } while (taken.Contains(name));
        _untitledCounts[prefix] = n;
        return name;
    }

    private async Task NewPartAsync()
    {
        if (!await ConfirmDiscardAsync("start a new part")) return;
        NewDocument(NextUntitled(_session.DocName));
    }

    private PartDocument? ParsePart(string text)
    {
        try
        {
            return AssemblyModel.ParseAnyDocument(text);
        }
        catch (Exception e)
        {
            AddToast("error", "Could not open the part", e.Message);
            return null;
        }
    }

    private CancellationToken BeginOpen()
    {
        _openRequest?.Cancel();
        _openRequest = new CancellationTokenSource();
        return _openRequest.Token;
    }

    /// <summary>open: lists the parts (cloud and browser) in the Open dialog and opens the chosen one.</summary>
    private async Task OpenAsync()
    {
        var signal = BeginOpen();
        var cloudError = "";
        var listTask = Files.ListParts(e => cloudError = Puter.StorageError(e));
        List<FileEntry> entries;
        ParaToast? slowToast = null;
        if (await Task.WhenAny(listTask, Task.Delay(400)) != listTask)
        {
            slowToast = AddToast("info", null, "Loading your parts...", null, 0);
            try
            {
                entries = await listTask;
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                entries = new List<FileEntry>();
            }
            RemoveToast(slowToast);
        }
        else
        {
            try
            {
                entries = await listTask;
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                entries = new List<FileEntry>();
            }
        }
        if (signal.IsCancellationRequested) return;
        var result = ParametricOpenDialog.Show(_host, entries, ex => AddToast("error", "Could not delete the part", Puter.StorageError(ex)), cloudError);
        if (signal.IsCancellationRequested || result == null) return;
        var (action, entry) = result.Value;
        if (action == "open" && entry != null)
        {
            await OpenLocationAsync(entry.Location, entry.Name, entry.Size, signal);
        }
        else if (action == "shared-readonly" && entry != null)
        {
            await OpenReadOnlyCopyAsync(entry, signal);
        }
        else if (action == "device")
        {
            await OpenFromDeviceAsync(signal);
        }
        else if (action == "browse")
        {
            PickedCloudFile? r = null;
            try
            {
                r = await Files.PickCloudFile();
            }
            catch (Exception e)
            {
                AddToast("error", null, Puter.StorageError(e));
            }
            if (r != null && !signal.IsCancellationRequested)
                await OpenBlobAsync(r.Data, r.FileName, r.Location, signal, r.Version);
        }
    }

    /// <summary>View-only shares open detached: saving makes a copy in the user's own Parts.</summary>
    private async Task OpenReadOnlyCopyAsync(FileEntry e, CancellationToken signal)
    {
        if (e.Size is double sz && TooLarge(sz, "x" + Files.EXT)) return;
        string text;
        try
        {
            text = await Files.LoadText(e.Location);
        }
        catch (Exception ex)
        {
            AddToast("error", "Could not open the part", Puter.StorageError(ex));
            return;
        }
        if (signal.IsCancellationRequested || !await OpenPartTextAsync(text, null, e.Name, null, signal)) return;
        AddToast("info", null, $"\"{e.Name}\" is shared with you as view only. Saving keeps your own copy.", null, 6000);
    }

    private static bool CanOpen(string name)
    {
        var low = name.ToLowerInvariant();
        return low.EndsWith(Files.EXT, StringComparison.Ordinal) || low.EndsWith(".json", StringComparison.Ordinal)
            || Files.IsStepFile(name) || Files.IsIgesFile(name) || Files.IsSolidWorksFile(name);
    }

    private async Task OpenFromDeviceAsync(CancellationToken? signal = null)
    {
        var openSignal = signal ?? BeginOpen();
        using var dlg = new OpenFileDialog
        {
            Filter = "Parts and models|*.parametric;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_host) != DialogResult.OK) return;
        var path = dlg.FileName;
        var name = Path.GetFileName(path);
        if (!CanOpen(name))
        {
            AddToast("error", null,
                $"{name} is not a file Parametric opens. Choose a part ({Files.EXT}), a STEP file (.step, .stp), an IGES file (.igs, .iges) or a SolidWorks part (.sldprt).",
                null, 8000);
            return;
        }
        if (openSignal.IsCancellationRequested) return;
        double size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (Exception)
        {
            size = 0;
        }
        if (TooLarge(size, name)) return;
        try
        {
            if (Files.IsSolidWorksFile(name))
            {
                var data = await File.ReadAllBytesAsync(path);
                if (!openSignal.IsCancellationRequested) await OpenSolidWorksAsync(data, name, openSignal);
                return;
            }
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
            if (openSignal.IsCancellationRequested) return;
            if (Files.IsStepFile(name))
            {
                await OpenStepAsync(text, name, openSignal);
                return;
            }
            if (Files.IsIgesFile(name))
            {
                var step = await ConvertIgesAsync(text, name);
                if (step != null && !openSignal.IsCancellationRequested) await OpenStepAsync(step, name, openSignal);
                return;
            }
            if (await OpenPartTextAsync(text, null, Path.GetFileNameWithoutExtension(name), null, openSignal))
            {
                _session.Store.Dirty = true;
                SyncChrome();
            }
        }
        catch (Exception e)
        {
            AddToast("error", "Could not open the file", e.Message);
        }
    }

    private async Task OpenLocationAsync(PartLocation loc, string? name, double? size = null, CancellationToken signal = default)
    {
        if (size is double sz && TooLarge(sz, "x" + Files.EXT)) return;
        var loadTask = Files.LoadPart(loc);
        ParaToast? reading = null;
        if (await Task.WhenAny(loadTask, Task.Delay(600)) != loadTask)
        {
            reading = AddToast("info", null, $"Opening \"{name ?? "the part"}\"...", null, 0);
        }
        LoadResult read;
        try
        {
            read = await loadTask;
        }
        catch (Exception e)
        {
            var missing = Puter.IsMissing(e);
            if (missing) Files.ForgetRecent(loc);
            if (missing && loc.Type == "local")
            {
                try
                {
                    await Files.DeletePart(loc);
                }
                catch (Exception)
                {
                }
            }
            var signInFirst = loc.Type == "cloud" && !Puter.CloudAvailable() && Puter.Sdk() != null;
            List<(string Label, Action Run, bool Primary)>? actions = signInFirst
                ? new List<(string, Action, bool)> { ("Sign in", () => { _ = SignInThenOpenAsync(loc, name); }, true) }
                : null;
            AddToast("error", "Could not open the part",
                missing
                    ? $"\"{name ?? "The part"}\" no longer exists. It may have been moved or deleted."
                    : Puter.StorageError(e),
                actions, signInFirst ? 9000 : null);
            return;
        }
        finally
        {
            if (reading != null) RemoveToast(reading);
        }
        if (!signal.IsCancellationRequested) await OpenPartTextAsync(read.Text, loc, name, read.Version, signal);
    }

    private async Task SignInThenOpenAsync(PartLocation loc, string? name)
    {
        if (await DoSignInAsync()) await OpenLocationAsync(loc, name);
    }

    private async Task<bool> OpenPartTextAsync(string text, PartLocation? loc, string? name, FileVersion? version, CancellationToken signal = default)
    {
        var doc = ParsePart(text);
        if (doc == null) return false;
        if (signal.IsCancellationRequested || !await ConfirmDiscardAsync("open another part") || signal.IsCancellationRequested) return false;
        OpenDoc(doc, loc, name, version);
        return true;
    }

    private void OpenDoc(PartDocument doc, PartLocation? loc, string? name, FileVersion? version)
    {
        var fileName = loc != null ? Files.PartFileName(loc) : "";
        if (fileName.Length > 0) doc.Name = fileName;
        else if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(doc.Name)) doc.Name = name;
        LoadPartDocument(doc, loc);
        if (loc != null)
        {
            SetLocation(loc, version);
            Files.RememberRecent(loc, doc.Name);
        }
    }

    private void OpenExample(Example ex) => LoadPartDocument(ex.Make(), null);

    private async Task<bool> OpenBlobAsync(byte[] data, string fileName, PartLocation? loc, CancellationToken signal, FileVersion? version = null)
    {
        if (signal.IsCancellationRequested || TooLarge(data.Length, fileName)) return false;
        if (Files.IsSolidWorksFile(fileName))
        {
            await OpenSolidWorksAsync(data, fileName, signal);
            return false;
        }
        var text = Encoding.UTF8.GetString(data);
        if (signal.IsCancellationRequested) return false;
        if (Files.IsStepFile(fileName))
        {
            await OpenStepAsync(text, fileName, signal);
            return false;
        }
        if (Files.IsIgesFile(fileName))
        {
            var step = await ConvertIgesAsync(text, fileName);
            if (step != null && !signal.IsCancellationRequested) await OpenStepAsync(step, fileName, signal);
            return false;
        }
        return await OpenPartTextAsync(text, loc, Path.GetFileNameWithoutExtension(fileName), version, signal);
    }

    private async Task OpenSolidWorksAsync(byte[] data, string fileName, CancellationToken signal)
    {
        var step = await ConvertSolidWorksAsync(data, fileName);
        if (step != null && !signal.IsCancellationRequested) await OpenStepAsync(step, fileName, signal);
    }

    private async Task OpenStepAsync(string step, string fileName, CancellationToken signal)
    {
        var solidWorks = Files.IsSolidWorksFile(fileName);
        var iges = Files.IsIgesFile(fileName);
        if (string.IsNullOrWhiteSpace(step))
        {
            AddToast("error", "Could not open the file", $"{fileName} is empty.");
            return;
        }
        string? err;
        try
        {
            err = await Task.Run(() => ModelBuilder.CheckStep(step));
        }
        catch (Exception e)
        {
            err = e.Message;
        }
        if (signal.IsCancellationRequested) return;
        if (err != null)
        {
            AddToast("error",
                solidWorks ? "Could not open the SolidWorks part" : iges ? "Could not open the IGES file" : "Could not open the STEP file",
                err);
            return;
        }
        if (!await ConfirmDiscardAsync("open another part") || signal.IsCancellationRequested) return;
        var baseName = Files.SafeName(Path.GetFileNameWithoutExtension(fileName));
        var doc = Document.NewDocument(baseName.Length > 0 ? baseName : "Part1", ParseUnits(_settings.DefaultUnits));
        var blobId = NewBlobId(doc);
        doc.Blobs[blobId] = step;
        doc.Features.Add(new ImportFeature
        {
            Id = Document.AllocateId(doc),
            Name = Features.DefaultName(doc, FeatureType.import),
            Format = "step",
            Blob = blobId,
            FileName = fileName,
        });
        LoadPartDocument(doc, null);
        _session.Store.Dirty = true;
        SyncChrome();
        AddToast("success", null,
            solidWorks
                ? $"Opened {fileName}. SolidWorks feature history is not included: the part is one solid body to build on."
                : $"Opened {fileName} as a new part.",
            null, solidWorks ? 7000 : null);
    }

    private async Task<string?> ConvertSolidWorksAsync(byte[] data, string fileName)
    {
        if (TooLarge(data.Length, fileName)) return null;
        var done = AddToast("info", null, $"Reading {fileName}...", null, 0);
        try
        {
            var r = await Task.Run(() => Sldprt.SolidWorksToStep(data, fileName));
            if (r.Skipped > 0)
                AddToast("warning", null, $"{r.Skipped} {(r.Skipped == 1 ? "face" : "faces")} of {fileName} could not be converted, so the body may not be a closed solid.", null, 9000);
            return r.Step;
        }
        catch (Exception e)
        {
            AddToast("error", "Could not open the SolidWorks file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private async Task<string?> ConvertIgesAsync(string text, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            AddToast("error", "Could not read the IGES file", $"{fileName} is empty.");
            return null;
        }
        var done = AddToast("info", null, $"Reading {fileName}...", null, 0);
        try
        {
            var r = await Task.Run(() => Iges.Import(text, Path.GetFileNameWithoutExtension(fileName)));
            var warning = IgesWarning(r, fileName);
            if (warning != null) AddToast("warning", null, warning, null, 9000);
            return r.Step;
        }
        catch (Exception e)
        {
            AddToast("error", "Could not read the IGES file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private static string? IgesWarning(IgesImport r, string fileName)
    {
        var notes = new List<string>();
        if (r.Skipped > 0) notes.Add($"{r.Skipped} {(r.Skipped == 1 ? "surface" : "surfaces")} of {fileName} could not be read.");
        if (r.Sheets > 0)
            notes.Add(r.Solids > 0
                ? $"Some surfaces of {fileName} do not close into a solid, so they are imported as surfaces."
                : $"The surfaces of {fileName} do not close into a solid, so they are imported as surfaces.");
        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private bool TooLarge(double size, string fileName)
    {
        var step = Files.IsStepFile(fileName);
        var iges = Files.IsIgesFile(fileName);
        var sw = Files.IsSolidWorksFile(fileName);
        var limit = step || iges ? 60_000_000 : 200_000_000;
        if (size <= limit) return false;
        AddToast("error", null,
            step ? "This STEP file is too large to import (60 MB limit)."
            : iges ? "This IGES file is too large to import (60 MB limit)."
            : sw ? "This SolidWorks file is too large to open (200 MB limit)."
            : "This file is too large to open as a part (200 MB limit).");
        return true;
    }

    private static string NewBlobId(PartDocument doc)
    {
        var buf = new byte[16];
        while (true)
        {
            RandomNumberGenerator.Fill(buf);
            var id = "b" + Convert.ToHexString(buf).ToLowerInvariant();
            if (!doc.Blobs.ContainsKey(id)) return id;
        }
    }

    private void SetLocation(PartLocation loc, FileVersion? version)
    {
        _location = loc;
        _known = loc.Type == "cloud" && version != null ? (loc.Path, version) : null;
    }

    private void MarkSaved(int revision)
    {
        if (revision == _revision) _session.Store.Dirty = false;
        _session.Store.Emit("saved");
    }

    private async Task<string?> SavedSinceAsync(PartLocation loc)
    {
        if (_savedElsewhere != null && Files.SameLocation(loc, _savedElsewhere)) return "tab";
        if (loc.Type != "cloud" || _known == null || _known.Value.Path != loc.Path) return null;
        var now = await Files.CloudVersion(loc.Path);
        return now.Checked && now.Value != null && Files.VersionChanged(now.Value, _known.Value.Version) ? "elsewhere" : null;
    }

    internal async Task<bool> SaveAsync()
    {
        var docVersion = _documentVersion;
        if (_queuedSave is { } q && q.Version == docVersion) return await q.Task;
        var task = SaveCoreAsync(docVersion);
        _queuedSave = (docVersion, task);
        try
        {
            return await task;
        }
        finally
        {
            if (_queuedSave is { } cur && cur.Version == docVersion && ReferenceEquals(cur.Task, task)) _queuedSave = null;
        }
    }

    private async Task<bool> SaveCoreAsync(int docVersion)
    {
        if (docVersion != _documentVersion) return false;
        var loc = _location;
        var isNew = loc == null;
        if (loc == null) loc = await Files.NewLocation(_session.DocName);
        if (docVersion != _documentVersion) return false;
        string? conflict = isNew ? null : await SavedSinceAsync(loc);
        if (docVersion != _documentVersion) return false;
        if (conflict != null)
        {
            var choice = ParaDialog.Show(_host, "Replace the saved part?",
                $"\"{_session.DocName}\" was saved {(conflict == "tab" ? "in another tab" : "elsewhere (on another device, or by someone it is shared with)")} after you opened it here. Replace that version with yours, or keep both by saving yours as a copy?",
                new ParaDialogButton { Label = "Cancel", Value = "cancel", Left = true },
                new ParaDialogButton { Label = "Save as a copy", Value = "copy" },
                new ParaDialogButton { Label = "Replace", Value = "replace", Danger = true });
            if (docVersion != _documentVersion || (choice != "replace" && choice != "copy")) return false;
            if (choice == "copy")
            {
                loc = await Files.NewLocation(_session.DocName);
                isNew = true;
                if (docVersion != _documentVersion) return false;
            }
        }
        var doc = _session.Store.Doc;
        var text = Document.SerializeDocument(doc);
        var revision = _revision;
        try
        {
            var saved = await Files.SavePart(loc, doc.Name, text, isNew);
            if (docVersion != _documentVersion) return true;
            SetLocation(saved.Location, saved.Version);
            if (_savedElsewhere != null && Files.SameLocation(loc, _savedElsewhere)) _savedElsewhere = null;
            var fileName = isNew ? Files.PartFileName(saved.Location) : "";
            var unchanged = revision == _revision;
            if (fileName.Length > 0 && fileName != _session.Store.Doc.Name)
                _session.Store.Change("Rename part", d => d.Name = fileName);
            MarkSaved(unchanged ? _revision : revision);
            AddToast("success", null, $"Saved to {Files.LocationLabel(_location)}", null, 2500);
            if (saved.Location.Type == "local" && !Puter.CloudAvailable()) MaybeNudgeSignIn();
            return true;
        }
        catch (Exception e)
        {
            var actions = new List<(string Label, Action Run, bool Primary)>
            {
                ("Download a copy", () => { _ = ExportAsAsync("part"); }, false),
            };
            if (Puter.IsPermissionError(e) || (_location?.Type == "cloud" && !Puter.CloudAvailable()))
                actions.Insert(0, ("Save As...", () => { _ = SaveAsAsync(); }, false));
            else if (Puter.IsNetworkError(e))
                actions.Insert(0, ("Save in this browser", () => { _ = SaveInBrowserAsync(); }, false));
            AddToast("error", "Could not save", Puter.StorageError(e), actions, 15000);
            return false;
        }
    }

    private async Task SaveInBrowserAsync()
    {
        var docVersion = _documentVersion;
        var doc = _session.Store.Doc;
        var revision = _revision;
        try
        {
            var saved = await Files.SavePart(Files.NewLocalLocation(), doc.Name, Document.SerializeDocument(doc), true);
            if (docVersion != _documentVersion) return;
            SetLocation(saved.Location, null);
            MarkSaved(revision);
            AddToast("success", null,
                $"Saved in this browser. Once you are online again, Save As puts \"{doc.Name}\" back in your Puter cloud.", null, 9000);
        }
        catch (Exception e)
        {
            AddToast("error", "Could not save", Puter.StorageError(e),
                new List<(string Label, Action Run, bool Primary)> { ("Download a copy", () => { _ = ExportAsAsync("part"); }, false) },
                15000);
        }
    }

    private static string SerializeNamed(PartDocument doc, string name)
    {
        var used = Document.WithUsedBlobs(doc);
        var node = JsonSerializer.SerializeToNode(used, used.GetType(), ParametricJson.Options)!.AsObject();
        node["name"] = name;
        return node.ToJsonString(ParametricJson.Options);
    }

    internal async Task SaveAsAsync()
    {
        var docVersion = _documentVersion;
        var name = ParaDialog.Prompt(_host, "Save As", "Part name", _session.Store.Doc.Name,
            v => string.IsNullOrWhiteSpace(v) ? "Enter a name" : null);
        if (name == null || docVersion != _documentVersion) return;
        var clean = Files.SafeName(name);
        try
        {
            var loc = await Files.NewLocation(clean);
            if (docVersion != _documentVersion) return;
            var revision = _revision;
            var saved = await Files.SavePart(loc, clean, SerializeNamed(_session.Store.Doc, clean), true);
            if (docVersion != _documentVersion) return;
            var unchanged = revision == _revision;
            var newName = Files.PartFileName(saved.Location);
            if (string.IsNullOrEmpty(newName)) newName = clean;
            if (_session.Store.Doc.Name != newName)
                _session.Store.Change("Rename part", d => d.Name = newName);
            SetLocation(saved.Location, saved.Version);
            MarkSaved(unchanged ? _revision : revision);
            AddToast("success", null, $"Saved to {Files.LocationLabel(saved.Location)}", null, 2500);
            if (saved.Location.Type == "local" && !Puter.CloudAvailable()) MaybeNudgeSignIn();
        }
        catch (Exception e)
        {
            AddToast("error", "Could not save", Puter.StorageError(e),
                new List<(string Label, Action Run, bool Primary)> { ("Download a copy", () => { _ = ExportAsAsync("part"); }, false) },
                15000);
        }
    }

    internal async Task RenameAsync(string? given = null)
    {
        var docVersion = _documentVersion;
        var name = given ?? ParaDialog.Prompt(_host, "Rename part", "Part name", _session.Store.Doc.Name,
            v => string.IsNullOrWhiteSpace(v) ? "Enter a name" : null);
        if (name == null || docVersion != _documentVersion) return;
        var clean = Files.SafeName(name);
        var loc = _location;
        if (loc != null && loc.Type == "cloud" && loc.Path.Split('/').Last() != clean + Files.EXT)
        {
            try
            {
                var result = await Files.RenameCloudPart(loc, clean);
                Files.ForgetRecent(loc);
                Files.RememberRecent(result.Location, clean);
                if (docVersion != _documentVersion) return;
                var known = _known != null && _known.Value.Path == loc.Path ? _known.Value.Version : (FileVersion?)null;
                SetLocation(result.Location, result.Version ?? known);
            }
            catch (Exception e)
            {
                if (docVersion == _documentVersion)
                {
                    var code = (e as PuterError)?.Code ?? (e as PuterError)?.Error?.Code;
                    var taken = code == "conflict" || code == "item_with_same_name_exists";
                    AddToast("error", "Could not rename the part",
                        taken
                            ? $"A file named \"{clean}{Files.EXT}\" already exists in this folder. Choose another name."
                            : Puter.StorageError(e));
                }
                return;
            }
        }
        if (_session.Store.Doc.Name != clean)
            _session.Store.Change("Rename part", d => d.Name = clean);
    }

    internal Task ExportAsAsync(string format)
    {
        if (format != "part") return Task.CompletedTask;
        var name = Files.SafeName(_session.Store.Doc.Name);
        using var dlg = new SaveFileDialog
        {
            FileName = name + Files.EXT,
            Filter = "Parametric part (*.parametric)|*.parametric|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_host) != DialogResult.OK) return Task.CompletedTask;
        try
        {
            File.WriteAllText(dlg.FileName, Document.SerializeDocument(_session.Store.Doc), new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
        return Task.CompletedTask;
    }

    private async Task<bool> DoSignInAsync()
    {
        try
        {
            var ok = await Puter.SignIn();
            if (ok) await OnSignedInAsync();
            return ok;
        }
        catch (Exception e)
        {
            AddToast("error", "Sign-in failed", e.Message);
            return false;
        }
    }

    private Task OnSignedInAsync()
    {
        var local = _location?.Type == "local";
        AddToast("success", null,
            local
                ? $"Signed in. New parts will be saved to your Puter cloud. \"{_session.DocName}\" stays in this browser until you save it to the cloud with Save As."
                : "Signed in. Your parts will now be saved to your Puter cloud.",
            local
                ? new List<(string Label, Action Run, bool Primary)> { ("Save As...", () => { _commands.Run("saveAs"); }, false) }
                : null,
            local ? 9000 : null);
        return Task.CompletedTask;
    }

    private void MaybeNudgeSignIn()
    {
        if (_nudged || Puter.Sdk() == null) return;
        _nudged = true;
        AddToast("info", null,
            "Saved in this browser only. Sign in to Puter to keep your parts in the cloud and open them anywhere.",
            new List<(string Label, Action Run, bool Primary)> { ("Sign in", () => { _ = NudgeSignInAsync(); }, true) },
            9000);
    }

    private async Task NudgeSignInAsync()
    {
        try
        {
            await Puter.SignIn();
        }
        catch (Exception e)
        {
            AddToast("error", null, e.Message);
        }
    }

    private void SetPartUnits(UnitSystem units)
    {
        if (units == _session.Store.Doc.Units) return;
        var unlinked = new List<string>();
        _session.Store.Change("Units", d => unlinked = Document.ChangeUnits(d, units));
        UnitsChanged(unlinked);
    }
}
