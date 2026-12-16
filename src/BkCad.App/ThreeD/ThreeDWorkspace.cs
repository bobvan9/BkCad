// The 3D workspace: the WinForms port of the part-modeling window
// (app.ts / shell.ts / fileops.ts): PropertyManager pane,
// viewport HUD, toasts, status bar and file operations.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Formats.Sldprt;
using BkCad.ThreeD.Formats.Stl;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;
using BkCad.ThreeD.Render;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace : Control
{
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
    private readonly ThreeDSession _session = new();
    private readonly ThreeDViewport _viewport;
    private readonly StartCardControl _start;
    private Settings _settings = AppSettings.Default;
    private bool _activated;
    private bool _loading;
    private PartLocation? _location;
    private int _revision;
    private int _documentVersion;
    private CancellationTokenSource? _openRequest;
    private (int Version, Task<bool> Task)? _queuedSave;
    private string _shownColor = "";
    private float _leftW = 280f;
    private string _hoverTag = "";
    private bool _splitDrag;
    private string _statusText = "Ready";
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 5000 };
    private string _rebuildText = "";
    private string _rebuildLast = "";
    private string _rebuildTitle = "";
    private int _rebuildRequest;
    private bool _rebuildBusy;
    private bool _fineMesh;
    private bool _fineBlocked;
    private bool _coarseFirst;
    private readonly System.Windows.Forms.Timer _coarseWait = new() { Interval = 16 };
    private double _meshQuality = double.NaN;
    private RectangleF _unitsRect, _rebuildRect;

    public ThreeDWorkspace(MainForm host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
        BackColor = ThreeDTheme.Color("--viewport");

        _viewport = new ThreeDViewport(_session)
        {
            PaintOverlay = PaintViewportOverlay,
            OverlayDown = OverlayDownHandler,
            OverlayMove = OverlayMoveHandler,
            OverlayUp = OverlayUpHandler,
            OverlayLeave = OverlayLeaveHandler,
        };
        _viewport.Clicked += (item, ev) => OnViewportClick(item, ev.Shift, ev.Ctrl);
        _viewport.ContextRequested += (item, screen, _) => OnViewportContextMenu(item, screen);
        _viewport.ContextChanged += OnSelectionChange;
        _viewport.CameraMoved += CheckAdaptiveMesh;
        _viewport.GotFocus += (_, _) =>
        {
            if (_ribbonTabFocused)
            {
                _ribbonTabFocused = false;
                Invalidate();
            }
        };

        _start = new StartCardControl(this) { Visible = false };
        Controls.Add(_viewport);
        Controls.Add(_start);

        WirePanelHooks();
        WireAssemblyHooks();
        _session.Store.On(OnStoreChange);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _statusText = DefaultStatus();
            Invalidate();
        };
        // A timer, not BeginInvoke: posted callbacks run before the pending paint,
        // and the whole point of the coarse pass is that it gets drawn first.
        _coarseWait.Tick += (_, _) =>
        {
            _coarseWait.Stop();
            RebuildNow();
        };
        _toastTimer.Tick += (_, _) => TickToasts();
        Resize += (_, _) => ArrangeChildren();
    }

    /// <summary>First entry into parametric mode: desktop seams, settings, commands and the start screen.</summary>
    internal void Activate()
    {
        if (_activated) { SyncChrome(); return; }
        ThreeDDesktop.Install();
        LoadSettings();
        RegisterCommands();
        _commands.Changed += OnCommandsChanged;
        Loc.Changed += OnLanguageChanged;
        _activated = true;
        ThreeDTheme.SyncChoice(_host.ThemePreference);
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
            var text = Files.LocalStorage?.GetItem("3d:settings") ?? Files.LocalStorage?.GetItem("threed:settings");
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
            Files.StoreLocally("3d:settings", JsonSerializer.Serialize(_settings, CamelJson));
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
        if (_settings.Quality != quality)
        {
            ResetMeshDetail();
            RebuildNow();
        }
        _start.Invalidate();
        Invalidate();
    }

    /// <summary>syncChrome: the title bar (and window title) follows the part name and its modified mark.</summary>
    internal void SyncChrome()
    {
        if (!_activated) return;
        _host.SetThreeDTitle(_session.DocName, _session.Dirty);
        Invalidate();
    }

    internal bool Ready => _activated;
    internal bool Dirty => _session.Dirty;
    internal bool HasLocation => _location != null;
    internal string DocName => _session.DocName;
    internal ThreeDCommandRegistry Commands => _commands;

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

    private void OnLanguageChanged()
    {
        if (!_activated) return;
        _commands.Changed -= OnCommandsChanged;
        RegisterCommands();
        _commands.Changed += OnCommandsChanged;
        _viewport.AccessibleName = Loc.T("3D view");
        _start.AccessibleName = Loc.T("Start");
        if (_tree != null) _tree.AccessibleName = Loc.T("Assembly Nodes");
        ApplyTextBoxColors();
        var n = _session.Selection.Items.Count;
        _statusText = _panel != null ? _panel.Title
            : n == 1 ? Describe(_session.Selection.Items[0])
            : n > 1 ? Loc.F("{0} items selected", n)
            : "Ready";
        _hoverTag = "";
        if (_panel != null) RefreshPanel();
        _pm?.Relayout();
        _start.Invalidate();
        _tree?.Invalidate();
        _viewport.Invalidate();
        SyncChrome();
        Invalidate();
    }

    internal void SyncThemeChoice(ThemeMode mode)
    {
        if (!_activated) return;
        ThreeDTheme.SyncChoice(mode);
        _viewport.ApplyTheme();
        ApplyTextBoxColors();
        _start?.Invalidate();
        _tree?.Invalidate();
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
        ResetAssemblyState(null);
        _returnAssembly = null;
        if (_ribbonTab == "assembly") SetRibbonTab("evaluate");
        _location = null;
        ResetMeshDetail();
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
        LayoutTree();
        SyncChrome();
        Invalidate();
    }

    private void LoadPartDocument(PartDocument doc, PartLocation? loc, AssemblyModel? assembly = null)
    {
        ExitModes();
        ResetAssemblyState(assembly);
        _returnAssembly = null;
        _location = loc;
        ResetMeshDetail();
        // Worth a second build only for an imported body, where tessellation is the
        // cost; a feature tree spends its time in booleans, which no quality level
        // can defer.
        _coarseFirst = _settings.Quality > 0 && doc.Features.Any(f => f is ImportFeature);
        _loading = true;
        try
        {
            _session.LoadDocument(doc);
        }
        finally
        {
            _loading = false;
        }
        _session.Assembly = assembly;
        _session.AssemblyVisible = assembly == null ? null : VisibleLeaf;
        _session.Selection.Clear();
        _session.FitPending = true;
        var cam = _viewport.Camera;
        cam.StopAnimation();
        cam.SetState(cam.State() with { Rot = Camera.Views[ViewNames.Trimetric] });
        RebuildNow();
        _start?.HideCard();
        if (assembly != null) SetRibbonTab("assembly");
        else if (_ribbonTab == "assembly") SetRibbonTab("evaluate");
        LayoutTree();
        SyncChrome();
        Invalidate();
    }

    private void OnStoreChange(string reason)
    {
        if (reason == "load")
        {
            _documentVersion++;
            _openRequest?.Cancel();
            ApplyModelColor();
            RefreshAll();
        }
        if (reason != "saved") _revision++;
        if (_start != null && reason != "load" && _start.Visible) _start.HideCard();
        if ((_session.Store.Doc.Color ?? "") != _shownColor) ApplyModelColor();
        if (!_loading && !_closingPanel) RebuildNow();
        SyncChrome();
        _commands.NotifyChanged();
    }

    private void RefreshAll()
    {
        _viewport.ClearModel();
        ShowPmHost();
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
        _rebuildRequest++;
        if (_rebuildBusy)
        {
            ShowRebuilding();
            return;
        }
        if (!IsHandleCreated)
        {
            var input = _session.CaptureBuild(AdaptiveQuality());
            BuildResult res;
            try
            {
                res = _session.RunBuild(input);
                _session.ApplyBuild(res);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                BlockFineMesh();
                _viewport.SetLoading(false);
                return;
            }
            _meshQuality = input.Quality;
            AfterRebuild(res);
            _viewport.SetLoading(false);
            return;
        }
        _rebuildBusy = true;
        ShowRebuilding();
        // Starting on the next message lets several requests made in one UI
        // action (close a panel, then change the document) share one build.
        BeginInvoke(new Action(StartRebuildLoop));
    }

    private void StartRebuildLoop()
    {
        if (IsDisposed)
        {
            _rebuildBusy = false;
            return;
        }
        _ = RebuildLoopAsync();
    }

    // One build runs at a time on the worker builder; a request that arrives while
    // it is running only bumps the sequence, so its result is discarded and the
    // newest document state is built next.
    private async Task RebuildLoopAsync()
    {
        try
        {
            while (true)
            {
                if (IsDisposed) return;
                var seq = _rebuildRequest;
                var input = _session.CaptureBuild(AdaptiveQuality());
                ShowRebuilding();
                BuildResult? res = null;
                Exception? error = null;
                try
                {
                    res = await Task.Run(() => _session.RunBuild(input));
                }
                catch (Exception e)
                {
                    error = e;
                }
                if (IsDisposed) return;
                if (seq != _rebuildRequest) continue;
                if (res == null)
                {
                    BlockFineMesh();
                    Debug.WriteLine(error);
                    _rebuildText = _rebuildLast;
                    Invalidate();
                    break;
                }
                _meshQuality = input.Quality;
                _session.ApplyBuild(res);
                AfterRebuild(res);
                if (seq == _rebuildRequest) break;
            }
        }
        finally
        {
            _rebuildBusy = false;
            _viewport.SetLoading(false);
        }
    }

    private void ShowRebuilding()
    {
        _rebuildText = Loc.T("Rebuilding...");
        _viewport.SetLoading(true);
        Invalidate();
    }

    private void AfterRebuild(BuildResult res)
    {
        var ms = (long)Math.Floor(res.Ms + 0.5);
        _rebuildText = ms + " ms";
        _rebuildLast = _rebuildText;
        _rebuildTitle = Loc.F("Rebuild took {0} ms ({0} ms including transfer)", ms);
        _viewport.SyncModel();
        _panel?.OnBuild(res);
        if (_panel != null) _viewport.RehoverSoon();
        var errors = _session.FailedStatuses();
        if (errors.Count > 0 && _panel == null)
            SetStatus(Loc.F("Rebuild error in {0}: {1}", _session.Store.Feature(errors[0].Id)?.Name ?? Loc.T("a feature"), ThreeDText.Error(errors[0].Error ?? "")), true);
        _commands.NotifyChanged();
        Invalidate();
        if (_coarseFirst)
        {
            // The coarse body is on screen now; build the level that was asked for.
            _coarseFirst = false;
            if (IsHandleCreated) _coarseWait.Start();
            else RebuildNow();
            return;
        }
        CheckAdaptiveMesh();
    }

    // An opened file is meshed at the coarsest level first, so a body is on screen
    // while the level the user asked for is built behind it.
    private double? AdaptiveQuality() => _coarseFirst ? 0 : _fineMesh ? ModelBuilder.MaxQuality : null;

    private void ResetMeshDetail()
    {
        _fineMesh = false;
        _fineBlocked = false;
        _coarseFirst = false;
        _coarseWait.Stop();
        _meshQuality = double.NaN;
    }

    private void BlockFineMesh()
    {
        _coarseFirst = false;
        _coarseWait.Stop();
        if (!_fineMesh) return;
        _fineMesh = false;
        _fineBlocked = true;
    }

    // Once the view is closer than the displayed mesh's chord tolerance, a fine
    // mesh is built in the background and swapped in when it arrives; the coarse
    // mesh stays on screen meanwhile. The fine quality sticks until the document
    // or the quality setting changes, so zooming in and out rebuilds once.
    private void CheckAdaptiveMesh()
    {
        if (_session.MeshOnly) return;
        if (_fineMesh || _fineBlocked || _session.Mesh is null || _session.Bbox is not { } bbox) return;
        if (double.IsNaN(_meshQuality) || _viewport.Camera.Animating) return;
        var diag = Vec.Dist(bbox.Min, bbox.Max);
        if (!ModelBuilder.NeedsFinerMesh(_viewport.Camera.PixelSize, diag, _meshQuality)) return;
        _fineMesh = true;
        RebuildNow();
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
        _commands.NotifyChanged();
        if (_panel != null) return;
        var n = _session.Selection.Items.Count;
        if (n == 1) SetStatus(Describe(_session.Selection.Items[0]));
        else if (n > 1) SetStatus(Loc.F("{0} items selected", n));
        else SetStatus("Ready");
    }

    internal void FocusViewport()
    {
        if (_start.Visible) return;
        if (_ribbonTabFocused)
        {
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
        LayoutPm();
        LayoutTree();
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
            using var empty = new SolidBrush(ThreeDTheme.Color("--viewport"));
            g.FillRectangle(empty, 0, 0, w, h);
            return;
        }
        using (var bg = new SolidBrush(ThreeDTheme.Color("--viewport"))) g.FillRectangle(bg, 0, 0, w, h);
        var bodyH = h - StatusH;
        PaintRibbon(g, w);
        var cmH = RibbonHeightCss;
        var paneH = Math.Max(1f, bodyH - cmH);
        var innerW = _leftW - 1;
        var saved = g.Save();
        g.TranslateTransform(0, cmH);
        using (var panel = new SolidBrush(ThreeDTheme.Color("--panel"))) g.FillRectangle(panel, 0, 0, _leftW, paneH);
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, _leftW - 0.5f, 0, _leftW - 0.5f, paneH);
        if (_panel == null)
        {
            if (_ribbonTab == "assembly")
            {
                if (_assembly == null && _returnAssembly == null)
                    PaintPaneHint(g, innerW, "Open a STEP assembly to see its components here.");
            }
            else
            {
                PaintPm(g, innerW, paneH);
            }
        }
        if (_splitDrag || _hoverTag == "splitter")
        {
            using var hi = new SolidBrush(ThreeDTheme.Color("--accent-border"));
            g.FillRectangle(hi, _leftW - 3, 0, 5, paneH);
        }
        g.Restore(saved);
        PaintStatus(g, w, h, bodyH);
    }

    private void PaintPm(Graphics g, float innerW, float bodyH) =>
        PaintPaneHint(g, innerW, "Start a command to see its properties here.");

    private void PaintPaneHint(Graphics g, float innerW, string text)
    {
        var th = (float)Math.Ceiling(WrapHeight(g, text, ChromeStyle.Ui(12), innerW - 24 - 22));
        var r = new RectangleF(12, 12, innerW - 24, th + 18);
        ChromeStyle.Box(g, r, 5, ThreeDTheme.Color("--accent-weak"), ThreeDTheme.Color("--accent-border"));
        ChromeStyle.Text(g, text, ChromeStyle.Ui(12), ThreeDTheme.Color("--text"),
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
        using (var bg = new SolidBrush(ThreeDTheme.Color("--chrome"))) g.FillRectangle(bg, 0, bodyH, w, StatusH);
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
            g.DrawLine(pen, 0, bodyH + 0.5f, w, bodyH + 0.5f);
        var font = ChromeStyle.Ui(12);
        var cellY = bodyH + 4.5f;
        var units = _session.Store.Doc.Units.ToString();
        var uW = (float)Math.Ceiling(ChromeStyle.Measure(g, units, font).Width) + 20;
        _unitsRect = new RectangleF(w - 6 - uW, cellY, uW, 18);
        var rW = (float)Math.Ceiling(ChromeStyle.Measure(g, _rebuildText, font).Width) + 20;
        _rebuildRect = new RectangleF(_unitsRect.X - rW, cellY, rW, 18);

        ChromeStyle.Text(g, _statusText, font, ThreeDTheme.Color("--text-2"),
            new RectangleF(10, bodyH + 1, Math.Max(0, _rebuildRect.X - 14), 25));
        using (var pen = new Pen(ThreeDTheme.Color("--border")))
        {
            g.DrawLine(pen, _rebuildRect.X + 0.5f, cellY, _rebuildRect.X + 0.5f, cellY + 18);
            g.DrawLine(pen, _unitsRect.X + 0.5f, cellY, _unitsRect.X + 0.5f, cellY + 18);
        }
        ChromeStyle.Text(g, _rebuildText, font, ThreeDTheme.Color("--text-2"),
            new RectangleF(_rebuildRect.X + 10, cellY, _rebuildRect.Width - 20, 18));
        var uHover = _hoverTag == "units";
        if (uHover) ChromeStyle.Fill(g, _unitsRect, 3, ThreeDTheme.Color("--hover"));
        ChromeStyle.Text(g, units, font, ThreeDTheme.Color(uHover ? "--text" : "--text-2"),
            new RectangleF(_unitsRect.X + 10, cellY, _unitsRect.Width - 10, 18));
    }

    // ---- pointer handling on the pane chrome ----

    private PointF CssPoint(Point loc)
    {
        var s = ChromeStyle.Scale(this);
        return new PointF(loc.X / s, loc.Y / s);
    }

    private float BodyHeightCss => Height / ChromeStyle.Scale(this) - StatusH;

    private string CoreHit(PointF p)
    {
        var cmH = RibbonHeightCss;
        if (p.Y >= BodyHeightCss) return _unitsRect.Contains(p) ? "units" : "";
        if (p.Y < cmH) return "";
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
        var cmH = RibbonHeightCss;
        if (p.Y < cmH)
        {
            if (_hoverTag.Length > 0)
            {
                _hoverTag = "";
                Invalidate();
            }
            RibbonMouseMove(p, PointToScreen(e.Location));
            return;
        }
        if (_ribbonHover.Length > 0)
        {
            _ribbonHover = "";
            Invalidate();
        }
        var tag = CoreHit(p);
        if (tag != _hoverTag)
        {
            _hoverTag = tag;
            Invalidate();
        }
        Cursor = tag == "units" ? Cursors.Hand : tag == "splitter" ? Cursors.SizeWE : Cursors.Default;
        if (tag == "units") Tooltips.Hover(this, new TipSpec("Unit system"), PointToScreen(e.Location));
        else Tooltips.Hide();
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
            _ribbonTabFocused = RibbonHitAt(p)?.Kind == "rtab";
            RibbonMouseDown(p);
            return;
        }
        _ribbonTabFocused = false;
        var tag = CoreHit(p);
        if (tag == "splitter")
        {
            _splitDrag = true;
            Capture = true;
            Invalidate();
            return;
        }
        if (tag == "units")
        {
            OpenUnitsMenu();
            return;
        }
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
        if (_ribbonDown.Length > 0)
        {
            RibbonMouseUp(p);
            return;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // MouseEventArgs carries screen coordinates; route the wheel to the ribbon when it is over it.
        var p = CssPoint(PointToClient(Cursor.Position));
        if (_activated && RibbonWheel(p, e.Delta)) return;
        base.OnMouseWheel(e);
    }

    private void ShowPmHost()
    {
        LayoutPm();
        LayoutTree();
        if (_panel != null) _pm.ShowPanel(_panel);
        Invalidate();
    }

    // ---- keyboard entry points (called by MainForm) ----

    internal bool HandleKey(Keys keyData)
    {
        if (!_activated) return false;
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var shift = (keyData & Keys.Shift) != 0;

        if (ctrl && !alt && code == Keys.K)
        {
            _host.FocusThreeDSearch();
            return true;
        }

        if (_start.Visible && _start.Focused && _start.HandleKey(keyData)) return true;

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
        if (_panel != null && !_ribbonTabFocused && _pm.HandleHostKey(keyData)) return true;
        if (_panel != null && !ctrl && !alt && code == Keys.Return && !_ribbonTabFocused)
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
        MenuPopup.ShowMenu(_host, items, new Rectangle(pt.X, pt.Y, 0, 0), theme: ThreeDTheme.Ui());
    }

    private void ShowContextMenu(List<MenuItem> items, Point screenPx)
    {
        var s = ChromeStyle.Scale(_host);
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host, items, new Rectangle(screenPx.X, screenPx.Y - (int)Math.Round(2 * s), 0, 0), theme: ThreeDTheme.Ui());
    }

    private static MenuItem Sep() => new() { Separator = true };

    private MenuItem CmdItem(string cid, string? labelOverride = null)
    {
        var c = _commands.Get(cid);
        return new MenuItem
        {
            Label = labelOverride ?? c?.Label ?? cid,
            Icon = c?.Icon == null ? null : MenuIcon.FromName(c.Icon),
            Shortcut = c?.Shortcut == null ? null : ThreeDCommandRegistry.FormatShortcut(c.Shortcut),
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
        string[] ids = { "showPlanes", "showOrigin" };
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

    private List<MenuItem> ContextItemsViewport(string target = "viewport")
    {
        var sel = _session.Selection.Items.Count > 0 ? _session.Selection.Items[0] : null;
        var items = new List<MenuItem>();
        if (sel != null)
        {
            var plane = SelectedPlaneRef();
            if (plane != null)
            {
                items.Add(CmdItem("normalTo"));
                items.Add(Sep());
            }
            if (sel.Kind == SelKinds.Face)
            {
                items.Add(CmdItem("measure"));
                items.Add(Sep());
            }
            if (sel.Kind == SelKinds.Edge)
            {
                items.Add(CmdItem("measure"));
                items.Add(Sep());
            }
        }
        items.Add(CmdItem("zoomFit"));
        items.Add(new MenuItem
        {
            Label = "View Orientation",
            Icon = MenuIcon.FromName(ThreeDIcon("viewOrientation")),
            Submenu = ViewMenuItems(),
        });
        items.Add(new MenuItem
        {
            Label = "Display Style",
            Icon = MenuIcon.FromName(ThreeDIcon("shadedEdges")),
            Submenu = DisplayMenuItems(),
        });
        if (target == "reference")
        {
            items.Insert(0, new MenuItem
            {
                Label = "Show/Hide Planes",
                Icon = MenuIcon.FromName(ThreeDIcon("plane")),
                Action = () => _commands.Run("showPlanes"),
            });
            items.Insert(1, Sep());
        }
        return items;
    }

    // ---- file operations (fileops.ts) ----

    private PartDocument? ParsePart(byte[] data)
    {
        try
        {
            return Document.ParsePart(data);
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

    /// <summary>open: lists the saved parts in the Open dialog and opens the chosen one.</summary>
    private async Task OpenAsync()
    {
        var signal = BeginOpen();
        var listTask = Files.ListParts();
        List<FileEntry> entries;
        ThreeDToast? slowToast = null;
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
        var result = ThreeDOpenDialog.Show(_host, entries, ex => AddToast("error", "Could not delete the part", ex.Message));
        if (signal.IsCancellationRequested || result == null) return;
        var (action, entry) = result.Value;
        if (action == "open" && entry != null)
        {
            await OpenLocationAsync(entry.Location, entry.Name, entry.Size, signal);
        }
        else if (action == "device")
        {
            await OpenFromDeviceAsync(signal);
        }
    }

    /// <summary>
    /// The file a STEP import may be read in place from, or null when it may not.
    /// Text that decodes without a replacement character and without a byte-order
    /// mark re-encodes to the file's own bytes, so the kernel sees the same file
    /// either way; otherwise the temp copy is what the document's text describes.
    /// </summary>
    private static string? DirectSource(string path, byte[] bytes, string text)
    {
        if (bytes.Length > 2 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return null;
        if (text.IndexOf((char)0xFFFD) >= 0) return null;
        return Path.GetFullPath(path);
    }

    private static bool CanOpen(string name)
    {
        var low = name.ToLowerInvariant();
        return Files.IsPartFile(name) || low.EndsWith(".json", StringComparison.Ordinal)
            || Files.IsStepFile(name) || Files.IsIgesFile(name) || Files.IsSolidWorksFile(name)
            || Files.IsParasolidFile(name) || Files.IsStlFile(name);
    }

    private async Task OpenFromDeviceAsync(CancellationToken? signal = null)
    {
        var openSignal = signal ?? BeginOpen();
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Open 3D file"),
            Filter = Loc.T("Parts and models|*.bk3d;*.json;*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|All files (*.*)|*.*"),
        };
        if (dlg.ShowDialog(_host) != DialogResult.OK) return;
        await OpenDevicePathAsync(dlg.FileName, openSignal);
    }

    internal Task OpenStartupFileAsync(string path)
    {
        _start.HideCard();
        return OpenDevicePathAsync(path, BeginOpen());
    }

    private async Task OpenDevicePathAsync(string path, CancellationToken openSignal)
    {
        var name = Path.GetFileName(path);
        if (!CanOpen(name))
        {
            AddToast("error", null,
                Loc.F("{0} is not a file 3D opens. Choose a part ({1}), a STEP file (.step, .stp), an IGES file (.igs, .iges), a SolidWorks part (.sldprt), a Parasolid text file (.x_t) or an STL file (.stl).", name, Files.EXT),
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
            if (Files.IsParasolidFile(name))
            {
                var data = await File.ReadAllBytesAsync(path);
                if (!openSignal.IsCancellationRequested) await OpenParasolidAsync(data, name, openSignal);
                return;
            }
            if (Files.IsStlFile(name))
            {
                var data = await File.ReadAllBytesAsync(path);
                if (!openSignal.IsCancellationRequested) await OpenStlAsync(data, name, openSignal);
                return;
            }
            if (Files.IsStepFile(name))
            {
                var bytes = await File.ReadAllBytesAsync(path);
                if (openSignal.IsCancellationRequested) return;
                var stepText = Encoding.UTF8.GetString(bytes);
                await OpenConvertedAsync(stepText, "step", name, openSignal, DirectSource(path, bytes, stepText));
                return;
            }
            if (Files.IsIgesFile(name))
            {
                var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
                if (openSignal.IsCancellationRequested) return;
                var step = await ConvertIgesAsync(text, name);
                if (step != null && !openSignal.IsCancellationRequested) await OpenConvertedAsync(step, "step", name, openSignal);
                return;
            }
            var partFile = Files.IsPartFile(name);
            var loc = partFile ? PartLocation.File(Path.GetFullPath(path)) : null;
            var raw = await File.ReadAllBytesAsync(path);
            if (openSignal.IsCancellationRequested) return;
            if (await OpenPartBytesAsync(raw, loc, Path.GetFileNameWithoutExtension(name), openSignal))
            {
                if (!partFile)
                {
                    _session.Store.Dirty = true;
                    SyncChrome();
                }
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
        ThreeDToast? reading = null;
        if (await Task.WhenAny(loadTask, Task.Delay(600)) != loadTask)
        {
            reading = AddToast("info", null, Loc.F("Opening \"{0}\"...", name ?? Loc.T("the part")), null, 0);
        }
        LoadResult read;
        try
        {
            read = await loadTask;
        }
        catch (Exception e)
        {
            var missing = e is FileNotFoundException or DirectoryNotFoundException;
            if (missing)
            {
                Files.ForgetRecent(loc);
                try
                {
                    await Files.DeletePart(loc);
                }
                catch (Exception)
                {
                }
            }
            AddToast("error", "Could not open the part",
                missing
                    ? Loc.F("\"{0}\" no longer exists. It may have been moved or deleted.", name ?? Loc.T("The part"))
                    : e.Message);
            return;
        }
        finally
        {
            if (reading != null) RemoveToast(reading);
        }
        if (!signal.IsCancellationRequested) await OpenPartBytesAsync(read.Data, loc, name, signal);
    }

    private void ClosePart()
    {
        if (_start.Visible) return;
        NewDocument("Part1");
        _statusTimer.Stop();
        _statusText = DefaultStatus();
        _start.ShowCard();
        Invalidate();
    }

    // A saved part can hold an assembly STEP blob, and reading its product structure
    // is a second full kernel read: it belongs on a worker thread, while the viewport
    // keeps drawing the body that is still on screen.
    private async Task<bool> OpenPartBytesAsync(byte[] data, PartLocation? loc, string? name, CancellationToken signal = default)
    {
        var doc = ParsePart(data);
        if (doc == null || signal.IsCancellationRequested) return false;
        var assembly = await Task.Run(() => SavedAssembly(doc));
        if (signal.IsCancellationRequested) return false;
        OpenDoc(doc, loc, name, assembly);
        return true;
    }

    private void OpenDoc(PartDocument doc, PartLocation? loc, string? name, AssemblyModel? assembly)
    {
        if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(doc.Name)) doc.Name = name;
        LoadPartDocument(doc, loc, assembly);
        if (loc != null) Files.RememberRecent(loc, doc.Name);
    }

    private static AssemblyModel? SavedAssembly(PartDocument doc)
    {
        var imp = doc.Features.OfType<ImportFeature>().FirstOrDefault(f => f.Format == "step");
        if (imp?.Blob == null || !doc.Blobs.TryGetValue(imp.Blob, out var step) || !AssemblyModel.MayContainAssembly(step)) return null;
        try
        {
            return AssemblyModel.Read(step);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task OpenSolidWorksAsync(byte[] data, string fileName, CancellationToken signal)
    {
        var step = await ConvertSolidWorksAsync(data, fileName);
        if (step != null && !signal.IsCancellationRequested) await OpenConvertedAsync(step, "step", fileName, signal);
    }

    private async Task OpenParasolidAsync(byte[] data, string fileName, CancellationToken signal)
    {
        var step = await ConvertParasolidAsync(data, fileName);
        if (step != null && !signal.IsCancellationRequested) await OpenConvertedAsync(step, "step", fileName, signal);
    }

    private async Task OpenStlAsync(byte[] data, string fileName, CancellationToken signal)
    {
        var mesh = await ConvertStlAsync(data, fileName);
        if (mesh != null && !signal.IsCancellationRequested) await OpenConvertedAsync(mesh, "stl", fileName, signal);
    }

    private async Task OpenConvertedAsync(string data, string format, string fileName, CancellationToken signal, string? sourcePath = null)
    {
        var isBrep = format == "brep";
        var isMesh = format == "stl";
        var solidWorks = Files.IsSolidWorksFile(fileName);
        var parasolid = Files.IsParasolidFile(fileName);
        var iges = Files.IsIgesFile(fileName);
        var stl = Files.IsStlFile(fileName);
        if (string.IsNullOrWhiteSpace(data))
        {
            AddToast("error", "Could not open the file", Loc.F("{0} is empty.", fileName));
            return;
        }
        string? err;
        AssemblyModel? assembly = null;
        try
        {
            err = await Task.Run(() =>
            {
                var check = isBrep ? ModelBuilder.CheckBrep(data) : isMesh ? Stl.CheckMesh(data) : ModelBuilder.CheckStep(data, sourcePath);
                if (check == null && !isBrep && !isMesh && AssemblyModel.MayContainAssembly(data))
                {
                    try { assembly = AssemblyModel.Read(data, sourcePath); }
                    catch (Exception) { assembly = null; }
                }
                return check;
            });
        }
        catch (Exception e)
        {
            err = e.Message;
        }
        if (signal.IsCancellationRequested) return;
        if (err != null)
        {
            AddToast("error",
                solidWorks ? "Could not open the SolidWorks part"
                : parasolid ? "Could not open the Parasolid file"
                : iges ? "Could not open the IGES file"
                : stl ? "Could not open the STL file" : "Could not open the STEP file",
                err);
            return;
        }
        var baseName = Files.SafeName(Path.GetFileNameWithoutExtension(fileName));
        var doc = Document.NewDocument(baseName.Length > 0 ? baseName : "Part1", ParseUnits(_settings.DefaultUnits));
        doc.Material = Materials.DefaultImportMaterial();
        var blobId = NewBlobId(doc);
        doc.Blobs[blobId] = data;
        doc.Features.Add(new ImportFeature
        {
            Id = Document.AllocateId(doc),
            Name = Features.DefaultName(doc, FeatureType.import),
            Format = format,
            Blob = blobId,
            FileName = fileName,
        });
        LoadPartDocument(doc, null, assembly);
        _session.Store.Dirty = true;
        SyncChrome();
        AddToast("success", null,
            solidWorks
                ? Loc.F("Opened {0}. SolidWorks feature history is not included: the part is one solid body to build on.", fileName)
                : parasolid
                    ? Loc.F("Opened {0}. Parasolid feature history is not included: the part is one solid body to build on.", fileName)
                    : stl
                        ? Loc.F("Opened {0}. STL carries a mesh only: it is opened as one body to view and measure.", fileName)
                        : assembly != null
                            ? Loc.F("Opened {0} as an assembly.", fileName)
                            : Loc.F("Opened {0} as a new part.", fileName),
            null, solidWorks || parasolid || stl ? 7000 : null);
    }

    private async Task<string?> ConvertSolidWorksAsync(byte[] data, string fileName)
    {
        if (TooLarge(data.Length, fileName)) return null;
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName), null, 0);
        try
        {
            var r = await Task.Run(() => Sldprt.SolidWorksToStep(data, fileName));
            if (r.Skipped > 0)
                AddToast("warning", null, r.Skipped == 1
                    ? Loc.F("{0} face of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName)
                    : Loc.F("{0} faces of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName), null, 9000);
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

    private async Task<string?> ConvertParasolidAsync(byte[] data, string fileName)
    {
        if (TooLarge(data.Length, fileName)) return null;
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName), null, 0);
        try
        {
            var r = await Task.Run(() => Parasolid.XtToStep(data, fileName));
            if (r.Skipped > 0)
                AddToast("warning", null, r.Skipped == 1
                    ? Loc.F("{0} face of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName)
                    : Loc.F("{0} faces of {1} could not be converted, so the body may not be a closed solid.", r.Skipped, fileName), null, 9000);
            return r.Step;
        }
        catch (Exception e)
        {
            AddToast("error", "Could not open the Parasolid file", e.Message);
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
            AddToast("error", "Could not read the IGES file", Loc.F("{0} is empty.", fileName));
            return null;
        }
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName), null, 0);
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
        if (r.Skipped > 0)
            notes.Add(r.Skipped == 1
                ? Loc.F("{0} surface of {1} could not be read.", r.Skipped, fileName)
                : Loc.F("{0} surfaces of {1} could not be read.", r.Skipped, fileName));
        if (r.Sheets > 0)
            notes.Add(r.Solids > 0
                ? Loc.F("Some surfaces of {0} do not close into a solid, so they are imported as surfaces.", fileName)
                : Loc.F("The surfaces of {0} do not close into a solid, so they are imported as surfaces.", fileName));
        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private async Task<string?> ConvertStlAsync(byte[] data, string fileName)
    {
        if (TooLarge(data.Length, fileName)) return null;
        var done = AddToast("info", null, Loc.F("Reading {0}...", fileName), null, 0);
        try
        {
            var r = await Task.Run(() => Stl.Import(data));
            var warning = StlWarning(r, fileName);
            if (warning != null) AddToast("warning", null, warning, null, 9000);
            return r.Mesh;
        }
        catch (Exception e)
        {
            AddToast("error", "Could not open the STL file", e.Message);
            return null;
        }
        finally
        {
            RemoveToast(done);
        }
    }

    private static string? StlWarning(StlImport r, string fileName)
    {
        var notes = new List<string>();
        if (r.Skipped > 0)
            notes.Add(r.Skipped == 1
                ? Loc.F("{0} degenerate facet of {1} was ignored.", r.Skipped, fileName)
                : Loc.F("{0} degenerate facets of {1} were ignored.", r.Skipped, fileName));
        if (r.Sheets > 0)
            notes.Add(r.Solids > 0
                ? Loc.F("Some of the mesh of {0} is not closed, so it is imported as surfaces.", fileName)
                : Loc.F("The mesh of {0} is not closed, so it is imported as a surface.", fileName));
        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private bool TooLarge(double size, string fileName)
    {
        var step = Files.IsStepFile(fileName);
        var iges = Files.IsIgesFile(fileName);
        var sw = Files.IsSolidWorksFile(fileName);
        var xt = Files.IsParasolidFile(fileName);
        var stl = Files.IsStlFile(fileName);
        var limit = step || iges ? 60_000_000 : 200_000_000;
        if (size <= limit) return false;
        AddToast("error", null,
            Loc.T(step ? "This STEP file is too large to import (60 MB limit)."
            : iges ? "This IGES file is too large to import (60 MB limit)."
            : sw ? "This SolidWorks file is too large to open (200 MB limit)."
            : xt ? "This Parasolid file is too large to open (200 MB limit)."
            : stl ? "This STL file is too large to open (200 MB limit)."
            : "This file is too large to open as a part (200 MB limit)."));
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

    private void MarkSaved(int revision)
    {
        if (revision == _revision) _session.Store.Dirty = false;
        _session.Store.Emit("saved");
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

    private bool AskSavePath(string title, string? currentPath, string suggestedName, out string path)
    {
        path = "";
        using var dlg = new SaveFileDialog
        {
            Title = Loc.T(title),
            Filter = Loc.T("3D part (*.bk3d)|*.bk3d|All files (*.*)|*.*"),
            DefaultExt = "bk3d",
            AddExtension = true,
            OverwritePrompt = true,
            RestoreDirectory = true,
        };
        if (!string.IsNullOrEmpty(currentPath))
        {
            var dir = Path.GetDirectoryName(currentPath);
            if (!string.IsNullOrEmpty(dir)) dlg.InitialDirectory = dir;
            dlg.FileName = Path.GetFileName(currentPath);
        }
        else
        {
            dlg.FileName = Files.SafeName(suggestedName) + Files.EXT;
        }
        if (dlg.ShowDialog(_host) != DialogResult.OK) return false;
        path = Path.GetFullPath(dlg.FileName);
        return true;
    }

    private async Task<bool> SaveCoreAsync(int docVersion)
    {
        if (docVersion != _documentVersion) return false;
        var loc = _location;
        var needsPath = loc == null || !loc.IsFile;
        if (needsPath)
        {
            if (!AskSavePath("Save", null, _session.Store.Doc.Name, out var path)) return false;
            if (docVersion != _documentVersion) return false;
            loc = PartLocation.File(path);
        }
        return await WritePartAsync(loc!, docVersion, renameToFile: needsPath);
    }

    private async Task<bool> WritePartAsync(PartLocation loc, int docVersion, bool renameToFile)
    {
        var doc = _session.Store.Doc;
        var revision = _revision;
        var stem = Files.SafeName(Path.GetFileNameWithoutExtension(loc.Path!));
        var rename = renameToFile && stem.Length > 0 && doc.Name != stem;
        var data = Document.SerializePart(doc, rename ? stem : null);
        try
        {
            var saved = await Files.SavePart(loc, rename ? stem : doc.Name, data);
            if (docVersion != _documentVersion) return true;
            _location = saved.Location;
            var unchanged = revision == _revision;
            if (rename) _session.Store.Change(Loc.T("Rename part"), d => d.Name = stem);
            MarkSaved(unchanged ? _revision : revision);
            AddToast("success", null, Loc.F("Saved to {0}", saved.Location.Path!), null, 2500);
            return true;
        }
        catch (Exception e)
        {
            var actions = new List<(string Label, Action Run, bool Primary)>
            {
                (Loc.T("Download a copy"), () => { _ = ExportAsAsync("part"); }, false),
            };
            if (e is UnauthorizedAccessException)
                actions.Insert(0, (Loc.T("Save As..."), () => { _ = SaveAsAsync(); }, false));
            AddToast("error", "Could not save", e.Message, actions, 15000);
            return false;
        }
    }

    internal async Task SaveAsAsync()
    {
        var docVersion = _documentVersion;
        var current = _location?.IsFile == true ? _location.Path : null;
        if (!AskSavePath("Save As", current, _session.Store.Doc.Name, out var path)) return;
        if (docVersion != _documentVersion) return;
        await WritePartAsync(PartLocation.File(path), docVersion, renameToFile: true);
    }

    internal Task RenameAsync(string? given = null)
    {
        var docVersion = _documentVersion;
        var name = given ?? ThreeDDialog.Prompt(_host, Loc.T("Rename part"), Loc.T("Part name"), _session.Store.Doc.Name,
            v => string.IsNullOrWhiteSpace(v) ? Loc.T("Enter a name") : null);
        if (name == null || docVersion != _documentVersion) return Task.CompletedTask;
        var clean = Files.SafeName(name);
        if (_session.Store.Doc.Name != clean)
            _session.Store.Change(Loc.T("Rename part"), d => d.Name = clean);
        return Task.CompletedTask;
    }

    internal Task ExportAsAsync(string format)
    {
        var docVersion = _documentVersion;
        var name = Files.SafeName(_session.Store.Doc.Name);
        if (format == "part")
        {
            using var partDlg = new SaveFileDialog
            {
                FileName = name + Files.EXT,
                Filter = Loc.T("3D part (*.bk3d)|*.bk3d|All files (*.*)|*.*"),
            };
            if (partDlg.ShowDialog(_host) != DialogResult.OK) return Task.CompletedTask;
            try
            {
                File.WriteAllBytes(partDlg.FileName, Document.SerializePart(_session.Store.Doc));
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
            return Task.CompletedTask;
        }
        if (format != "step" && format != "iges" && format != "stl") return Task.CompletedTask;
        try
        {
            if (docVersion != _documentVersion) return Task.CompletedTask;
            if (_session.Bbox == null)
            {
                AddToast("warning", null, "There is no geometry to export yet.");
                return Task.CompletedTask;
            }
            var ext = format == "iges" ? "igs" : format;
            using var dlg = new SaveFileDialog
            {
                FileName = name + "." + ext,
                Filter = format switch
                {
                    "step" => Loc.T("STEP (*.step;*.stp)|*.step;*.stp|All files (*.*)|*.*"),
                    "iges" => Loc.T("IGES (*.igs;*.iges)|*.igs;*.iges|All files (*.*)|*.*"),
                    _ => Loc.T("STL (*.stl)|*.stl|All files (*.*)|*.*"),
                },
            };
            if (dlg.ShowDialog(_host) != DialogResult.OK) return Task.CompletedTask;
            if (docVersion != _documentVersion) return Task.CompletedTask;
            byte[] data = format == "step" ? _session.ExportStep(_session.Store.Doc.Name)
                : format == "iges" ? _session.ExportIges(_session.Store.Doc.Name)
                : _session.ExportStl(Math.Max(1, _settings.Quality));
            if (docVersion != _documentVersion) return Task.CompletedTask;
            File.WriteAllBytes(dlg.FileName, data);
        }
        catch (Exception e)
        {
            if (docVersion == _documentVersion) AddToast("error", "Export failed", e.Message);
        }
        return Task.CompletedTask;
    }

    /// <summary>Imports a STEP, IGES, SolidWorks, Parasolid or STL file as a body feature in the current part.</summary>
    private async Task ImportAsync()
    {
        var docVersion = _documentVersion;
        using var dlg = new OpenFileDialog
        {
            Filter = Loc.T("Models|*.step;*.stp;*.igs;*.iges;*.sldprt;*.x_t;*.stl|All files (*.*)|*.*"),
        };
        if (dlg.ShowDialog(_host) != DialogResult.OK) return;
        var path = dlg.FileName;
        var name = Path.GetFileName(path);
        if (docVersion != _documentVersion) return;
        // Any file can be picked (All Files): only models are imported.
        if (!Files.IsStepFile(name) && !Files.IsIgesFile(name) && !Files.IsSolidWorksFile(name) &&
            !Files.IsParasolidFile(name) && !Files.IsStlFile(name))
        {
            var part = Files.IsPartFile(name);
            AddToast("error", "Import failed",
                Loc.F("{0} is not a STEP file (.step, .stp), an IGES file (.igs, .iges), a SolidWorks part (.sldprt), a Parasolid text file (.x_t) or an STL file (.stl).", name) +
                (part ? Loc.T(" To work on a part file, open it with Open.") : ""), null, 8000);
            return;
        }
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
                if (docVersion != _documentVersion) return;
                var step = await ConvertSolidWorksAsync(data, name);
                if (step != null && docVersion == _documentVersion) await ImportConvertedAsync(step, name, "step");
                return;
            }
            if (Files.IsParasolidFile(name))
            {
                var data = await File.ReadAllBytesAsync(path);
                if (docVersion != _documentVersion) return;
                var step = await ConvertParasolidAsync(data, name);
                if (step != null && docVersion == _documentVersion) await ImportConvertedAsync(step, name, "step");
                return;
            }
            if (Files.IsStlFile(name))
            {
                var data = await File.ReadAllBytesAsync(path);
                if (docVersion != _documentVersion) return;
                var mesh = await ConvertStlAsync(data, name);
                if (mesh != null && docVersion == _documentVersion) await ImportConvertedAsync(mesh, name, "stl");
                return;
            }
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
            if (docVersion != _documentVersion) return;
            if (Files.IsIgesFile(name))
            {
                var step = await ConvertIgesAsync(text, name);
                if (step != null && docVersion == _documentVersion) await ImportConvertedAsync(step, name, "step");
                return;
            }
            await ImportConvertedAsync(text, name, "step");
        }
        catch (Exception e)
        {
            if (docVersion == _documentVersion) AddToast("error", "Import failed", e.Message);
        }
    }

    private async Task ImportConvertedAsync(string text, string fileName, string format)
    {
        var docVersion = _documentVersion;
        if (format != "brep" && format != "stl" && TooLarge(text.Length, "x.step")) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            AddToast("error", "Import failed", Loc.F("{0} is empty.", fileName));
            return;
        }
        string? err;
        try
        {
            err = await Task.Run(() => format == "brep" ? ModelBuilder.CheckBrep(text) : format == "stl" ? Stl.CheckMesh(text) : ModelBuilder.CheckStep(text));
        }
        catch (Exception e)
        {
            err = e.Message;
        }
        if (docVersion != _documentVersion) return;
        if (err != null)
        {
            AddToast("error", "Import failed", err);
            return;
        }
        var doc = _session.Store.Doc;
        var blobId = NewBlobId(doc);
        var id = _session.Store.NextId("f");
        doc.Blobs[blobId] = text;
        var f = new ImportFeature
        {
            Id = id,
            Name = Features.DefaultName(doc, FeatureType.import),
            Format = format,
            Blob = blobId,
            FileName = fileName,
        };
        InsertFeature(f);
        if (docVersion == _documentVersion) _viewport.ZoomToFit();
        AddToast("success", null, Loc.F("Imported {0}", fileName));
    }

    private void SetPartUnits(UnitSystem units)
    {
        if (units == _session.Store.Doc.Units) return;
        _session.Store.Change(Loc.T("Units"), d => Document.ChangeUnits(d, units));
        Invalidate();
    }
}
