// Ported from reference/everything/src/cad/src/ui/blocks.js (AGPL-3.0-only):
// block library palette: a search box, a Create button, and a grid of block
// thumbnails; clicking one inserts it, the corner menu renames or deletes.
// Thumbnails are drawn by BkCad.Rendering.Preview (the reference's
// preview.js), and the same grid serves the Insert block chooser.

using BkCad.App.Chrome;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Editor.Panels;
using BkCad.Rendering;
using SkiaSharp;
using MenuItem = BkCad.App.Chrome.MenuItem;

namespace BkCad.App.Panels;

public sealed class BlockLibraryControl : UserControl
{
    private readonly BlockModel _model;
    private readonly Action _createBlock;
    private readonly Action<string> _insertBlock;

    private readonly TextBox _search = new();
    private readonly Label _empty = new();
    private readonly Panel _grid = new();
    private Button _createButton = null!;
    private readonly System.Windows.Forms.Timer _timer;
    private UiTheme _t = ThemeManager.Active;
    private string _sig = "";
    private int _gridWidth;
    private bool _building;

    private const string EmptyText =
        "This drawing has no blocks yet. Select objects and use Create block (B) to make one.";

    public BlockLibraryControl(BlockModel model, Action createBlock, Action<string> insertBlock)
    {
        _model = model;
        _createBlock = createBlock;
        _insertBlock = insertBlock;
        Dock = DockStyle.Fill;
        BackColor = _t.BgPanel;
        _timer = new System.Windows.Forms.Timer { Interval = 60 };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Rebuild();
        };

        var toolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _search.Width = (int)(180 * ChromeStyle.Scale(this));
        _search.Margin = new Padding(8, 6, 4, 6);
        _search.PlaceholderText = Loc.T("Search blocks");
        _search.BackColor = _t.BgInput;
        _search.ForeColor = _t.Fg;
        _search.TextChanged += (_, _) =>
        {
            if (_building) return;
            _model.Query = _search.Text.Trim();
            Rebuild();
        };
        toolbar.Controls.Add(_search, 0, 0);
        var create = new Button
        {
            Text = Loc.T("Create"),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(4, 6, 8, 6),
            Padding = new Padding(6, 1, 6, 1),
            BackColor = _t.BgElev,
            ForeColor = _t.Fg,
        };
        _createButton = create;
        create.FlatAppearance.BorderColor = _t.Border;
        create.FlatAppearance.MouseOverBackColor = _t.BgHover;
        create.Cursor = Cursors.Hand;
        create.Click += (_, _) => _createBlock();
        toolbar.Controls.Add(create, 1, 0);

        _empty.Text = Loc.T(EmptyText);
        _empty.Dock = DockStyle.Top;
        _empty.Height = (int)(64 * ChromeStyle.Scale(this));
        _empty.Padding = new Padding(16, 8, 16, 8);
        _empty.ForeColor = _t.FgMuted;
        _empty.Visible = false;

        _grid.Dock = DockStyle.Fill;
        _grid.AutoScroll = true;
        _grid.BackColor = _t.BgPanel;
        _grid.HandleCreated += (_, _) => NativeTheme.Scrollbars(_grid, _t.IsDark);
        _grid.SizeChanged += (_, _) =>
        {
            if (_grid.Width == _gridWidth) return;
            _timer.Stop();
            _timer.Start();
        };

        Controls.Add(_grid);
        Controls.Add(_empty);
        Controls.Add(toolbar);

