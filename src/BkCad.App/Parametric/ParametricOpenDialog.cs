// Open dialog, ported from reference/everything/src/parametric/src/app/fileops.ts
// (open) and app.css (.dialog.wide / .file-row / .file-item / .file-section).

using System.Globalization;
using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.Parametric.App;
using BkCad.Parametric.Platform;

namespace BkCad.App.Parametric;

internal sealed class ParametricOpenDialog : Form
{
    private const float HeadH = 50;
    private const float BtnH = 30;
    private const float FootPadTop = 10;
    private const float FootPadBottom = 14;
    private const float FootH = FootPadTop + BtnH + FootPadBottom;
    private const float RowH = 47;

    private sealed class Row
    {
        public FileEntry Entry = new();
        public string Name = "";
        public bool Cloud;
        public bool Shared;
        public bool ReadOnly;
        public string Meta = "";
        public float Y;
        public float H;
        public RectangleF Item;
        public RectangleF Delete;
        public bool HasDelete;
    }

    private readonly List<FileEntry> _entries;
    private readonly Action<Exception> _onDeleteError;
    private readonly string _cloudError;
    private readonly bool _cloudAvailable;
    private readonly bool _canBrowse;
    private readonly List<SharedPart> _shared = new();
    private bool _sharedLoading;
    private string? _sharedError;

    private readonly List<Row> _rows = new();
    private readonly List<(RectangleF Rect, string Value, string Label)> _footButtons = new();
    private RectangleF _closeRect;
    private float _w = 760;
    private float _bodyH = 100;
    private float _contentH;
    private float _maxScroll;
    private float _scrollY;
    private float _alertY = -1;
    private float _alertH;
    private float _emptyY = -1;
    private float _emptyH;
    private string _emptyText = "";
    private float _sharedHeadY = -1;
    private float _sharedNoteY = -1;
    private float _sharedNoteH;
    private string? _sharedNoteText;
    private string? _sharedNoteAlert;
    private int _selRow = -1;

    // Hit kinds for hover/press tracking.
    private const int HitNone = 0;
    private const int HitClose = 1;
    private const int HitFoot = 2;
    private const int HitItem = 3;
    private const int HitDelete = 4;
    private int _hoverKind;
    private int _hoverIndex = -1;
    private int _pressKind;
    private int _pressIndex = -1;

    private (string Action, FileEntry? Entry)? _result;

    private ParametricOpenDialog(List<FileEntry> entries, Action<Exception> onDeleteError, string? cloudError)
    {
        _entries = entries.ToList();
        _onDeleteError = onDeleteError;
        _cloudError = cloudError ?? "";
        _cloudAvailable = Puter.CloudAvailable();
        _canBrowse = _cloudAvailable && Puter.Sdk()?.Ui?.ShowOpenFilePicker != null;
        _sharedLoading = _cloudAvailable;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ParametricTheme.Color("--panel");
        Font = ChromeStyle.Ui(13);
    }

    public static (string Action, FileEntry? Entry)? Show(Form? owner, List<FileEntry> entries,
        Action<Exception> onDeleteError, string? cloudError = null)
    {
        using var dlg = new ParametricOpenDialog(entries, onDeleteError, cloudError);
        dlg.ShowDialog(owner);
        return dlg._result;
    }

    private static float WrappedHeight(Graphics g, string text, Font font, float width)
    {
        text = Loc.T(text);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
        sf.FormatFlags = 0;
        return g.MeasureString(text, font, (int)Math.Max(1, Math.Floor(width)), sf).Height;
    }

    private static string FormatLocalDate(double ms)
    {
        if (!(ms > 0) || !double.IsFinite(ms)) return "";
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime
                .ToString("M/d/yyyy, h:mm:ss tt", CultureInfo.InvariantCulture);
        }
        catch
        {
            return "";
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!_cloudAvailable)
        {
            Relayout();
            Invalidate();
            return;
        }
        try
        {
            var items = await Share.SharedWithMe();
            if (IsDisposed) return;
            _shared.Clear();
            if (items != null) _shared.AddRange(items);
            _sharedError = null;
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _sharedError = Puter.StorageError(ex);
        }
        _sharedLoading = false;
        Relayout();
        Invalidate();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    private void Relayout()
    {
        var s = ChromeStyle.Scale(this);
        var work = Screen.FromPoint(Owner != null
            ? new Point(Owner.Left + Owner.Width / 2, Owner.Top + Owner.Height / 2)
            : Cursor.Position).WorkingArea;
        var maxCssW = work.Width / s - 32;
        _w = Math.Max(320f, Math.Min(760f, maxCssW));

        using var g = CreateGraphics();
        LayoutBody(g);

        var chromeH = HeadH + FootH;
        var maxBody = Math.Max(60f, work.Height / s - 32 - chromeH);
        _bodyH = Math.Max(60f, Math.Min(_contentH + 28, maxBody));
        _maxScroll = Math.Max(0, _contentH + 28 - _bodyH);
        _scrollY = Math.Clamp(_scrollY, 0, _maxScroll);

        LayoutChrome(g);

        var wPx = (int)Math.Round(_w * s);
        var hPx = (int)Math.Round((HeadH + _bodyH + FootH) * s);
        ClientSize = new Size(wPx, hPx);
        Place();
        using (var path = ChromeStyle.Round(new RectangleF(0, 0, Width, Height), 8 * s))
            Region = new Region(path);
        Invalidate();
    }

