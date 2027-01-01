// Tray menu's online translate tool, ported from BobIme's translation window:
// borderless rounded window with a target-language picker, one checkbox per
// engine and one result card per checked engine side by side. Translation
// goes through the company BkErp service with the ERP workspace token; engine
// keys stay on the server. Engine availability, names and target languages
// come from GET /Translate/Get/Engines; only engines the server marks
// available for the signed-in account are offered, none are built in.

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal sealed class OnlineTranslateWindow : Form
{
    private const int ResizeBorder = 7;
    private const int ResultGap = 8;
    private const int MinResultCardWidth = 220;
    private const int AutoTranslateDelay = 700;
    private const int WmNcHitTest = 0x0084;
    private const int HtClient = 1;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private static OnlineTranslateWindow? _instance;

    private readonly Font _bodyFont = TranslateUi.BodyFont();
    private readonly Font _boldFont = TranslateUi.BoldFont();
    private readonly Font _contentFont = TranslateUi.ContentFont();
    private readonly Font _titleFont = TranslateUi.TitleFont();
    private readonly Font _smallFont = TranslateUi.SmallFont();
    private readonly Font _badgeFont = TranslateUi.BadgeFont();
    private readonly TargetPicker _target = new() { Width = 300 };
    private readonly ErpTranslateClient _client;
    private readonly List<EngineEntry> _entries = [];
    private IReadOnlyList<TranslateTargetInfo> _serverTargets = Array.Empty<TranslateTargetInfo>();
    private readonly TextBox _input;
    private readonly Label _inputHint;
    private readonly Label _inputMeta;
    private readonly CardPanel _inputCard;
    private readonly Panel _resultsHost = new()
    {
        Dock = DockStyle.Fill,
        BackColor = TranslateUi.WindowColor,
        Margin = new Padding(0),
    };
    private readonly Label _resultsHint;
    private readonly Label _engineMessage;
    private readonly Label _status;
    private readonly RoundedButton _go;
    private readonly RoundedButton _close;
    private readonly FlowLayoutPanel _engineRow = new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        FlowDirection = FlowDirection.LeftToRight,
        BackColor = TranslateUi.WindowColor,
        Margin = new Padding(0, 12, 0, 0),
        Padding = new Padding(0),
    };
    private TranslateSettings _settings;
    private bool _suppressToggle;
    private int _metadataRequest;
    private readonly System.Windows.Forms.Timer _autoTranslateTimer = new() { Interval = AutoTranslateDelay };

    internal OnlineTranslateWindow(ErpTranslateClient? client = null)
    {
        _client = client ?? ErpTranslateClient.Shared;
        _settings = AppStore.LoadTranslateSettings().Normalized();
        _input = CreateEditor(readOnly: false, out _inputHint, out _inputMeta, out _inputCard,
            "Original", Loc.F("{0} chars", 0), "Enter or paste text to translate...");

        _go = new RoundedButton
        {
            Text = Loc.T("Translate"),
            Kind = ButtonKind.Primary,
            MinWidth = 84,
            Font = _bodyFont,
            Margin = new Padding(8, 0, 0, 0),
            Enabled = false,
        };
        _close = new RoundedButton
        {
            Text = Loc.IsZh ? "关闭" : "Close",
            MinWidth = 72,
            Font = _bodyFont,
        };
        _status = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(2, 0, 10, 0),
            AutoEllipsis = true,
        };

        FillTargets(_settings.Target);

        Text = Loc.T("Translate");
        Font = _bodyFont;
        BackColor = TranslateUi.WindowColor;
        ForeColor = TranslateUi.InkColor;
        FormBorderStyle = FormBorderStyle.None;
        EnableBorderlessResize();
        EnableRoundedCorners(10f);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(640, 600);
        MinimumSize = new Size(520, 440);
        KeyPreview = true;
        DoubleBuffered = true;

        var header = new HeaderBar(_titleFont, _smallFont, _badgeFont);
        header.CloseClicked += (_, _) => Close();

        var targetLabel = new Label
        {
            Text = Loc.T("Translate to"),
            AutoSize = true,
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 8, 0),
        };
        var engineLabel = new Label
        {
            Text = Loc.T("Engines"),
            AutoSize = true,
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 12, 8, 0),
        };
        var shortcutHint = new Label
        {
            Text = Loc.T("Ctrl + Enter to translate · Esc to close"),
            AutoSize = true,
            Font = _smallFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 0, 2, 0),
        };

        _resultsHint = new Label
        {
            Text = Loc.T("Type text to translate automatically, or click Translate to compare translations side by side"),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = _bodyFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = TranslateUi.WindowColor,
            Visible = false,
        };
        _resultsHost.Controls.Add(_resultsHint);

        _engineMessage = new Label
        {
            Text = Loc.T("Loading engines..."),
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0),
        };
        _engineRow.Controls.Add(_engineMessage);

        var toolbar = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0, 0, 0, 12),
            Padding = new Padding(0),
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolbar.Controls.Add(targetLabel, 0, 0);
        toolbar.Controls.Add(_target, 1, 0);
        toolbar.Controls.Add(shortcutHint, 2, 0);
        toolbar.Controls.Add(engineLabel, 0, 1);
        toolbar.Controls.Add(_engineRow, 1, 1);
        toolbar.SetColumnSpan(_engineRow, 2);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        buttons.Controls.AddRange([_go, _close]);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0, 14, 0, 0),
            Padding = new Padding(0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(buttons, 1, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = TranslateUi.WindowColor,
            Padding = new Padding(20, 6, 20, 16),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(toolbar, 0, 1);
        root.Controls.Add(_inputCard, 0, 2);
        root.Controls.Add(_resultsHost, 0, 3);
        root.Controls.Add(footer, 0, 4);
        Controls.Add(root);

        _go.Click += (_, _) => _ = TranslateAllAsync();
        _close.Click += (_, _) => Close();
        _autoTranslateTimer.Tick += (_, _) => RunAutoTranslate();
        _input.TextChanged += (_, _) =>
        {
            _inputMeta.Text = Loc.F("{0} chars", _input.TextLength);
            UpdateInputHint();
            ScheduleAutoTranslate();
        };
        _input.Enter += (_, _) => UpdateInputHint();
        _input.Leave += (_, _) => UpdateInputHint();
        _inputHint.Click += (_, _) => _input.Focus();
        _resultsHost.Resize += (_, _) => LayoutResults();
        LayoutResults();
    }

    /// <summary>Shows the single translate window, or brings it to the front.</summary>
    public static void ShowWindow()
    {
        if (!AppModules.IsEnabled(AppModule.Translate) || !TranslateAccess.IsAllowed) return;
        if (!ErpSessionUi.RequireSignIn(null, ErpSessionUi.TranslationHintKey)) return;
        if (_instance is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal;
            existing.Show();
            existing.ApplySettings();
            WindowFocus.Force(existing.Handle);
            existing.Activate();
            existing._input.Focus();
            return;
        }
        var form = new OnlineTranslateWindow();
        _instance = form;
        form.Show();
        WindowFocus.Force(form.Handle);
        form.Activate();
        form._input.Focus();
    }

    /// <summary>Re-reads the translate defaults (settings dialog or cloud roaming) while the window is open.</summary>
    internal static void ReloadSettings()
    {
        if (_instance is { IsDisposed: false } existing) existing.ApplySettings();
    }

    /// <summary>Closes the window when the account loses access to translation.</summary>
    internal static void CloseOpen()
    {
        if (_instance is { IsDisposed: false } existing) existing.Close();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateInputHint();
        LayoutResults();
        _input.Focus();
        _ = RefreshEnginesAsync();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _autoTranslateTimer.Stop();
        foreach (var entry in _entries)
        {
            var pending = entry.Pending;
            entry.Pending = null;
            entry.Running = false;
            try { pending?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (ReferenceEquals(_instance, this)) _instance = null;
        base.OnFormClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Close();
            return;
        }

        if (e.Control && e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _ = TranslateAllAsync();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            var lp = unchecked((int)(long)m.LParam);
            var screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            var hit = HitTestResize(PointToClient(screen));
            m.Result = (IntPtr)(hit != 0 ? hit : HtClient);
            return;
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _autoTranslateTimer.Stop();
            _autoTranslateTimer.Dispose();
        }
        base.Dispose(disposing);
        if (!disposing) return;
        foreach (var entry in _entries)
        {
            entry.CopyTimer.Stop();
            entry.CopyTimer.Dispose();
        }
        _bodyFont.Dispose();
        _boldFont.Dispose();
        _contentFont.Dispose();
        _titleFont.Dispose();
        _smallFont.Dispose();
        _badgeFont.Dispose();
    }

    private TextBox CreateEditor(
        bool readOnly,
        out Label hint,
        out Label meta,
        out CardPanel card,
        string section,
        string metaText,
        string placeholder)
    {
        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = readOnly,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            ForeColor = TranslateUi.InkColor,
            Font = _contentFont,
            AcceptsTab = false,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            HideSelection = false,
        };

        var title = new Label
        {
            Text = Loc.T(section),
            AutoSize = true,
            Font = _boldFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = Color.White,
            Margin = new Padding(0, 0, 0, 2),
        };
        meta = new Label
        {
            Text = metaText,
            AutoSize = true,
            Font = _smallFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 3, 4, 0),
        };
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(meta, 1, 0);

        var wrapper = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Margin = new Padding(0, 2, 0, 0),
        };
        wrapper.Controls.Add(box);
        hint = new Label
        {
            Text = Loc.T(placeholder),
            AutoSize = true,
            Font = _contentFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Location = new Point(1, 1),
            Cursor = Cursors.IBeam,
        };
        wrapper.Controls.Add(hint);
        hint.BringToFront();

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(header, 0, 0);
        grid.Controls.Add(wrapper, 0, 1);

        card = new CardPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 8, 8),
        };
        card.Controls.Add(grid);
        return box;
    }

    private CardPanel CreateResultCard(
        string cardTitle,
        out Label title,
        out TextBox box,
        out Label hint,
        out Label meta,
        out RoundedButton copy,
        out System.Windows.Forms.Timer copyTimer)
    {
        box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            ForeColor = TranslateUi.InkColor,
            Font = _contentFont,
            AcceptsTab = false,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            HideSelection = false,
        };

        title = new Label
        {
            Text = cardTitle,
            AutoSize = false,
            AutoEllipsis = true,
            Font = _boldFont,
            ForeColor = TranslateUi.InkColor,
            BackColor = Color.White,
            Margin = new Padding(0, 3, 0, 0),
        };
        meta = new Label
        {
            Text = "",
            AutoSize = true,
            Font = _smallFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 5, 4, 0),
        };
        copy = new RoundedButton
        {
            Text = Loc.T("Copy"),
            MinWidth = 52,
            Height = 24,
            Font = _smallFont,
            SurfaceColor = Color.White,
            Enabled = false,
            Margin = new Padding(6, 0, 2, 0),
        };
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(meta, 1, 0);
        header.Controls.Add(copy, 2, 0);

        var wrapper = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Margin = new Padding(0, 2, 0, 0),
        };
        wrapper.Controls.Add(box);
        hint = new Label
        {
            Text = Loc.T("Translation appears here"),
            AutoSize = true,
            Font = _contentFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Location = new Point(1, 1),
            Cursor = Cursors.IBeam,
        };
        wrapper.Controls.Add(hint);
        hint.BringToFront();

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(header, 0, 0);
        grid.Controls.Add(wrapper, 0, 1);

        var card = new CardPanel
        {
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 8, 8),
        };
        card.Controls.Add(grid);
        copyTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        return card;
    }

    private EngineEntry AddEntry(string engineId, string shortName, string cardTitle, bool isChecked, string serverName = "")
    {
        var card = CreateResultCard(cardTitle, out var title, out var box, out var hint, out var meta, out var copy, out var copyTimer);
        var check = new CheckBox
        {
            Text = shortName,
            AutoSize = true,
            Font = _bodyFont,
            ForeColor = TranslateUi.InkColor,
            BackColor = TranslateUi.WindowColor,
            Cursor = Cursors.Hand,
            Checked = isChecked,
            Margin = new Padding(0, 0, 16, 0),
        };
        var entry = new EngineEntry(engineId, serverName, check, card, title, box, hint, meta, copy, copyTimer);
        card.Visible = check.Checked;
        copy.Click += (_, _) => TranslateUi.CopyText(entry.Box, entry.Copy, entry.CopyTimer);
        copyTimer.Tick += (_, _) =>
        {
            copyTimer.Stop();
            entry.Copy.Text = Loc.T("Copy");
        };
        hint.Click += (_, _) => entry.Box.Focus();
        check.CheckedChanged += (_, _) => OnEngineToggled(entry);
        _engineRow.Controls.Add(check);
        _resultsHost.Controls.Add(card);
        _entries.Add(entry);
        return entry;
    }

    private void UpdateInputHint() =>
        _inputHint.Visible = _input.TextLength == 0 && !_input.Focused;

    private void ScheduleAutoTranslate()
    {
        _autoTranslateTimer.Stop();
        if (IsDisposed || _input.Text.Trim().Length == 0) return;
        _autoTranslateTimer.Start();
    }

    private void RunAutoTranslate()
    {
        _autoTranslateTimer.Stop();
        if (IsDisposed) return;
        if (_input.Text.Trim().Length == 0) return;
        if (!_entries.Any(e => e.Check.Checked)) return;
        _ = TranslateAllAsync();
    }

    private int HitTestResize(Point pt)
    {
        var left = pt.X <= ResizeBorder;
        var right = pt.X >= ClientSize.Width - ResizeBorder;
        var top = pt.Y <= ResizeBorder;
        var bottom = pt.Y >= ClientSize.Height - ResizeBorder;
        if (top && left) return HtTopLeft;
        if (top && right) return HtTopRight;
        if (bottom && left) return HtBottomLeft;
        if (bottom && right) return HtBottomRight;
        if (left) return HtLeft;
        if (right) return HtRight;
        if (top) return HtTop;
        if (bottom) return HtBottom;
        return 0;
    }

    private void FillTargets(string initialTarget)
    {
        _target.SetItems(BuildTargetItems(_serverTargets), TranslateProtocol.NormalizeTarget(initialTarget));
    }

    private static List<LanguageChoice> BuildTargetItems(IReadOnlyList<TranslateTargetInfo>? serverTargets = null)
    {
        var items = new List<LanguageChoice> { new(Loc.T(TranslateProtocol.AutoTargetKey), TranslateProtocol.AutoTarget) };
        if (serverTargets is { Count: > 0 })
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TranslateProtocol.AutoTarget };
            foreach (var target in serverTargets)
            {
                if (string.IsNullOrWhiteSpace(target.Code)) continue;
                var trimmed = target.Code.Trim();
                if (!seen.Add(trimmed)) continue;
                var language = TranslateProtocol.FindLanguage(trimmed);
                var code = language?.Code ?? trimmed;
                var label = language != null ? Loc.T(language.Name)
                    : !string.IsNullOrWhiteSpace(target.Name) ? Loc.T(target.Name) : trimmed;
                items.Add(new LanguageChoice(label, code));
            }
            return items;
        }

        foreach (var language in TranslateProtocol.Languages)
            items.Add(new LanguageChoice(Loc.T(language.Name), language.Code));
        return items;
    }

    private void RemoveEntry(EngineEntry entry)
    {
        CancelEntry(entry);
        _engineRow.Controls.Remove(entry.Check);
        _resultsHost.Controls.Remove(entry.Card);
        _entries.Remove(entry);
        entry.CopyTimer.Stop();
        entry.CopyTimer.Dispose();
        entry.Check.Dispose();
        entry.Card.Dispose();
    }

    private void ClearEntries()
    {
        foreach (var entry in _entries.ToList()) RemoveEntry(entry);
    }

    private void ShowEngineMessage(string text, bool error)
    {
        _engineMessage.Text = text;
        _engineMessage.ForeColor = error ? TranslateUi.ErrorColor : TranslateUi.HintColor;
        _engineMessage.Visible = true;
    }

    private async Task RefreshEnginesAsync()
    {
        var version = ++_metadataRequest;
        try
        {
            var result = await TranslateAccess.RefreshAsync(_client, TranslateAccess.RequestTimeout);
            if (IsDisposed || version != _metadataRequest) return;
            if (result.State == TranslateAccessState.Disabled)
            {
                ClearEntries();
                ShowEngineMessage(result.Message, error: true);
                _go.Enabled = false;
                SetStatus(result.Message, StatusKind.Error);
                LayoutResults();
                return;
            }
            if (result.State == TranslateAccessState.Enabled && result.Payload != null)
            {
                ApplyEngineMetadata(result.Payload);
                return;
            }
            if (_entries.Count == 0) ShowEngineMessage(result.Message, error: true);
            else _engineMessage.Visible = false;
            RefreshOverallStatus();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("Translate window: engine metadata could not be loaded.", ex);
            if (IsDisposed || version != _metadataRequest) return;
            if (_entries.Count == 0)
            {
                ShowEngineMessage(Loc.T("Could not load the translation engines. Reopen the window to try again."), error: true);
                RefreshOverallStatus();
            }
        }
    }

    private void ApplyEngineMetadata(TranslateEnginesPayload payload)
    {
        var firstLoad = _entries.Count == 0;
        var offered = new List<TranslateEngineInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in payload.Engines)
        {
            if (!info.Available) continue;
            var id = TranslateAccess.NormalizeEngineId(info.Id);
            if (id.Length == 0 || !seen.Add(id)) continue;
            offered.Add(info with { Id = id });
        }

        foreach (var entry in _entries.ToList())
        {
            if (offered.Any(i => string.Equals(i.Id, entry.EngineId, StringComparison.OrdinalIgnoreCase))) continue;
            RemoveEntry(entry);
        }

        foreach (var info in offered)
        {
            var entry = _entries.FirstOrDefault(e => string.Equals(e.EngineId, info.Id, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                entry = AddEntry(info.Id, TranslateEngines.ShortNameOf(info.Id, info.Name),
                    TranslateEngines.CardTitleOf(info.Id, info.Name), false, info.Name);
            }
            entry.ServerName = info.Name;
            entry.Check.Text = TranslateEngines.ShortNameOf(entry.EngineId, entry.ServerName);
            entry.Title.Text = TranslateEngines.CardTitleOf(entry.EngineId, entry.ServerName);
            FitCardHeader(entry);
        }

        if (_entries.Count == 0)
        {
            ShowEngineMessage(Loc.T("No translation engine is assigned to this account. Contact your administrator."), error: true);
        }
        else
        {
            _engineMessage.Visible = false;
            if (!_entries.Any(e => e.Check.Checked))
            {
                var fallbackId = TranslateAccess.ResolveEngine(_settings.Engine, payload);
                var fallback = _entries.FirstOrDefault(e =>
                    string.Equals(e.EngineId, fallbackId, StringComparison.OrdinalIgnoreCase));
                if (fallback != null) SelectOnlyEngine(fallback);
            }
        }

        if (payload.Targets.Count > 0)
        {
            _serverTargets = payload.Targets;
            var current = _target.SelectedCode;
            var items = BuildTargetItems(_serverTargets);
            var code = TranslateProtocol.NormalizeTarget(current);
            if (!items.Any(i => string.Equals(i.Code, code, StringComparison.OrdinalIgnoreCase)))
                code = TranslateProtocol.AutoTarget;
            _target.SetItems(items, code);
        }

        LayoutResults();
        RefreshOverallStatus();
        if (firstLoad && _input.Text.Trim().Length > 0 && _entries.Any(e => e.Check.Checked))
            ScheduleAutoTranslate();
    }

    private void ApplySettings()
    {
        var next = AppStore.LoadTranslateSettings().Normalized();
        var previous = _settings;
        var changed = !next.SameAs(previous);
        _settings = next;
        _ = RefreshEnginesAsync();
        if (!changed) return;
        if (!string.Equals(previous.Target, next.Target, StringComparison.OrdinalIgnoreCase))
            FillTargets(next.Target);
        if (!string.Equals(previous.Engine, next.Engine, StringComparison.Ordinal))
        {
            var target = _entries.FirstOrDefault(e =>
                string.Equals(e.EngineId, next.Engine, StringComparison.OrdinalIgnoreCase));
            if (target != null) SelectOnlyEngine(target);
        }
    }

    private void SelectOnlyEngine(EngineEntry target)
    {
        _suppressToggle = true;
        try
        {
            foreach (var entry in _entries)
            {
                var on = ReferenceEquals(entry, target);
                if (on)
                {
                    if (!entry.Check.Checked) entry.Check.Checked = true;
                    entry.Card.Visible = true;
                    ResetCard(entry);
                }
                else
                {
                    CancelEntry(entry);
                    if (entry.Check.Checked) entry.Check.Checked = false;
                    entry.Card.Visible = false;
                    ResetCard(entry);
                }
            }
        }
        finally
        {
            _suppressToggle = false;
        }
        EnsureWidthForCards();
        LayoutResults();
        RefreshOverallStatus();
    }

    private void OnEngineToggled(EngineEntry entry)
    {
        if (_suppressToggle) return;
        if (entry.Check.Checked)
        {
            ResetCard(entry);
            entry.Card.Visible = true;
            EnsureWidthForCards();
            LayoutResults();
            var text = _input.Text.Trim();
            if (text.Length > 0)
            {
                var hadPendingAuto = _autoTranslateTimer.Enabled;
                _autoTranslateTimer.Stop();
                if (hadPendingAuto)
                    _ = TranslateAllAsync();
                else
                    _ = TranslateEntryAsync(entry, text, _target.SelectedCode);
            }
            else
            {
                RefreshOverallStatus();
            }

            return;
        }

        CancelEntry(entry);
        entry.Card.Visible = false;
        ResetCard(entry);
        LayoutResults();
        RefreshOverallStatus();
    }

    private static void CancelEntry(EngineEntry entry)
    {
        var pending = entry.Pending;
        entry.Pending = null;
        entry.Running = false;
        if (pending == null) return;
        try { pending.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void EnsureWidthForCards()
    {
        var count = _entries.Count(e => e.Check.Checked);
        if (count <= 1) return;

        var needed = 40 + count * MinResultCardWidth + (count - 1) * ResultGap;
        if (ClientSize.Width >= needed) return;

        var area = Screen.FromControl(this).WorkingArea;
        var target = Math.Min(needed, area.Width);
        if (target <= ClientSize.Width) return;

        if (Right + (target - ClientSize.Width) > area.Right)
            Left = Math.Max(area.Left, area.Right - target);

        ClientSize = new Size(target, ClientSize.Height);
    }

    private void LayoutResults()
    {
        var cards = _entries.Where(e => e.Check.Checked).Select(e => e.Card).ToList();
        var width = _resultsHost.ClientSize.Width;
        var height = _resultsHost.ClientSize.Height;
        _resultsHint.Visible = cards.Count == 0 && _entries.Count > 0;
        if (cards.Count == 0)
        {
            _resultsHint.Bounds = new Rectangle(0, 0, Math.Max(1, width), Math.Max(1, height));
            return;
        }

        var cardWidth = Math.Max(1, (width - ResultGap * (cards.Count - 1)) / cards.Count);
        var x = 0;
        for (var i = 0; i < cards.Count; i++)
        {
            var w = i == cards.Count - 1 ? width - x : cardWidth;
            cards[i].Bounds = new Rectangle(x, 0, Math.Max(1, w), Math.Max(1, height));
            x += w + ResultGap;
        }
        foreach (var entry in _entries)
            FitCardHeader(entry);
    }

    private static void FitCardHeader(EngineEntry entry)
    {
        var headerWidth = Math.Max(1, entry.Card.Bounds.Width - entry.Card.Padding.Horizontal);
        var titleW = ControlText.Measure(entry.Title.Text, entry.Title.Font).Width + entry.Title.Margin.Horizontal;
        var metaW = entry.Meta.Text.Length == 0
            ? 0
            : ControlText.Measure(entry.Meta.Text, entry.Meta.Font).Width + entry.Meta.Margin.Horizontal;
        var copyW = entry.Copy.PreferredLayoutSize().Width + entry.Copy.Margin.Horizontal;
        entry.Meta.Visible = metaW > 0 && titleW + metaW + copyW <= headerWidth + 0.5;
    }

    private static void ShowHint(EngineEntry entry, string text, Color color)
    {
        entry.Hint.Text = text;
        entry.Hint.ForeColor = color;
        entry.Hint.Visible = true;
        entry.Hint.BringToFront();
    }

    private static void ResetCard(EngineEntry entry)
    {
        entry.Box.ForeColor = TranslateUi.InkColor;
        entry.Box.Text = "";
        entry.Meta.Text = "";
        entry.Meta.Visible = false;
        entry.Copy.Enabled = false;
        entry.CopyTimer.Stop();
        entry.Copy.Text = Loc.T("Copy");
        entry.Failed = false;
        entry.LanguageName = "";
        ShowHint(entry, Loc.T("Translation appears here"), TranslateUi.PlaceholderColor);
    }

    private static void ShowEntryError(EngineEntry entry, string message)
    {
        entry.Failed = true;
        entry.LanguageName = "";
        entry.Meta.Text = "";
        entry.Meta.Visible = false;
        entry.Copy.Enabled = false;
        entry.Hint.Visible = false;
        entry.Box.ForeColor = TranslateUi.ErrorColor;
        entry.Box.Text = message;
        entry.Box.Select(0, 0);
    }

    private async Task TranslateAllAsync()
    {
        _autoTranslateTimer.Stop();
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            SetStatus(Loc.T("Enter text to translate first"), StatusKind.Hint);
            _input.Focus();
            return;
        }

        var checkedEntries = _entries.Where(e => e.Check.Checked).ToList();
        if (checkedEntries.Count == 0)
        {
            SetStatus(Loc.T("Select at least one translation engine"), StatusKind.Hint);
            return;
        }

        var target = _target.SelectedCode;
        var tasks = new Task[checkedEntries.Count];
        for (var i = 0; i < checkedEntries.Count; i++)
            tasks[i] = TranslateEntryAsync(checkedEntries[i], text, target);
        await Task.WhenAll(tasks);
    }

    private async Task TranslateEntryAsync(EngineEntry entry, string text, string target)
    {
        var previous = entry.Pending;
        var cts = new CancellationTokenSource();
        entry.Pending = cts;
        if (previous != null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        entry.Running = true;
        entry.Failed = false;
        entry.LanguageName = "";
        entry.Box.ForeColor = TranslateUi.InkColor;
        entry.Box.Text = "";
        entry.Meta.Text = "";
        entry.Meta.Visible = false;
        entry.Copy.Enabled = false;
        entry.CopyTimer.Stop();
        entry.Copy.Text = Loc.T("Copy");
        ShowHint(entry, Loc.T("Translating..."), TranslateUi.HintColor);
        RefreshOverallStatus();

        try
        {
            var outcome = await _client.TranslateAsync(text, entry.EngineId, target, cts.Token);
            if (!ReferenceEquals(entry.Pending, cts)) return;

            entry.Box.ForeColor = TranslateUi.InkColor;
            entry.Box.Text = outcome.Translation;
            entry.Box.Select(0, 0);
            var hasText = outcome.Translation.Length > 0;
            entry.Hint.Visible = !hasText;
            if (!hasText) ShowHint(entry, Loc.T("Translation appears here"), TranslateUi.PlaceholderColor);

            entry.Copy.Enabled = hasText;
            entry.LanguageName = TranslateProtocol.DisplayName(outcome.Target);
            entry.Meta.Text = entry.LanguageName;
            FitCardHeader(entry);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(entry.Pending, cts) && !cts.IsCancellationRequested)
                ShowEntryError(entry, Loc.T("The request timed out."));
        }
        catch (TranslateApiException ex)
        {
            TranslateAccess.NoteException(ex);
            if (ReferenceEquals(entry.Pending, cts)) ShowEntryError(entry, ex.Message);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(entry.Pending, cts))
                ShowEntryError(entry, Loc.F("Translation failed: {0}", ex.Message));
            AppLog.Warn($"Translate window: {entry.EngineId} failed ({ex.GetType().Name}).", ex);
        }
        finally
        {
            if (ReferenceEquals(entry.Pending, cts))
            {
                entry.Pending = null;
                entry.Running = false;
            }
            cts.Dispose();
            RefreshOverallStatus();
        }
    }

    private void RefreshOverallStatus()
    {
        if (IsDisposed) return;
        var active = _entries.Where(e => e.Check.Checked).ToList();
        var running = active.Count(e => e.Running);
        if (running > 0)
        {
            SetStatus(running > 1 ? Loc.F("Translating ({0} engines)…", running) : Loc.T("Translating..."), StatusKind.Busy);
            _go.Enabled = false;
            return;
        }

        _go.Enabled = _entries.Count > 0;
        if (active.Count == 0)
        {
            if (!_engineMessage.Visible) SetStatus("", StatusKind.Hint);
            return;
        }

        var failed = active.Count(e => e.Failed);
        var done = active.Where(e => !e.Failed && e.LanguageName.Length > 0).ToList();
        if (failed == 0 && done.Count > 0)
            SetStatus(Loc.F("Translated to {0}", done[0].LanguageName), StatusKind.Ok);
        else if (failed > 0 && done.Count == 0)
            SetStatus(Loc.T("Translation failed"), StatusKind.Error);
        else if (failed > 0)
            SetStatus(Loc.F("{0} engines failed", failed), StatusKind.Error);
        else
            SetStatus("", StatusKind.Hint);
    }

    private void SetStatus(string text, StatusKind kind)
    {
        _status.ForeColor = kind switch
        {
            StatusKind.Busy => TranslateUi.AccentColor,
            StatusKind.Ok => TranslateUi.OkColor,
            StatusKind.Error => TranslateUi.ErrorColor,
            _ => TranslateUi.HintColor,
        };
        _status.Text = text;
    }

    private enum StatusKind
    {
        Hint,
        Busy,
        Ok,
        Error,
    }

    private sealed class EngineEntry
    {
        public EngineEntry(string engineId, string serverName, CheckBox check, CardPanel card, Label title,
            TextBox box, Label hint, Label meta, RoundedButton copy, System.Windows.Forms.Timer copyTimer)
        {
            EngineId = engineId;
            ServerName = serverName;
            Check = check;
            Card = card;
            Title = title;
            Box = box;
            Hint = hint;
            Meta = meta;
            Copy = copy;
            CopyTimer = copyTimer;
        }

        public string EngineId { get; }
        public string ServerName { get; set; }
        public CheckBox Check { get; }
        public CardPanel Card { get; }
        public Label Title { get; }
        public TextBox Box { get; }
        public Label Hint { get; }
        public Label Meta { get; }
        public RoundedButton Copy { get; }
        public System.Windows.Forms.Timer CopyTimer { get; }
        public CancellationTokenSource? Pending { get; set; }
        public bool Running { get; set; }
        public bool Failed { get; set; }
        public string LanguageName { get; set; } = "";
    }

    /// <summary>One section per engine: its name, then the translation or the failure reason.</summary>
    internal static string FormatCompare(IReadOnlyList<TranslateResultItem> results)
    {
        var parts = new List<string>(results.Count);
        foreach (var item in results)
        {
            var name = TranslateEngines.NameOf(item.Engine, item.EngineName);
            if (name.Length == 0) name = item.Engine;
            var body = item.Ok ? item.Translation : $"{Loc.T("Failed")}: {item.ErrorMessage}";
            parts.Add($"{name}\n{body}");
        }
        return string.Join("\n\n", parts);
    }

    /// <summary>Status line after a single-engine translation, e.g. "Microsoft Translate (Azure) → English".</summary>
    internal static string ResultStatus(TranslateTextResult result)
    {
        var name = TranslateEngines.NameOf(result.Engine, result.EngineName);
        var target = LanguageName(result.Target);
        if (name.Length == 0) return "";
        return target.Length == 0 ? name : $"{name} → {target}";
    }

    internal static string LanguageName(string code)
    {
        if (string.IsNullOrEmpty(code)) return "";
        if (string.Equals(code, "zh", StringComparison.OrdinalIgnoreCase)) return "中文";
        if (string.Equals(code, "zh-Hant", StringComparison.OrdinalIgnoreCase)) return "繁體中文";
        if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase)) return "English";
        try
        {
            var name = CultureInfo.GetCultureInfo(code).NativeName;
            return string.IsNullOrEmpty(name) ? code : name;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }
}
