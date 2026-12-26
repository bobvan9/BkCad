// Host list of the REMOTE workspace: own hosts connect directly with the
// permanent password, other ERP users' hosts ask the person in front of the
// target PC to accept. IT administrators can edit name, note and the remote
// control switch. Custom painted to match the ribbon/title chrome.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Remote;

internal sealed class RemoteHostListControl : Control
{
    private const float PadX = 20f;
    private const float HeaderH = 64f;
    private const float RowH = 68f;
    private const float RowGap = 8f;
    private const float SectionH = 34f;
    private const float ScrollW = 8f;
    private const float BannerH = 44f;
    private const float ButtonH = 28f;
    private const float NasTileH = 44f;
    private const float NasTileGap = 8f;
    private const float NasMinTileW = 190f;
    private const float NasBannerH = 34f;
    private const float MaxHostCardW = 760f;
    private const float ColumnGap = 24f;
    private const float TwoColumnMinW = 880f;
    private const float LeftColumnRatio = 0.58f;
    private const float LeftColumnMinW = 480f;
    private const float LeftColumnMaxW = 900f;

    private enum Part { None, Connect, Edit, Visibility, Retry, NasRetry }

    private sealed class RowLayout
    {
        public RemoteHostRowDto Row = null!;
        public RectangleF Card;
        public RectangleF Connect;
        public RectangleF Edit;
        public RectangleF Visibility;
        public bool HasConnect;
        public bool HasEdit;
        public bool HasVisibility;
        public bool IsLocal;
    }

    private sealed class NasTileLayout
    {
        public RemoteNasFolderDto Folder = null!;
        public RectangleF Card;
    }

    private sealed class SectionLayout
    {
        public string Title = "";
        public RectangleF Header;
        public string Empty = "";
        public RectangleF EmptyRect;
        public readonly List<RowLayout> Rows = new();
    }

    private readonly record struct LayoutColumns(float CardW, float HostW, float RightX, float RightW, bool Split);

    private IReadOnlyList<RemoteHostRowDto> _hosts = Array.Empty<RemoteHostRowDto>();
    private IReadOnlyList<RemoteNasFolderDto> _nasFolders = Array.Empty<RemoteNasFolderDto>();
    private string _localRustDeskId = "";
    private bool _isAdmin;
    private bool _loading;
    private bool _nasLoading = true;
    private bool _signedOut;
    private string _error = "";
    private string _nasError = "";
    private string _emptyText = "No remote hosts found.";
    private float _scroll;
    private float _maxScroll;
    private float _contentHeight;
    private float _contentTop;
    private float _contentBottom;
    private RectangleF _retryRect = RectangleF.Empty;
    private RectangleF _thumbRect = RectangleF.Empty;
    private RectangleF _trackRect = RectangleF.Empty;
    private RectangleF _nasHeaderRect = RectangleF.Empty;
    private RectangleF _nasInfoRect = RectangleF.Empty;
    private RectangleF _nasErrorRect = RectangleF.Empty;
    private RectangleF _nasRetryRect = RectangleF.Empty;
    private string _nasTitle = "";
    private string _nasInfoText = "";
    private float _dragStartY;
    private float _dragStartScroll;
    private bool _thumbDrag;
    private readonly List<SectionLayout> _sections = new();
    private readonly List<RowLayout> _rows = new();
    private readonly List<NasTileLayout> _nasTiles = new();
    private RemoteHostRowDto? _hotRow;
    private RemoteNasFolderDto? _hotNas;
    private Part _hotPart = Part.None;
    private bool _retryHot;
    private bool _nasRetryHot;

    public event Action? RefreshRequested;
    public event Action<RemoteHostRowDto>? ConnectRequested;
    public event Action<RemoteHostRowDto>? EditRequested;
    public event Action<RemoteHostRowDto>? VisibilityRequested;
    public event Action<RemoteNasFolderDto>? NasFolderRequested;