    private void Place()
    {
        var screen = Screen.FromPoint(Owner != null
            ? new Point(Owner.Left + Owner.Width / 2, Owner.Top + Owner.Height / 2)
            : Cursor.Position).WorkingArea;
        var b = Owner != null ? Owner.Bounds : screen;
        var x = b.X + (b.Width - Width) / 2;
        var y = b.Y + (b.Height - Height) / 2;
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - Width));
        y = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height));
        Location = new Point(x, y);
    }

    private void LayoutChrome(Graphics g)
    {
        _closeRect = new RectangleF(_w - 12 - 28, (HeadH - 28) / 2, 28, 28);
        _footButtons.Clear();
        var font = ChromeStyle.Ui(13);
        var top = HeadH + _bodyH + FootPadTop;
        var leftX = 16f;
        var rightX = _w - 16f;
        void AddLeft(string label, string value)
        {
            var bw = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width) + 26;
            _footButtons.Add((new RectangleF(leftX, top, bw, BtnH), value, label));
            leftX += bw + 8;
        }
        AddLeft("From device...", "device");
        if (_canBrowse) AddLeft("Browse Puter...", "browse");
        {
            const string label = "Cancel";
            var bw = (float)Math.Ceiling(ChromeStyle.Measure(g, label, font).Width) + 26;
            rightX -= bw;
            _footButtons.Add((new RectangleF(rightX, top, bw, BtnH), "cancel", label));
        }
    }

    private void LayoutBody(Graphics g)
    {
        _rows.Clear();
        var fullW = _w - 32;
        var y = 0f;
        var nameFont = ChromeStyle.Ui(13);
        var metaFont = ChromeStyle.Ui(11);

        if (_cloudError.Length > 0)
        {
            _alertY = y;
            _alertH = (float)Math.Ceiling(WrappedHeight(g, $"Your cloud parts could not be listed: {_cloudError}", nameFont, fullW));
            y += _alertH;
        }
        else
        {
            _alertY = -1;
            _alertH = 0;
        }

        if (_entries.Count == 0)
        {
            _emptyY = y;
            _emptyText = _cloudError.Length > 0
                ? "No parts saved in this browser."
                : _cloudAvailable
                    ? "No saved parts yet."
                    : "No parts saved in this browser yet. Sign in to Puter to keep parts in your cloud storage.";
            _emptyH = (float)Math.Ceiling(WrappedHeight(g, _emptyText, nameFont, fullW));
            y += _emptyH;
        }
        else
        {
            _emptyY = -1;
            for (var i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                var meta = Files.LocationLabel(e.Location) + "  " + FormatLocalDate(e.Modified);
                var row = new Row
                {
                    Entry = e,
                    Name = e.Name,
                    Cloud = e.Location.Type == "cloud",
                    Meta = meta,
                    Y = y,
                    H = RowH,
                    HasDelete = true,
                    Item = new RectangleF(0, y, fullW - 2 - 32, RowH),
                    Delete = new RectangleF(fullW - 32, y + (RowH - 32) / 2, 32, 32),
                };
                _rows.Add(row);
                y += RowH + (i < _entries.Count - 1 ? 2 : 0);
            }
        }

        if (_cloudAvailable)
        {
            if (y > 0) y += 14;
            _sharedHeadY = y;
            y += 17 + 4;
            if (_sharedLoading)
            {
                _sharedNoteY = y;
                _sharedNoteAlert = null;
                _sharedNoteText = "Loading...";
                _sharedNoteH = (float)Math.Ceiling(WrappedHeight(g, _sharedNoteText, ChromeStyle.Ui(12), fullW));
                y += _sharedNoteH;
            }
            else if (_sharedError != null)
            {
                _sharedNoteY = y;
                _sharedNoteText = null;
                _sharedNoteAlert = $"Could not load the parts shared with you: {_sharedError}";
                _sharedNoteH = (float)Math.Ceiling(WrappedHeight(g, _sharedNoteAlert, nameFont, fullW));
                y += _sharedNoteH;
            }
            else if (_shared.Count == 0)
            {
                _sharedNoteY = y;
                _sharedNoteAlert = null;
                _sharedNoteText = "Nothing has been shared with you yet.";
                _sharedNoteH = (float)Math.Ceiling(WrappedHeight(g, _sharedNoteText, ChromeStyle.Ui(12), fullW));
                y += _sharedNoteH;
            }
            else
            {
                _sharedNoteY = -1;
                _sharedNoteText = null;
                _sharedNoteAlert = null;
                for (var i = 0; i < _shared.Count; i++)
                {
                    var sp = _shared[i];
                    var readOnly = sp.Mode == "read";
                    var metaParts = new List<string>();
                    if (!string.IsNullOrEmpty(sp.Owner)) metaParts.Add("From " + sp.Owner);
                    metaParts.Add(readOnly ? "View only" : "Can edit");
                    var when = FormatLocalDate(sp.Modified);
                    if (when.Length > 0) metaParts.Add(when);
                    var row = new Row
                    {
                        Entry = new FileEntry
                        {
                            Name = sp.Name,
                            Location = sp.Location,
                            Modified = sp.Modified,
                            Size = sp.Size,
                        },
                        Name = sp.Name,
                        Cloud = true,
                        Shared = true,
                        ReadOnly = readOnly,
                        Meta = string.Join(" " + (char)0xB7 + " ", metaParts),
                        Y = y,
                        H = RowH,
                        HasDelete = false,
                        Item = new RectangleF(0, y, fullW, RowH),
                    };
                    _rows.Add(row);
                    y += RowH + (i < _shared.Count - 1 ? 2 : 0);
                }
            }
        }
        else
        {
            _sharedHeadY = -1;
            _sharedNoteY = -1;
            _sharedNoteText = null;
            _sharedNoteAlert = null;
        }

        _contentH = y;
        if (_selRow >= _rows.Count) _selRow = _rows.Count - 1;
    }

    // ---- geometry in view (CSS) coordinates ----

    private RectangleF ViewRect(RectangleF content) =>
        new(16 + content.X, HeadH + 14 + content.Y - _scrollY, content.Width, content.Height);

    private RectangleF BodyContent(float contentY, float h) =>
        new(16, HeadH + 14 + contentY - _scrollY, _w - 32, h);

    private void HitTest(PointF p, out int kind, out int index)
    {
        kind = HitNone;
        index = -1;
        if (_closeRect.Contains(p))
        {
            kind = HitClose;
            return;
        }
        for (var i = 0; i < _footButtons.Count; i++)
        {
            if (_footButtons[i].Rect.Contains(p))
            {
                kind = HitFoot;
                index = i;
                return;
            }
        }
        if (p.Y < HeadH || p.Y > HeadH + _bodyH) return;
        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            var row = _rows[i];
            if (row.HasDelete && ViewRect(row.Delete).Contains(p))
            {
                kind = HitDelete;
                index = i;
                return;
            }
            if (ViewRect(row.Item).Contains(p))
            {
                kind = HitItem;
                index = i;
                return;
            }
        }
    }

    private void UpdateHover(PointF p)
    {
        HitTest(p, out var kind, out var index);
        if (kind != _hoverKind || index != _hoverIndex)
        {
            _hoverKind = kind;
            _hoverIndex = index;
            Cursor = kind == HitNone ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }
        else
        {
            Cursor = kind == HitNone ? Cursors.Default : Cursors.Hand;
        }
    }

    private static PointF Css(Control c, MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(c);
        return new PointF(e.X / s, e.Y / s);
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var g = e.Graphics;
        var w = Width / s;
        var h = Height / s;
        using (var bg = new SolidBrush(ParametricTheme.Color("--panel"))) g.FillRectangle(bg, 0, 0, w, h);
        using (var pen = new Pen(ParametricTheme.Color("--border-strong")))
            g.DrawRectangle(pen, 0.5f, 0.5f, w - 1, h - 1);

        // Head.
        ChromeStyle.Text(g, "Open", ChromeStyle.Ui(16, bold: true), ParametricTheme.Color("--text"),
            new RectangleF(16, 0, w - 16 - 12 - 28 - 8 - 16, HeadH));
        if (_hoverKind == HitClose) ChromeStyle.Fill(g, _closeRect, 3, ParametricTheme.Color("--hover"));
        ChromeStyle.Icon(g, "para:close", new RectangleF(_closeRect.X + 5, _closeRect.Y + 5, 18, 18),
            ParametricTheme.Color(_hoverKind == HitClose ? "--text" : "--text-2"));
        using (var pen = new Pen(ParametricTheme.Color("--border")))
            g.DrawLine(pen, 0, HeadH - 0.5f, w, HeadH - 0.5f);

        // Body (clipped to the scrolling viewport).
        var bodyTop = HeadH;
        var state = g.Save();
        g.SetClip(new RectangleF(0, bodyTop, w, _bodyH));
        PaintBody(g);
        g.Restore(state);

        // Footer.
        var footTop = HeadH + _bodyH;
        using (var pen = new Pen(ParametricTheme.Color("--border")))
            g.DrawLine(pen, 0, footTop - 0.5f, w, footTop - 0.5f);
        var btnFont = ChromeStyle.Ui(13);
        for (var i = 0; i < _footButtons.Count; i++)
        {
            var (rect, _, label) = _footButtons[i];
            var hot = (_hoverKind == HitFoot && _hoverIndex == i) || (_pressKind == HitFoot && _pressIndex == i);
            ChromeStyle.Box(g, rect, 5, ParametricTheme.Color(hot ? "--hover" : "--panel"), ParametricTheme.Color("--border-strong"));
            ChromeStyle.Text(g, label, btnFont, ParametricTheme.Color("--text"), rect, StringAlignment.Center);
        }

        // Scrollbar thumb when the body scrolls.
        if (_maxScroll > 0)
        {
            var trackH = _bodyH - 8;
            var thumbH = Math.Max(24, trackH * (_bodyH / (_contentH + 28)));
            var thumbY = bodyTop + 4 + (trackH - thumbH) * (_scrollY / _maxScroll);
            ChromeStyle.Fill(g, new RectangleF(w - 10, thumbY, 6, thumbH), 3, ParametricTheme.Color("--border-strong"));
        }
    }

    private void PaintBody(Graphics g)
    {
        var nameFont = ChromeStyle.Ui(13);
        var metaFont = ChromeStyle.Ui(11);
        var pFont = ChromeStyle.Ui(13);

        if (_alertY >= 0)
        {
            ChromeStyle.Text(g, $"Your cloud parts could not be listed: {_cloudError}", pFont, ParametricTheme.Color("--text-2"),
                BodyContent(_alertY, _alertH + 1), StringAlignment.Near, wrap: true, ellipsis: false);
        }
        if (_emptyY >= 0)
        {
            ChromeStyle.Text(g, _emptyText, pFont, ParametricTheme.Color("--text-2"),
                BodyContent(_emptyY, _emptyH + 1), StringAlignment.Near, wrap: true, ellipsis: false);
        }
        if (_sharedHeadY >= 0)
        {
            var hr = BodyContent(_sharedHeadY, 17);
            ChromeStyle.Text(g, "Shared with me", ChromeStyle.Ui(12, bold: true), ParametricTheme.Color("--text-2"), hr);
        }
        if (_sharedNoteY >= 0)
        {
            var nr = BodyContent(_sharedNoteY, _sharedNoteH + 1);
            if (_sharedNoteAlert != null)
                ChromeStyle.Text(g, _sharedNoteAlert, pFont, ParametricTheme.Color("--text-2"), nr, StringAlignment.Near, wrap: true, ellipsis: false);
            else
                ChromeStyle.Text(g, _sharedNoteText ?? "", ChromeStyle.Ui(12), ParametricTheme.Color("--text-2"), nr, StringAlignment.Near, wrap: true, ellipsis: false);
        }

        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var item = ViewRect(row.Item);
            if (item.Bottom < HeadH || item.Y > HeadH + _bodyH) continue;
            var itemHot = (_hoverKind == HitItem && _hoverIndex == i) || _selRow == i;
            if (itemHot) ChromeStyle.Fill(g, item, 5, ParametricTheme.Color("--hover"));
            var iconName = row.Shared ? "users" : row.Cloud ? "cloud" : "device";
            var iconColor = row.Shared ? "--text-3" : row.Cloud ? "--accent" : "--text-3";
            ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon(iconName),
                new RectangleF(item.X + 9, item.Y + (item.Height - 18) / 2, 18, 18), ParametricTheme.Color(iconColor));
            var tx = item.X + 35;
            var tw = Math.Max(10, item.Right - 1 - 8 - tx);
            ChromeStyle.Text(g, row.Name, nameFont, ParametricTheme.Color("--text"),
                new RectangleF(tx, item.Y + 7, tw, 18));
            ChromeStyle.Text(g, row.Meta, metaFont, ParametricTheme.Color(itemHot ? "--text-2" : "--text-3"),
                new RectangleF(tx, item.Y + 25, tw, 15));
            if (row.HasDelete)
            {
                var del = ViewRect(row.Delete);
                var delHot = _hoverKind == HitDelete && _hoverIndex == i;
                if (delHot) ChromeStyle.Fill(g, del, 3, ParametricTheme.Color("--hover"));
                ChromeStyle.Icon(g, ParametricWorkspace.ParaIcon("trash"),
                    new RectangleF(del.X + (del.Width - 16) / 2, del.Y + (del.Height - 16) / 2, 16, 16),
                    ParametricTheme.Color(delHot ? "--text" : "--text-2"));
            }
        }
    }

    // ---- keyboard and pointer ----

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var code = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        if (code == Keys.Escape)
        {
            Finish(null);
            return true;
        }
        if (ctrl || alt) return base.ProcessCmdKey(ref msg, keyData);
        if (code is Keys.Down or Keys.Up)
        {
            if (_rows.Count > 0)
            {
                var dir = code == Keys.Down ? 1 : -1;
                _selRow = Math.Clamp(_selRow < 0 ? (dir > 0 ? 0 : _rows.Count - 1) : _selRow + dir, 0, _rows.Count - 1);
                EnsureRowVisible();
                Invalidate();
            }
            return true;
        }
        if (code == Keys.Return)
        {
            var target = _hoverKind == HitItem ? _hoverIndex : _selRow;
            if (target >= 0 && target < _rows.Count) ChooseRow(target);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void EnsureRowVisible()
    {
        if (_selRow < 0 || _selRow >= _rows.Count) return;
        var r = _rows[_selRow];
        var top = 14 + r.Y;
        var bottom = top + r.H;
        if (top - _scrollY < 0) _scrollY = top;
        else if (bottom - _scrollY > _bodyH) _scrollY = bottom - _bodyH;
        _scrollY = Math.Clamp(_scrollY, 0, _maxScroll);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdateHover(Css(this, e));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverKind != HitNone)
        {
            _hoverKind = HitNone;
            _hoverIndex = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        HitTest(Css(this, e), out _pressKind, out _pressIndex);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = Css(this, e);
        if (e.Button == MouseButtons.Right)
        {
            HitTest(p, out var rk, out var ri);
            if (rk == HitItem && ri >= 0 && _rows[ri].HasDelete) _ = RemoveRowAsync(ri);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        HitTest(p, out var kind, out var index);
        var pk = _pressKind;
        var pi = _pressIndex;
        _pressKind = HitNone;
        _pressIndex = -1;
        if (kind != pk || index != pi || kind == HitNone) return;
        switch (kind)
        {
            case HitClose:
                Finish(null);
                break;
            case HitFoot:
                if (index >= 0 && index < _footButtons.Count) Finish(_footButtons[index].Value);
                break;
            case HitItem:
                _selRow = index;
                ChooseRow(index);
                break;
            case HitDelete:
                _ = RemoveRowAsync(index);
                break;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_maxScroll <= 0) return;
        var next = Math.Clamp(_scrollY - Math.Sign(e.Delta) * 48f, 0f, _maxScroll);
        if (next == _scrollY) return;
        _scrollY = next;
        _hoverKind = HitNone;
        _hoverIndex = -1;
        Invalidate();
    }

    private void ChooseRow(int index)
    {
        if (index < 0 || index >= _rows.Count) return;
        var row = _rows[index];
        if (row.Shared) Finish(row.ReadOnly ? "shared-readonly" : "open", row.Entry);
        else Finish("open", row.Entry);
    }

    private async Task RemoveRowAsync(int index)
    {
        if (index < 0 || index >= _rows.Count) return;
        var entry = _rows[index].Entry;
        var cloud = entry.Location.Type == "cloud";
        var message = $"Delete \"{entry.Name}\"? " + (cloud ? "It will be moved to your Puter Trash." : "This cannot be undone.");
        if (!ParaDialog.Confirm(this, "Delete part", message, "Delete", danger: true)) return;
        try
        {
            await Files.DeletePart(entry.Location);
        }
        catch (Exception ex)
        {
            _onDeleteError(ex);
            return;
        }
        if (IsDisposed) return;
        _entries.Remove(entry);
        _selRow = -1;
        Relayout();
    }

    private void Finish(string? action, FileEntry? entry = null)
    {
        _result = action == null ? null : (action, entry);
        DialogResult = DialogResult.OK;
        Close();
    }
}
