// Start screen, ported from reference/everything/src/parametric/src/app/start.ts
// and app.css (.start / .start-card): logo, primary actions, recent parts and
// the footer.

using BkCad.App.Chrome;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.App;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    private sealed class StartCardControl : Control
    {
        private sealed class StartHit
        {
            public RectangleF Rect;
            public string Kind = "action";
            public Action? Run;
            public RecentPart? Recent;
        }

        private readonly ThreeDWorkspace _ws;
        private readonly List<StartHit> _hits = new();
        private int _hoverIdx = -1;
        private int _downIdx = -1;
        private int _focusIdx;
        private float _scroll;
        private float _maxScroll;

        public StartCardControl(ThreeDWorkspace ws)
        {
            _ws = ws;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = Loc.T("Start");
        }

        public void ShowCard()
        {
            _scroll = 0;
            _hoverIdx = -1;
            _downIdx = -1;
            _focusIdx = 0;
            Visible = true;
            BringToFront();
            Invalidate();
            if (IsHandleCreated) Focus();
            _ws.Invalidate();
        }

        public void HideCard()
        {
            if (!Visible) return;
            var hadFocus = Focused || ContainsFocus;
            Visible = false;
            _hits.Clear();
            _hoverIdx = -1;
            _downIdx = -1;
            if (hadFocus) _ws.FocusViewport();
        }

        internal bool HandleKey(Keys keyData)
        {
            var code = keyData & Keys.KeyCode;
            var ctrl = (keyData & Keys.Control) != 0;
            var alt = (keyData & Keys.Alt) != 0;
            var shift = (keyData & Keys.Shift) != 0;
            if (code == Keys.Escape)
            {
                HideCard();
                return true;
            }
            if (ctrl || alt) return false;
            if (code is Keys.Return or Keys.Space)
            {
                RunHit(_focusIdx);
                return true;
            }
            if (code is Keys.Down or Keys.Right || (code == Keys.Tab && !shift))
            {
                MoveFocus(1);
                return true;
            }
            if (code is Keys.Up or Keys.Left || (code == Keys.Tab && shift))
            {
                MoveFocus(-1);
                return true;
            }
            return false;
        }

        private void MoveFocus(int dir)
        {
            EnsureLayout();
            if (_hits.Count == 0) return;
            _focusIdx = ((_focusIdx + dir) % _hits.Count + _hits.Count) % _hits.Count;
            Invalidate();
        }

        private async Task OpenRecentAsync(RecentPart recent)
        {
            await _ws.OpenLocationAsync(recent.Location, recent.Name);
            if (IsDisposed || !Visible) return;
            EnsureLayout();
            if (!Files.RecentParts().Any(x => Files.SameLocation(x.Location, recent.Location))) _focusIdx = 0;
            if (_focusIdx >= _hits.Count) _focusIdx = Math.Max(0, _hits.Count - 1);
            Invalidate();
        }

        private void RunHit(int i)
        {
            EnsureLayout();
            if (i < 0 || i >= _hits.Count) return;
            var hit = _hits[i];
            switch (hit.Kind)
            {
                case "recent":
                    if (hit.Recent != null) _ = OpenRecentAsync(hit.Recent);
                    break;
                default:
                    hit.Run?.Invoke();
                    break;
            }
        }

        private void EnsureLayout()
        {
            using var g = CreateGraphics();
            var s = ChromeStyle.Scale(this);
            LayoutBuild(g, ClientSize.Width / s, ClientSize.Height / s, false);
        }

        private int HitIndexAt(PointF p)
        {
            for (var i = 0; i < _hits.Count; i++)
                if (_hits[i].Rect.Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var s = ChromeStyle.BeginScale(e.Graphics, this);
            var g = e.Graphics;
            var w = ClientSize.Width / s;
            var h = ClientSize.Height / s;
            using (var bg = new SolidBrush(ThreeDTheme.Color("--viewport"))) g.FillRectangle(bg, 0, 0, w, h);
            LayoutBuild(g, w, h, true);
        }

        private void LayoutBuild(Graphics g, float w, float h, bool paint)
        {
            _hits.Clear();
            var draws = paint ? new List<Action<Graphics>>() : null;
            void D(Action<Graphics> draw) => draws?.Add(draw);

            const float pad = 20f;
            const float innerPad = 22f;
            var cardW = Math.Min(720f, Math.Max(120f, w - pad * 2));
            var cardX = (w - cardW) / 2f;
            var innerW = cardW - innerPad * 2;
            var x = cardX + innerPad;
            var y = innerPad;

            // h1: logo + "3D".
            {
                var ry = y;
                D(g2 =>
                {
                    ChromeStyle.Fill(g2, new RectangleF(x, ry, 32, 32), 7, ThreeDTheme.Color("--accent"));
                    ChromeStyle.Icon(g2, ThreeDIcon("part"), new RectangleF(x + 5, ry + 5, 22, 22), ThreeDTheme.Color("--accent-text"));
                    ChromeStyle.Text(g2, "3D", ChromeStyle.Ui(20, bold: true), ThreeDTheme.Color("--text"),
                        new RectangleF(x + 42, ry, innerW - 42, 32));
                });
                y += 32 + 8;
            }

            // .sub (flex gap 18, margin-top -10).
            {
                const string subText = "Import, view, measure and export 3D parts.";
                var subFont = ChromeStyle.Ui(13);
                var subH = (float)Math.Ceiling(WrapHeight(g, subText, subFont, innerW));
                var ry = y;
                D(g2 => ChromeStyle.Text(g2, subText, subFont, ThreeDTheme.Color("--text-2"),
                    new RectangleF(x, ry, innerW, subH + 1), StringAlignment.Near, wrap: true, ellipsis: false));
                y += subH + 18;
            }

            // Primary actions.
            var actions = new (string Icon, string Title, string Desc, Action Run)[]
            {
                (ThreeDIcon("open"), "Open",
                    "Open a part saved on this computer",
                    () => { HideCard(); _ = _ws.OpenAsync(); }),
                (ThreeDIcon("upload"), "Open from device", "Open a part file, or a STEP, IGES, SolidWorks, Parasolid or STL file",
                    () => { HideCard(); _ = _ws.OpenFromDeviceAsync(); }),
            };
            y = LayoutActions(g, x, y, innerW, actions, paint, D) + 18;

            // Recent parts (at most six).
            var recents = Files.RecentParts().Take(6).ToList();
            if (recents.Count > 0)
            {
                y = LayoutSectionHeading(x, y, innerW, "RECENT", D);
                var rFont = ChromeStyle.Ui(13);
                var mFont = ChromeStyle.Ui(11);
                foreach (var r in recents)
                {
                    var rr = new RectangleF(x, y, innerW, 47);
                    var idx = _hits.Count;
                    D(g2 =>
                    {
                        var hot = _hoverIdx == idx;
                        if (hot) ChromeStyle.Fill(g2, rr, 5, ThreeDTheme.Color("--hover"));
                        ChromeStyle.Icon(g2, ThreeDIcon("device"),
                            new RectangleF(rr.X + 9, rr.Y + (47 - 16) / 2, 16, 16), ThreeDTheme.Color("--text"));
                        var tx = rr.X + 33;
                        var tw = Math.Max(10, rr.Width - 42);
                        ChromeStyle.Text(g2, r.Name, rFont, ThreeDTheme.Color("--text"),
                            new RectangleF(tx, rr.Y + 7, tw, 18));
                        ChromeStyle.Text(g2, Files.LocationLabel(r.Location), mFont,
                            ThreeDTheme.Color(hot ? "--text-2" : "--text-3"),
                            new RectangleF(tx, rr.Y + 25, tw, 15));
                    });
                    _hits.Add(new StartHit { Rect = rr, Kind = "recent", Recent = r });
                    y += 47 + 2;
                }
                y -= 2;
                y += 18;
            }

            // Footer: .start-foot (wrap, gap 10, align center, fs 12).
            var footFont = ChromeStyle.Ui(12);
            var fx = x;
            var fy = y;
            var lineH = 0f;
            var lineStart = true;
            void Wrap(float itemW, float itemH)
            {
                if (!lineStart && fx + itemW > x + innerW)
                {
                    fx = x;
                    fy += lineH + 10;
                    lineH = 0;
                    lineStart = true;
                }
                if (itemH > lineH) lineH = itemH;
            }

            {
                const string note = "Parts you save stay on this computer.";
                var noteBoxW = Math.Min((float)Math.Ceiling(ChromeStyle.Measure(g, note, footFont).Width), innerW);
                var noteH = (float)Math.Ceiling(WrapHeight(g, note, footFont, noteBoxW));
                Wrap(noteBoxW, noteH);
                var ry = fy;
                var rx = fx;
                D(g2 => ChromeStyle.Text(g2, note, footFont, ThreeDTheme.Color("--text-3"),
                    new RectangleF(rx, ry, noteBoxW, noteH + 1), StringAlignment.Near, wrap: true, ellipsis: false));
                fx += noteBoxW + 10;
                lineStart = false;
            }

            var contentH = fy + lineH + innerPad;
            var cardH = contentH;
            var totalH = cardH + pad * 2;
            _maxScroll = Math.Max(0, totalH - h);
            _scroll = Math.Clamp(_scroll, 0, _maxScroll);
            var cardY = totalH <= h ? (h - cardH) / 2f : pad - _scroll;
            if (_focusIdx >= _hits.Count) _focusIdx = Math.Max(0, _hits.Count - 1);
            if (_focusIdx < 0) _focusIdx = 0;

            foreach (var hit in _hits)
                hit.Rect = new RectangleF(hit.Rect.X, hit.Rect.Y + cardY, hit.Rect.Width, hit.Rect.Height);

            if (!paint || draws == null) return;
            var card = new RectangleF(cardX, cardY, cardW, cardH);
            ChromeStyle.Box(g, card, 8, ThreeDTheme.Color("--panel"), ThreeDTheme.Color("--border"));
            var state = g.Save();
            g.TranslateTransform(0, cardY);
            foreach (var draw in draws) draw(g);
            g.Restore(state);
        }

        private static float LayoutSectionHeading(float x, float y, float innerW, string text, Action<Action<Graphics>>? D)
        {
            const float hh = 17f;
            var ry = y;
            D?.Invoke(g2 => ChromeStyle.Text(g2, text, ChromeStyle.Ui(12, bold: true), ThreeDTheme.Color("--text-3"),
                new RectangleF(x, ry, innerW, hh)));
            return y + hh + 8;
        }

        private float LayoutActions(Graphics g, float x, float y, float innerW,
            (string Icon, string Title, string Desc, Action Run)[] items, bool paint, Action<Action<Graphics>>? D)
        {
            if (items.Length == 0) return y;
            var tracks = Math.Max(1, (int)Math.Floor((innerW + 10.0) / 160.0));
            var cols = Math.Min(tracks, items.Length);
            var cellW = (innerW - (cols - 1) * 10f) / cols;
            var tFont = ChromeStyle.Ui(13, bold: true);
            var dFont = ChromeStyle.Ui(12);
            var gy = y;
            for (var start = 0; start < items.Length; start += cols)
            {
                var count = Math.Min(cols, items.Length - start);
                var titleH = new float[count];
                var descH = new float[count];
                var rowH = 84f;
                for (var k = 0; k < count; k++)
                {
                    var it = items[start + k];
                    titleH[k] = (float)Math.Ceiling(WrapHeight(g, it.Title, tFont, cellW - 26));
                    descH[k] = (float)Math.Ceiling(WrapHeight(g, it.Desc, dFont, cellW - 26));
                    rowH = Math.Max(rowH, 62f + titleH[k] + descH[k]);
                }
                for (var k = 0; k < count; k++)
                {
                    var it = items[start + k];
                    var rect = new RectangleF(x + k * (cellW + 10f), gy, cellW, rowH);
                    var idx = _hits.Count;
                    var th = titleH[k];
                    var dh = descH[k];
                    if (paint)
                    {
                        var cell = rect;
                        var icon = it.Icon;
                        var title = it.Title;
                        var desc = it.Desc;
                        D?.Invoke(g2 =>
                        {
                            var state = g2.Save();
                            g2.SetClip(cell, System.Drawing.Drawing2D.CombineMode.Intersect);
                            var hot = _hoverIdx == idx || (_focusIdx == idx && Focused);
                            ChromeStyle.Box(g2, cell, 5,
                                ThreeDTheme.Color(hot ? "--accent-weak" : "--panel-2"),
                                ThreeDTheme.Color(hot ? "--accent-border" : "--border"));
                            ChromeStyle.Icon(g2, icon, new RectangleF(cell.X + 13, cell.Y + 13, 24, 24),
                                ThreeDTheme.Color("--accent"));
                            var ty = cell.Y + 43;
                            ChromeStyle.Text(g2, title, tFont, ThreeDTheme.Color("--text"),
                                new RectangleF(cell.X + 13, ty, cellW - 26, th + 1), StringAlignment.Near, wrap: true, ellipsis: false);
                            ChromeStyle.Text(g2, desc, dFont, ThreeDTheme.Color("--text-2"),
                                new RectangleF(cell.X + 13, ty + th + 6, cellW - 26, dh + 1), StringAlignment.Near, wrap: true, ellipsis: false);
                            g2.Restore(state);
                            if (_focusIdx == idx && Focused)
                                ChromeStyle.Stroke(g2, new RectangleF(cell.X - 3, cell.Y - 3, cell.Width + 6, cell.Height + 6), 6,
                                    ThreeDTheme.Color("--focus"), 2);
                        });
                    }
                    _hits.Add(new StartHit { Rect = rect, Kind = "action", Run = it.Run });
                }
                gy += rowH + 10;
            }
            return gy - 10;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            EnsureLayout();
            var s = ChromeStyle.Scale(this);
            var p = new PointF(e.X / s, e.Y / s);
            var idx = HitIndexAt(p);
            if (idx != _hoverIdx)
            {
                _hoverIdx = idx;
                Invalidate();
            }
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIdx >= 0 || Cursor != Cursors.Default)
            {
                _hoverIdx = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            EnsureLayout();
            var s = ChromeStyle.Scale(this);
            _downIdx = HitIndexAt(new PointF(e.X / s, e.Y / s));
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            EnsureLayout();
            var s = ChromeStyle.Scale(this);
            var idx = HitIndexAt(new PointF(e.X / s, e.Y / s));
            var down = _downIdx;
            _downIdx = -1;
            Invalidate();
            if (idx >= 0 && idx == down) RunHit(idx);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            EnsureLayout();
            if (_maxScroll <= 0) return;
            var next = Math.Clamp(_scroll - Math.Sign(e.Delta) * 48f, 0f, _maxScroll);
            if (next == _scroll) return;
            _scroll = next;
            _hoverIdx = -1;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _hoverIdx = -1;
            _downIdx = -1;
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }
    }
}