        ThemeManager.Changed += OnThemeChanged;
        Loc.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        _search.PlaceholderText = Loc.T("Search blocks");
        _empty.Text = Loc.T(EmptyText);
        _createButton.Text = Loc.T("Create");
        RefreshPanel(force: true);
    }

    private void OnThemeChanged()
    {
        _t = ThemeManager.Active;
        BackColor = _t.BgPanel;
        _grid.BackColor = _t.BgPanel;
        _empty.ForeColor = _t.FgMuted;
        _search.BackColor = _t.BgInput;
        _search.ForeColor = _t.Fg;
        NativeTheme.Scrollbars(_grid, _t.IsDark);
        RefreshPanel(force: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ThemeManager.Changed -= OnThemeChanged;
            Loc.Changed -= OnLanguageChanged;
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Rebuild the grid when the drawing's block list (or the palette width) changed.</summary>
    public void RefreshPanel(bool force)
    {
        var d = _model.Drawing;
        var st = _model.Render();
        _empty.Visible = d != null && !st.HasBlocks;
        var sig = (d == null ? "" : string.Join("\n", st.Rows.Select(r => r.Name))) + "#" + _grid.ClientSize.Width;
        if (!force && sig == _sig) return;
        _sig = sig;
        Rebuild(st);
    }

    private void Rebuild(BlockPanelState? st = null)
    {
        if (_building) return;
        _building = true;
        try
        {
            st ??= _model.Render();
            _empty.Visible = _model.Drawing != null && !st.HasBlocks;
            var d = _model.Drawing;
            foreach (var c in _grid.Controls.Cast<Control>().ToList())
            {
                _grid.Controls.Remove(c);
                c.Dispose();
            }
            if (d == null) return;
            FillGrid(_grid, d, st.Rows, _t, showMore: true,
                insert: name => _insertBlock(name),
                more: (name, screenRect) => ShowItemMenu(name, screenRect), out _gridWidth);
        }
        finally
        {
            _building = false;
        }
    }

    private void ShowItemMenu(string name, Rectangle screenRect)
    {
        var owner = FindForm();
        if (owner == null) return;
        MenuPopup.ShowMenu(owner, new List<MenuItem>
        {
            new() { Label = "Insert", Icon = MenuIcon.FromName("block-insert"), Action = () => _insertBlock(name) },
            new() { Label = "Rename...", Action = () => RenameBlock(name) },
            new() { Label = "Delete", Icon = MenuIcon.FromName("trash"), Action = () => DeleteBlock(name) },
        }, screenRect);
    }

    private void RenameBlock(string name)
    {
        var v = PromptDialog.Show(this, "Rename block", "New name", name,
            s =>
            {
                var e = _model.RenameError(name, s);
                return e == null ? null : Loc.T(e);
            });
        if (v == null || v == name) return;
        _model.Rename(name, v);
        RefreshPanel(force: true);
    }

    private void DeleteBlock(string name)
    {
        var used = _model.Usage(name);
        if (used > 0)
        {
            MessageBox.Show(this,
                Loc.F("\"{0}\" is used {1} time{2}. Erase or explode those references first.",
                    name, used, used == 1 ? "" : "s"),
                Loc.T("Block in use"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var answer = MessageBox.Show(this, Loc.F("Delete the definition of \"{0}\"?", name), Loc.T("Delete block?"),
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        _model.Delete(name);
        RefreshPanel(force: true);
    }

    /// <summary>Lay cards out in the CSS-grid pattern (auto-fill, minmax 124px, 8px gaps).</summary>
    private static void FillGrid(Panel host, Drawing drawing, IReadOnlyList<BlockRow> rows, UiTheme t,
        bool showMore, Action<string> insert, Action<string, Rectangle>? more, out int laidWidth)
    {
        var s = ChromeStyle.Scale(host);
        var pad = (int)(8 * s);
        var gap = (int)(8 * s);
        var minW = (int)(124 * s);
        var cardH = (int)(118 * s);
        var w = host.ClientSize.Width;
        laidWidth = w;
        if (w <= 0) return;
        var cols = Math.Max(1, (w - pad * 2 + gap) / (minW + gap));
        var itemW = Math.Max(minW, (w - pad * 2 - gap * (cols - 1)) / cols);
        var x = pad;
        var y = pad;
        var col = 0;
        foreach (var row in rows)
        {
            var name = row.Name;
            var card = new BlockCard(drawing, row.Block, name, t, showMore,
                () => insert(name),
                more == null ? null : r => more(name, r))
            {
                Bounds = new Rectangle(x, y, itemW, cardH),
            };
            host.Controls.Add(card);
            col++;
            if (col >= cols)
            {
                col = 0;
                x = pad;
                y += cardH + gap;
            }
            else
            {
                x += itemW + gap;
            }
        }
    }

    /// <summary>The reference's blocks.choose(): pick a block to insert.</summary>
    public static string? Choose(IWin32Window owner, Drawing drawing)
    {
        using var dlg = new InsertBlockDialog(drawing);
        dlg.ShowDialog(owner);
        return dlg.Choice;
    }

    /// <summary>A grid card: thumbnail, name, and (in the palette) a corner menu button.</summary>
    private sealed class BlockCard : Control
    {
        private readonly Drawing _drawing;
        private readonly Block _block;
        private readonly string _name;
        private readonly UiTheme _t;
        private readonly bool _showMore;
        private readonly Action _insert;
        private readonly Action<Rectangle>? _more;
        private SKBitmap? _thumb;
        private Bitmap? _thumbImage;
        private int _thumbW;
        private int _thumbH;
        private bool _hot;
        private bool _hotMore;

        private const float Pad = 6;
        private const float Gap = 4;
        private const float ThumbH = 84;

        public BlockCard(Drawing drawing, Block block, string name, UiTheme t, bool showMore,
            Action insert, Action<Rectangle>? more)
        {
            _drawing = drawing;
            _block = block;
            _name = name;
            _t = t;
            _showMore = showMore;
            _insert = insert;
            _more = more;
            Text = name;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = t.BgInput;
        }

        private RectangleF MoreRect(float w) => new(w - 4 - 20, 4, 20, 20);

        protected override void OnPaint(PaintEventArgs e)
        {
            var s = ChromeStyle.BeginScale(e.Graphics, this);
            var g = e.Graphics;
            var w = Width / s;
            var h = Height / s;
            ChromeStyle.Box(g, new RectangleF(0.5f, 0.5f, w - 1, h - 1), 6, _t.BgInput,
                _hot ? _t.Accent : _t.Border);
            var thumbW = Math.Max(1f, w - Pad * 2);
            var bmp = EnsureThumb(thumbW, s);
            if (bmp != null) g.DrawImage(bmp, new RectangleF(Pad, Pad, thumbW, ThumbH));
            ChromeStyle.Text(g, _name, ChromeStyle.Ui(12), _t.Fg,
                new RectangleF(Pad, Pad + ThumbH + Gap, thumbW - (_showMore ? 18 : 0), 17));
            if (!_showMore) return;
            var mr = MoreRect(w);
            ChromeStyle.Fill(g, mr, 4, _hotMore ? _t.BgHover : _t.BgPanel);
            ChromeStyle.Icon(g, "more", new RectangleF(mr.X + 2, mr.Y + 2, 16, 16), _t.FgMuted);
        }

        private Bitmap? EnsureThumb(float cssWidth, float s)
        {
            var wpx = Math.Max(1, (int)Math.Round(cssWidth * s));
            var hpx = Math.Max(1, (int)Math.Round(ThumbH * s));
            if (_thumbImage != null && _thumbW == wpx && _thumbH == hpx) return _thumbImage;
            _thumbImage?.Dispose();
            _thumbImage = null;
            _thumb?.Dispose();
            _thumbW = wpx;
            _thumbH = hpx;
            _thumb = new SKBitmap(new SKImageInfo(wpx, hpx, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(_thumb))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(wpx / cssWidth, hpx / ThumbH);
                var fg = new Rgb(_t.Fg.R, _t.Fg.G, _t.Fg.B);
                try
                {
                    Preview.Draw(canvas, _drawing, _block.Entities, cssWidth, ThumbH, fg);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Block preview rendering failed.", ex);
                }
                canvas.Flush();
            }
            using var image = SKImage.FromBitmap(_thumb);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            using var decoded = Image.FromStream(ms);
            _thumbImage = new Bitmap(decoded);
            return _thumbImage;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var s = ChromeStyle.Scale(this);
            var wasHot = _hot;
            var wasMore = _hotMore;
            _hot = true;
            _hotMore = _showMore && MoreRect(Width / s).Contains(e.X / s, e.Y / s);
            if (wasHot != _hot || wasMore != _hotMore) Invalidate();
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hot = false;
            _hotMore = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var s = ChromeStyle.Scale(this);
            if (_showMore && _more != null && MoreRect(Width / s).Contains(e.X / s, e.Y / s))
            {
                var mr = MoreRect(Width / s);
                var screen = RectangleToScreen(Rectangle.Round(new RectangleF(
                    mr.X * s, mr.Y * s, mr.Width * s, mr.Height * s)));
                _more(screen);
                return;
            }
            _insert();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _thumb?.Dispose();
                _thumbImage?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>The Insert block chooser dialog (the reference's blocks.choose dialog).</summary>
    private sealed class InsertBlockDialog : ShellDialog
    {
        public string? Choice { get; private set; }

        public InsertBlockDialog(Drawing drawing) : base("Insert block", 640)
        {
            var s = ChromeStyle.Scale(this);
            var model = new BlockModel(() => drawing);
            var rows = model.Render().Rows;
            var host = new Panel
            {
                Width = (int)(604 * s),
                Height = (int)(340 * s),
                AutoScroll = true,
                BackColor = T.BgPanel,
            };
            host.HandleCreated += (_, _) => NativeTheme.Scrollbars(host, T.IsDark);
            FillGrid(host, drawing, rows, T, showMore: false, insert: name =>
            {
                Choice = name;
                DialogResult = DialogResult.OK;
                Close();
            }, more: null, out _);
            Add(host);
            Action("Cancel", primary: false);
        }
    }
}