    public RemoteHostListControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = Loc.T("Remote hosts");
    }

    public void SetHosts(IReadOnlyList<RemoteHostRowDto> hosts, bool isAdmin, string localRustDeskId = "")
    {
        _hosts = hosts;
        _localRustDeskId = localRustDeskId.Trim();
        _isAdmin = isAdmin;
        _hotRow = null;
        _hotPart = Part.None;
        _retryHot = false;
        Invalidate();
    }

    public void SetSignedOut(bool signedOut)
    {
        _signedOut = signedOut;
        _hotRow = null;
        _hotPart = Part.None;
        _retryHot = false;
        _nasRetryHot = false;
        Invalidate();
    }

    public void SetNas(IReadOnlyList<RemoteNasFolderDto> folders, bool loading, string error)
    {
        _nasFolders = folders;
        _nasLoading = loading;
        _nasError = error ?? "";
        _hotNas = null;
        _nasRetryHot = false;
        Invalidate();
    }

    internal static bool IsLocalHost(RemoteHostRowDto row, string? localRustDeskId)
    {
        string local = (localRustDeskId ?? "").Trim();
        return local.Length > 0 &&
               string.Equals(row.RustDeskId.Trim(), local, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool CanConnect(RemoteHostRowDto row) => row.CanControl && row.Online;

    public void SetState(bool loading, string error, string? emptyText = null)
    {
        _loading = loading;
        _error = error;
        if (!string.IsNullOrEmpty(emptyText)) _emptyText = emptyText!;
        if (_error.Length == 0) _retryHot = false;
        Invalidate();
    }

    private static PointF CssPoint(Point p, float s) => new(p.X / s, p.Y / s);

    private static LayoutColumns MeasureColumns(float w)
    {
        float cardW = Math.Max(140f, w - PadX * 2f - ScrollW - 4f);
        if (cardW < TwoColumnMinW)
            return new LayoutColumns(cardW, Math.Min(cardW, MaxHostCardW), PadX, cardW, false);
        float hostW = Math.Clamp(cardW * LeftColumnRatio, LeftColumnMinW, LeftColumnMaxW);
        return new LayoutColumns(cardW, hostW, PadX + hostW + ColumnGap, cardW - hostW - ColumnGap, true);
    }

    private static float TextTop(string error, IReadOnlyList<RemoteHostRowDto> hosts) =>
        HeaderH + (error.Length > 0 && hosts.Count > 0 ? BannerH : 0f);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = ChromeStyle.BeginScale(g, this);
        var t = ModuleTheme.Ui(ModuleKind.Remote);
        float w = Width / s;
        float h = Height / s;
        using (var bg = new SolidBrush(t.BgApp)) g.FillRectangle(bg, 0, 0, w, h);

        PaintHeader(g, t, w);
        using (var pen = new Pen(t.Border)) g.DrawLine(pen, 0, HeaderH - 0.5f, w, HeaderH - 0.5f);

        _retryRect = RectangleF.Empty;
        _nasRetryRect = RectangleF.Empty;
        _nasHeaderRect = RectangleF.Empty;
        _nasInfoRect = RectangleF.Empty;
        _nasErrorRect = RectangleF.Empty;
        _nasTitle = "";
        _nasInfoText = "";
        _thumbRect = RectangleF.Empty;
        _trackRect = RectangleF.Empty;
        _sections.Clear();
        _rows.Clear();
        _nasTiles.Clear();
        _maxScroll = 0;
        _contentTop = 0;
        _contentBottom = 0;

        float bodyTop = HeaderH;
        float bodyH = Math.Max(0, h - bodyTop);
        if (_signedOut)
        {
            ChromeStyle.Text(g, Loc.T(ErpSessionUi.SignInHintKey), ChromeStyle.Ui(13f), t.FgMuted,
                new RectangleF(PadX, bodyTop, w - PadX * 2, bodyH), StringAlignment.Center, wrap: true);
            return;
        }
        if (_loading && _hosts.Count == 0)
        {
            ChromeStyle.Text(g, "Loading hosts...", ChromeStyle.Ui(13f), t.FgMuted,
                new RectangleF(PadX, bodyTop, w - PadX * 2, bodyH), StringAlignment.Center, wrap: true);
            return;
        }
        if (_error.Length > 0 && _hosts.Count == 0)
        {
            PaintErrorState(g, t, w, bodyTop, bodyH);
            return;
        }

        float contentTop = TextTop(_error, _hosts);
        var cols = MeasureColumns(w);
        if (_error.Length > 0)
        {
            var banner = new RectangleF(PadX, bodyTop + 7f, Math.Max(140f, cols.HostW), 30f);
            PaintBanner(g, t, banner);
        }
        float contentH = Math.Max(10f, h - contentTop);
        _contentTop = contentTop;
        _contentBottom = contentTop + contentH;
        BuildLayout(g, cols, contentTop, contentH);

        var state = g.Save();
        g.SetClip(new RectangleF(0, contentTop, w, contentH), CombineMode.Intersect);
        foreach (var section in _sections)
        {
            if (section.Title.Length > 0)
                ChromeStyle.Text(g, section.Title, ChromeStyle.Ui(12.5f, bold: true), t.FgMuted, section.Header);
            if (section.Rows.Count == 0)
            {
                if (section.Empty.Length > 0)
                    ChromeStyle.Text(g, section.Empty, ChromeStyle.Ui(12.5f), t.FgFaint, section.EmptyRect);
                continue;
            }
            foreach (var row in section.Rows) PaintRow(g, t, row);
        }
        PaintNas(g, t);
        g.Restore(state);

        PaintScrollbar(g, t, w, contentTop, contentH);
    }

    private void PaintHeader(UiGraphics g, UiTheme t, float w)
    {
        var titleFont = ChromeStyle.Ui(15f, bold: true);
        ChromeStyle.Text(g, "Remote assistance", titleFont, t.Fg, new RectangleF(PadX, 12f, w - PadX * 2, 24f));
        if (_isAdmin)
        {
            var chipFont = ChromeStyle.Ui(11f, bold: true);
            string chip = Loc.T("IT administrator");
            float cw = ChromeStyle.Measure(g, chip, chipFont).Width + 14f;
            float titleRight = PadX + ChromeStyle.Measure(g, "Remote assistance", titleFont).Width;
            var chipRect = new RectangleF(titleRight + 10f, 14f, cw, 20f);
            if (chipRect.Right <= w - PadX)
            {
                ChromeStyle.Fill(g, chipRect, 10f, ChromeStyle.Mixed(t.BgApp, t.Accent, t.IsDark ? 0.30f : 0.16f));
                ChromeStyle.Text(g, chip, chipFont, t.AccentText, chipRect, StringAlignment.Center);
            }
        }
        ChromeStyle.Text(g, "Control your own hosts directly; other users' hosts need their approval on the target PC.",
            ChromeStyle.Ui(12f), t.FgMuted, new RectangleF(PadX, 38f, w - PadX * 2, 18f));
    }

    private void PaintErrorState(UiGraphics g, UiTheme t, float w, float bodyTop, float bodyH)
    {
        float midY = bodyTop + bodyH * 0.40f;
        ChromeStyle.Text(g, _error, ChromeStyle.Ui(13f), t.Danger,
            new RectangleF(PadX, Math.Max(bodyTop, midY - 48f), w - PadX * 2, 64f), StringAlignment.Center,
            wrap: true, ellipsis: false);
        var font = ChromeStyle.Ui(12.5f, bold: true);
        float bw = Math.Max(84f, ChromeStyle.Measure(g, "Retry", font).Width + 32f);
        _retryRect = new RectangleF((w - bw) / 2f, midY + 26f, bw, 30f);
        ChromeStyle.Fill(g, _retryRect, 6f,
            _retryHot ? ChromeStyle.Mixed(t.Accent, t.Fg, 0.14f) : t.Accent);
        ChromeStyle.Text(g, "Retry", font, t.AccentFg, _retryRect, StringAlignment.Center);
    }

    private void PaintBanner(UiGraphics g, UiTheme t, RectangleF r)
    {
        ChromeStyle.Box(g, r, 6f,
            ChromeStyle.Mixed(t.BgElev, t.Danger, t.IsDark ? 0.22f : 0.09f),
            ChromeStyle.Mixed(t.Border, t.Danger, 0.35f));
        float retryW = Math.Max(60f, ChromeStyle.Measure(g, "Retry", ChromeStyle.Ui(12f)).Width + 22f);
        _retryRect = new RectangleF(r.Right - 8f - retryW, r.Y + 4f, retryW, r.Height - 8f);
        ChromeStyle.Box(g, _retryRect, 5f, _retryHot ? t.BgHover : t.BgElev, t.Border);
        ChromeStyle.Text(g, "Retry", ChromeStyle.Ui(12f), t.Fg, _retryRect, StringAlignment.Center);
        ChromeStyle.Text(g, _error, ChromeStyle.Ui(12f), t.Danger,
            new RectangleF(r.X + 12f, r.Y, Math.Max(0, _retryRect.X - r.X - 20f), r.Height));
    }

    private void PaintNas(UiGraphics g, UiTheme t)
    {
        if (_nasTitle.Length > 0)
            ChromeStyle.Text(g, _nasTitle, ChromeStyle.Ui(12.5f, bold: true), t.FgMuted, _nasHeaderRect);
        if (!_nasErrorRect.IsEmpty) PaintNasBanner(g, t, _nasErrorRect);
        if (_nasInfoText.Length > 0)
            ChromeStyle.Text(g, _nasInfoText, ChromeStyle.Ui(12.5f), t.FgFaint, _nasInfoRect);
        foreach (var tile in _nasTiles) PaintNasTile(g, t, tile);
    }

    private void PaintNasBanner(UiGraphics g, UiTheme t, RectangleF r)
    {
        ChromeStyle.Box(g, r, 6f,
            ChromeStyle.Mixed(t.BgElev, t.Danger, t.IsDark ? 0.22f : 0.09f),
            ChromeStyle.Mixed(t.Border, t.Danger, 0.35f));
        float retryW = Math.Max(60f, ChromeStyle.Measure(g, "Retry", ChromeStyle.Ui(12f)).Width + 22f);
        _nasRetryRect = new RectangleF(r.Right - 8f - retryW, r.Y + 4f, retryW, r.Height - 8f);
        ChromeStyle.Box(g, _nasRetryRect, 5f, _nasRetryHot ? t.BgHover : t.BgElev, t.Border);
        ChromeStyle.Text(g, "Retry", ChromeStyle.Ui(12f), t.Fg, _nasRetryRect, StringAlignment.Center);
        ChromeStyle.Text(g, _nasError, ChromeStyle.Ui(12f), t.Danger,
            new RectangleF(r.X + 12f, r.Y, Math.Max(0, _nasRetryRect.X - r.X - 20f), r.Height));
    }

    private void PaintNasTile(UiGraphics g, UiTheme t, NasTileLayout tile)
    {
        bool hot = ReferenceEquals(_hotNas, tile.Folder);
        ChromeStyle.Box(g, tile.Card, 8f, hot ? t.BgHover : t.BgElev, hot ? t.BorderStrong : t.Border);
        const float icon = 20f;
        var iconRect = new RectangleF(tile.Card.X + 12f, tile.Card.Y + (tile.Card.Height - icon) / 2f, icon, icon);
        ChromeStyle.Icon(g, "folder", iconRect, t.Accent);
        float textX = iconRect.Right + 9f;
        ChromeStyle.Text(g, tile.Folder.Name, ChromeStyle.Ui(13f), t.Fg,
            new RectangleF(textX, tile.Card.Y, Math.Max(0, tile.Card.Right - 10f - textX), tile.Card.Height));
    }

    private void BuildLayout(UiGraphics? g, LayoutColumns cols, float contentTop, float contentH)
    {
        _sections.Clear();
        _rows.Clear();
        _nasTiles.Clear();
        _nasHeaderRect = RectangleF.Empty;
        _nasInfoRect = RectangleF.Empty;
        _nasErrorRect = RectangleF.Empty;
        _nasTitle = "";
        _nasInfoText = "";
        float top = contentTop - _scroll;
        float y = top;
        if (_hosts.Count > 0)
        {
            var own = new List<RemoteHostRowDto>();
            var others = new List<RemoteHostRowDto>();
            foreach (var host in _hosts) (host.IsOwn ? own : others).Add(host);
            y = AddSection(g, y, cols.HostW, Loc.F("My hosts ({0})", own.Count), own);
            y += 10f;
            y = AddSection(g, y, cols.HostW, Loc.F("Other users' hosts ({0})", others.Count), others);
        }
        else
        {
            var empty = new SectionLayout
            {
                Title = "",
                Header = RectangleF.Empty,
                Empty = _emptyText,
                EmptyRect = new RectangleF(PadX + 2f, y + 14f, cols.HostW - 4f, 20f),
            };
            _sections.Add(empty);
            y += 48f;
        }
        float nasY;
        if (cols.Split)
        {
            nasY = LayoutNas(g, top, cols.RightX, cols.RightW);
        }
        else
        {
            y += 10f;
            nasY = LayoutNas(g, y, PadX, cols.CardW);
        }

        _contentHeight = Math.Max(0f, Math.Max(y, nasY) - top);
        _maxScroll = Math.Max(0f, _contentHeight - contentH);
        if (_scroll > _maxScroll) _scroll = _maxScroll;
        if (_scroll < 0) _scroll = 0;
    }

    private float LayoutNas(UiGraphics? g, float y, float x, float colW)
    {
        _nasTitle = _nasLoading && _nasFolders.Count == 0
            ? Loc.T("NAS folders")
            : Loc.F("NAS folders ({0})", _nasFolders.Count);
        _nasHeaderRect = new RectangleF(x + 2f, y + 10f, colW - 4f, 20f);
        y += SectionH;
        if (_nasError.Length > 0)
        {
            _nasErrorRect = new RectangleF(x, y, colW, NasBannerH);
            y += NasBannerH + 8f;
        }
        if (_nasFolders.Count == 0)
        {
            if (_nasLoading) _nasInfoText = Loc.T("Loading NAS folders...");
            else if (_nasError.Length == 0) _nasInfoText = Loc.T("No accessible NAS folders.");
            if (_nasInfoText.Length > 0)
            {
                _nasInfoRect = new RectangleF(x + 2f, y + 2f, colW - 4f, 20f);
                y += 28f;
            }
            return y;
        }
        int cols = Math.Max(1, (int)Math.Floor((colW + NasTileGap) / (NasMinTileW + NasTileGap)));
        float tileW = (colW - NasTileGap * (cols - 1)) / cols;
        for (int i = 0; i < _nasFolders.Count; i++)
        {
            int col = i % cols;
            int row = i / cols;
            var card = new RectangleF(x + col * (tileW + NasTileGap), y + row * (NasTileH + NasTileGap), tileW, NasTileH);
            _nasTiles.Add(new NasTileLayout { Folder = _nasFolders[i], Card = card });
        }
        int rows = (_nasFolders.Count + cols - 1) / cols;
        return y + rows * NasTileH + (rows - 1) * NasTileGap;
    }

    private float AddSection(UiGraphics? g, float y, float cardW, string title, List<RemoteHostRowDto> rows)
    {
        var section = new SectionLayout
        {
            Title = title,
            Header = new RectangleF(PadX + 2f, y + 10f, cardW - 4f, 20f),
        };
        y += SectionH;
        if (rows.Count == 0)
        {
            section.Empty = "No hosts.";
            section.EmptyRect = new RectangleF(PadX + 2f, y + 2f, cardW - 4f, 20f);
            y += 28f;
        }
        else
        {
            var connectFont = ChromeStyle.Ui(12.5f, bold: true);
            float connectW = Math.Max(76f, 28f + ChromeStyle.Measure(g, "Connect", connectFont).Width);
            var buttonFont = ChromeStyle.Ui(12.5f);
            float editW = 20f + ChromeStyle.Measure(g, "Edit", buttonFont).Width;
            foreach (var row in rows)
            {
                var card = new RectangleF(PadX, y, cardW, RowH);
                float btnY = card.Y + (RowH - ButtonH) / 2f;
                bool isLocal = IsLocalHost(row, _localRustDeskId);
                bool hasConnect = !isLocal;
                var connect = hasConnect
                    ? new RectangleF(card.Right - 14f - connectW, btnY, connectW, ButtonH)
                    : RectangleF.Empty;
                bool hasEdit = _isAdmin;
                float editRight = hasConnect ? connect.X - 8f : card.Right - 14f;
                var edit = hasEdit ? new RectangleF(editRight - editW, btnY, editW, ButtonH) : RectangleF.Empty;
                bool hasVisibility = row.IsOwn;
                float visibilityRight = hasEdit ? edit.X - 8f : editRight;
                float visibilityW = 20f + ChromeStyle.Measure(g, row.Hidden ? "Show" : "Hide", buttonFont).Width;
                var visibility = hasVisibility
                    ? new RectangleF(visibilityRight - visibilityW, btnY, visibilityW, ButtonH)
                    : RectangleF.Empty;
                var layout = new RowLayout
                {
                    Row = row, Card = card, Connect = connect, Edit = edit, Visibility = visibility,
                    HasConnect = hasConnect, HasEdit = hasEdit, HasVisibility = hasVisibility, IsLocal = isLocal,
                };
                section.Rows.Add(layout);
                _rows.Add(layout);
                y += RowH + RowGap;
            }
            y -= RowGap;
        }
        _sections.Add(section);
        return y;
    }

    private void PaintRow(UiGraphics g, UiTheme t, RowLayout layout)
    {
        var row = layout.Row;
        bool hot = ReferenceEquals(_hotRow, row);
        bool canConnect = CanConnect(row);
        bool connectHot = hot && _hotPart == Part.Connect && canConnect;
        bool editHot = hot && _hotPart == Part.Edit;
        bool visibilityHot = hot && _hotPart == Part.Visibility;
        ChromeStyle.Box(g, layout.Card, 8f, hot ? t.BgHover : t.BgElev, hot ? t.BorderStrong : t.Border);

        var card = layout.Card;
        bool hasNote = row.Note.Length > 0;
        float nameY = card.Y + (hasNote ? 8f : 13f);
        float line2Y = nameY + 21f;
        float noteY = line2Y + 18f;

        var statusFont = ChromeStyle.Ui(12f, bold: true);
        string statusText = row.Online ? "online" : "offline";
        float statusWidth = ChromeStyle.Measure(g, statusText, statusFont).Width;
        ChromeStyle.Text(g, statusText, statusFont, row.Online ? t.Success : t.FgMuted,
            new RectangleF(card.X + 15f, nameY, statusWidth + 2f, 20f));

        float xName = card.X + 15f + statusWidth + 10f;
        float textRight = card.Right - 14f;
        if (layout.HasConnect) textRight = layout.Connect.X - 10f;
        if (layout.HasEdit) textRight = layout.Edit.X - 10f;
        if (layout.HasVisibility) textRight = layout.Visibility.X - 10f;
        var nameFont = ChromeStyle.Ui(13.5f, bold: true);
        float nameAvailable = Math.Max(40f, textRight - xName);
        ChromeStyle.Text(g, row.Name, nameFont, t.Fg, new RectangleF(xName, nameY, nameAvailable, 20f));
        float nameW = Math.Min(nameAvailable, ChromeStyle.Measure(g, row.Name, nameFont).Width);
        float chipX = xName + nameW + 8f;
        var chipFont = ChromeStyle.Ui(11f);
        const float chipH = 18f;
        float chipY = nameY + 1f;
        var warnFill = ChromeStyle.Mixed(t.BgElev, t.Warning, t.IsDark ? 0.26f : 0.15f);
        if (layout.IsLocal)
        {
            chipX = PaintChip(g, "This PC", chipX, chipY, chipH, textRight, chipFont,
                ChromeStyle.Mixed(t.BgElev, t.Accent, t.IsDark ? 0.26f : 0.13f), t.AccentText) + 6f;
        }
        if (row.IsFixed)
        {
            chipX = PaintChip(g, "Fixed", chipX, chipY, chipH, textRight, chipFont,
                ChromeStyle.Mixed(t.BgElev, t.Success, t.IsDark ? 0.24f : 0.14f), t.Success) + 6f;
        }
        if (row.Locked)
        {
            chipX = PaintChip(g, "Locked", chipX, chipY, chipH, textRight, chipFont,
                warnFill, t.Warning) + 6f;
        }
        if (!row.IsWindows)
        {
            string label = row.PlatformLabel.Length > 0
                ? Loc.F("{0} · not controllable", row.PlatformLabel)
                : Loc.T("Not controllable");
            chipX = PaintChip(g, label, chipX, chipY, chipH, textRight, chipFont, warnFill, t.Warning) + 6f;
        }
        else if (!row.RemoteEnabled)
        {
            chipX = PaintChip(g, "Remote control off", chipX, chipY, chipH, textRight, chipFont, warnFill,
                t.Warning) + 6f;
        }
        if (row.IsOwn && row.Hidden)
        {
            PaintChip(g, "Hidden from others", chipX, chipY, chipH, textRight, chipFont,
                ChromeStyle.Mixed(t.BgElev, t.Accent, t.IsDark ? 0.26f : 0.13f), t.AccentText);
        }

        var parts = new List<string> { Loc.F("ID {0}", row.RustDeskId) };
        if (row.ComputerName.Length > 0 &&
            !string.Equals(row.ComputerName, row.Name, StringComparison.OrdinalIgnoreCase))
            parts.Add(row.ComputerName);
        if (!row.IsOwn && row.OwnerUsername.Length > 0) parts.Add(Loc.F("Owner: {0}", row.OwnerUsername));
        if (!row.Online && row.LastSeenAt is { } seen)
            parts.Add(Loc.F("Last seen {0}", seen.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        ChromeStyle.Text(g, string.Join(" · ", parts), ChromeStyle.Ui(12f), t.FgMuted,
            new RectangleF(xName, line2Y, Math.Max(0, textRight - xName), 17f));
        if (hasNote)
            ChromeStyle.Text(g, row.Note, ChromeStyle.Ui(12f), t.FgFaint,
                new RectangleF(xName, noteY, Math.Max(0, textRight - xName), 17f));

        if (layout.HasVisibility)
        {
            ChromeStyle.Box(g, layout.Visibility, 6f, visibilityHot ? t.BgActive : t.BgPanel,
                visibilityHot ? t.BorderStrong : t.Border);
            ChromeStyle.Text(g, row.Hidden ? "Show" : "Hide", ChromeStyle.Ui(12.5f), t.Fg, layout.Visibility,
                StringAlignment.Center);
        }
        if (layout.HasEdit)
        {
            ChromeStyle.Box(g, layout.Edit, 6f, editHot ? t.BgActive : t.BgPanel,
                editHot ? t.BorderStrong : t.Border);
            ChromeStyle.Text(g, "Edit", ChromeStyle.Ui(12.5f), t.Fg, layout.Edit, StringAlignment.Center);
        }
        if (layout.HasConnect)
        {
            if (canConnect)
            {
                ChromeStyle.Fill(g, layout.Connect, 6f,
                    connectHot ? ChromeStyle.Mixed(t.Accent, t.Fg, 0.14f) : t.Accent);
                ChromeStyle.Text(g, "Connect", ChromeStyle.Ui(12.5f, bold: true), t.AccentFg, layout.Connect,
                    StringAlignment.Center);
            }
            else
            {
                ChromeStyle.Box(g, layout.Connect, 6f, t.BgHover, t.Border);
                ChromeStyle.Text(g, "Connect", ChromeStyle.Ui(12.5f), t.FgFaint, layout.Connect, StringAlignment.Center);
            }
        }
    }

    private static float PaintChip(UiGraphics g, string text, float x, float y, float h, float maxRight, Font font,
        Color fill, Color ink)
    {
        string label = Loc.T(text);
        float cw = ChromeStyle.Measure(g, label, font).Width + 14f;
        if (x + cw > maxRight) return x;
        var rect = new RectangleF(x, y, cw, h);
        ChromeStyle.Fill(g, rect, h / 2f, fill);
        ChromeStyle.Text(g, label, font, ink, rect, StringAlignment.Center);
        return x + cw;
    }

    private void PaintScrollbar(UiGraphics g, UiTheme t, float w, float contentTop, float contentH)
    {
        if (_maxScroll <= 0 || contentH <= 0) return;
        _trackRect = new RectangleF(w - ScrollW - 4f, contentTop + 4f, ScrollW, Math.Max(10f, contentH - 8f));
        float total = Math.Max(1f, _contentHeight);
        float thumbH = Math.Min(_trackRect.Height,
            Math.Max(28f, _trackRect.Height * Math.Min(1f, contentH / total)));
        float usable = Math.Max(0f, _trackRect.Height - thumbH);
        float frac = _maxScroll > 0 ? Math.Clamp(_scroll / _maxScroll, 0f, 1f) : 0f;
        _thumbRect = new RectangleF(_trackRect.X + 1f, _trackRect.Y + usable * frac, ScrollW - 2f, thumbH);
        ChromeStyle.Fill(g, _thumbRect, 3f, t.BorderStrong);
    }

    private bool InContent(PointF p) => p.Y >= _contentTop && p.Y <= _contentBottom;

    private (RowLayout? Row, Part Part) HitTest(PointF p)
    {
        if (!_retryRect.IsEmpty && _retryRect.Contains(p)) return (null, Part.Retry);
        if (!_nasRetryRect.IsEmpty && _nasRetryRect.Contains(p) && InContent(p)) return (null, Part.NasRetry);
        if (InContent(p))
        {
            foreach (var row in _rows)
            {
                if (!row.Card.Contains(p)) continue;
                if (row.HasConnect && row.Connect.Contains(p)) return (row, Part.Connect);
                if (row.HasEdit && row.Edit.Contains(p)) return (row, Part.Edit);
                if (row.HasVisibility && row.Visibility.Contains(p)) return (row, Part.Visibility);
                return (row, Part.None);
            }
        }
        return (null, Part.None);
    }

    private NasTileLayout? HitTestNas(PointF p)
    {
        if (!InContent(p)) return null;
        foreach (var tile in _nasTiles)
            if (tile.Card.Contains(p)) return tile;
        return null;
    }

    private bool TryScrollbarDown(PointF p)
    {
        if (_maxScroll <= 0 || _thumbRect.IsEmpty || !_trackRect.Contains(p)) return false;
        if (p.Y < _thumbRect.Top || p.Y > _thumbRect.Bottom)
        {
            float usable = Math.Max(0f, _trackRect.Height - _thumbRect.Height);
            float frac = usable > 0
                ? Math.Clamp((p.Y - _trackRect.Y - _thumbRect.Height / 2f) / usable, 0f, 1f)
                : 0f;
            _scroll = frac * _maxScroll;
            Invalidate();
        }
        _dragStartScroll = _scroll;
        _dragStartY = p.Y;
        _thumbDrag = true;
        Capture = true;
        return true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        var p = CssPoint(e.Location, ChromeStyle.Scale(this));
        if (TryScrollbarDown(p)) return;
        var (row, part) = HitTest(p);
        if (part == Part.NasRetry)
        {
            RefreshRequested?.Invoke();
            return;
        }
        var tile = HitTestNas(p);
        if (tile != null)
        {
            NasFolderRequested?.Invoke(tile.Folder);
            return;
        }
        switch (part)
        {
            case Part.Retry:
                RefreshRequested?.Invoke();
                break;
            case Part.Connect:
                if (row != null && row.HasConnect && CanConnect(row.Row)) ConnectRequested?.Invoke(row.Row);
                break;
            case Part.Edit:
                if (row != null) EditRequested?.Invoke(row.Row);
                break;
            case Part.Visibility:
                if (row != null && row.HasVisibility) VisibilityRequested?.Invoke(row.Row);
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = CssPoint(e.Location, ChromeStyle.Scale(this));
        if (_thumbDrag)
        {
            float usable = Math.Max(0f, _trackRect.Height - _thumbRect.Height);
            if (usable > 0 && _maxScroll > 0)
                _scroll = Math.Clamp(_dragStartScroll + (p.Y - _dragStartY) * (_maxScroll / usable), 0f, _maxScroll);
            Invalidate();
            return;
        }
        var (row, part) = HitTest(p);
        var tile = part == Part.None ? HitTestNas(p) : null;
        var rowRef = row?.Row;
        bool retryHot = part == Part.Retry;
        bool nasRetryHot = part == Part.NasRetry;
        bool changed = !ReferenceEquals(rowRef, _hotRow) || part != _hotPart ||
                       !ReferenceEquals(tile?.Folder, _hotNas) || retryHot != _retryHot ||
                       nasRetryHot != _nasRetryHot;
        _hotRow = rowRef;
        _hotPart = part;
        _hotNas = tile?.Folder;
        _retryHot = retryHot;
        _nasRetryHot = nasRetryHot;
        if (changed) Invalidate();
        bool hand = part is Part.Retry or Part.NasRetry or Part.Edit or Part.Visibility || tile != null ||
                    (part == Part.Connect && rowRef != null && CanConnect(rowRef));
        Cursor = hand ? Cursors.Hand : Cursors.Default;
        TipSpec? tip = null;
        if (part == Part.Retry)
            tip = new TipSpec(Loc.T("Retry"), Loc.T("Load the host list again."));
        else if (part == Part.NasRetry)
            tip = new TipSpec(Loc.T("Retry"), Loc.T("Reload the NAS folder list."));
        else if (tile != null)
            tip = new TipSpec(tile.Folder.Name, Loc.T("Open this NAS folder in File Explorer."));
        else if (rowRef != null && part == Part.Edit)
            tip = new TipSpec(Loc.T("Edit host"), Loc.T("Rename, annotate or turn remote control on or off."));
        else if (rowRef != null && part == Part.Visibility)
            tip = rowRef.Hidden
                ? new TipSpec(Loc.T("Show"), Loc.T("Show this host to other ERP users."))
                : new TipSpec(Loc.T("Hide"), Loc.T("Hide this host from other ERP users."));
        else if (rowRef != null && part == Part.Connect)
        {
            if (!rowRef.CanControl)
                tip = new TipSpec(Loc.T("Connect"),
                    Loc.T(rowRef.IsWindows
                        ? "Remote control is turned off for this host."
                        : "This host cannot be controlled."));
            else if (!rowRef.Online)
                tip = new TipSpec(Loc.T("Connect"), Loc.T("This host is offline."));
            else
                tip = new TipSpec(Loc.T("Connect"),
                    Loc.T(rowRef.IsOwn
                        ? "Open a remote desktop session to this host."
                        : "Open a remote desktop session. The user at this host must accept the connection."));
        }
        Tooltips.Hover(this, tip, PointToScreen(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hotRow != null || _hotNas != null || _hotPart != Part.None || _retryHot || _nasRetryHot)
        {
            _hotRow = null;
            _hotNas = null;
            _hotPart = Part.None;
            _retryHot = false;
            _nasRetryHot = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        Tooltips.Hide();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_thumbDrag && e.Button == MouseButtons.Left)
        {
            _thumbDrag = false;
            Capture = false;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_maxScroll <= 0) return;
        _scroll = Math.Clamp(_scroll - Math.Sign(e.Delta) * RowH * 1.5f, 0f, _maxScroll);
        Invalidate();
    }
}
