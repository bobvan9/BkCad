// CommandManager ribbon: the RIBBON table of app/actions.ts and renderRibbon /
// fitRibbon / ribbonScroller of app/shell.ts (AGPL-3.0-only): tab strip with
// its keyboard cycling, tool groups, split buttons with dropdowns, compact
// constraint labels, fade scroll buttons and the wheel.

using System.Drawing.Drawing2D;
using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace
{
    private sealed class RibbonItem
    {
        public string Cmd = "";
        public string? Size;
        public string[]? Menu;
        public RibbonItem[]? Stack;
        public bool IsStack => Stack != null;
    }

    private sealed class RibbonTab
    {
        public string Id = "";
        public string Label = "";
        public RibbonItem[][] Groups = Array.Empty<RibbonItem[]>();
        public string[]? Labels;
    }

    private static RibbonItem Big(string cmd, params string[] menu) =>
        new() { Cmd = cmd, Menu = menu.Length > 0 ? menu : null };

    private static RibbonItem Row(string cmd) => new() { Cmd = cmd, Size = "row" };

    private static RibbonItem Stack(params string[] cmds) => new() { Stack = cmds.Select(Row).ToArray() };

    private static readonly RibbonTab[] RibbonTabs =
    {
        new()
        {
            Id = "features", Label = "Features",
            Groups = new[]
            {
                new[] { Big("extrude"), Big("revolve"), Stack("sweep", "loft") },
                new[] { Big("extrudeCut"), Big("revolveCut"), Stack("sweepCut", "loftCut") },
                new[] { Big("hole"), Big("fillet", "fillet", "chamfer"), Big("linearPattern", "linearPattern", "circularPattern", "mirror") },
                new[] { Stack("chamfer", "shell", "draft"), Stack("circularPattern", "mirror") },
                new[] { Big("plane"), Big("importStep") },
            },
        },
        new()
        {
            Id = "sketch", Label = "Sketch",
            Groups = new[]
            {
                new[] { Big("sketch") },
                new[]
                {
                    Stack("tool:line", "tool:centerline", "tool:point"),
                    Stack("tool:rectangle", "tool:centerRectangle", "tool:polygon"),
                    Stack("tool:circle", "tool:perimeterCircle", "tool:slot"),
                    Stack("tool:centerArc", "tool:tangentArc", "tool:arc3"),
                    Stack("tool:spline", "tool:sketchFillet"),
                },
                new[] { Stack("tool:trim", "tool:extend", "offset"), Stack("mirrorEntities", "convertEntities", "construction") },
                new[]
                {
                    Big("tool:smartDimension"),
                    Stack("constraint:coincident", "constraint:horizontal", "constraint:vertical"),
                    Stack("constraint:parallel", "constraint:perpendicular", "constraint:tangent"),
                    Stack("constraint:equal", "constraint:concentric", "constraint:midpoint"),
                    Stack("constraint:collinear", "constraint:symmetric", "constraint:fix"),
                },
            },
            Labels = new[] { "Sketch", "Draw", "Modify", "Constrain" },
        },
        new()
        {
            Id = "evaluate", Label = "Evaluate",
            Groups = new[]
            {
                new[] { Big("measure"), Big("massProperties"), Big("sectionView") },
                new[] { Big("equations"), Big("material") },
            },
        },
        new()
        {
            Id = "sheetMetal", Label = "Sheet Metal",
            Groups = new[]
            {
                new[] { Big("baseFlange"), Big("edgeFlange"), Stack("sketchedBend", "hem") },
                new[] { Big("flatten"), Big("exportFlatDxf") },
                new[] { Big("extrudeCut"), Big("sheetMetalParameters") },
            },
        },
        new()
        {
            Id = "surfaces", Label = "Surfaces",
            Groups = new[]
            {
                new[] { Big("surfaceExtrude"), Big("surfaceRevolve"), Stack("surfaceSweep", "surfaceLoft", "surfacePlanar") },
                new[] { Stack("surfaceOffset", "surfaceFill", "surfaceKnit"), Stack("surfaceTrim", "surfaceExtend", "deleteFace") },
                new[] { Big("thicken"), Stack("thickenCut", "surfaceCut") },
            },
        },
        new()
        {
            Id = "weldments", Label = "Weldments",
            Groups = new[]
            {
                new[] { Big("structuralMember"), Big("trimExtend") },
                new[] { Stack("endCap", "gusset", "weldBead") },
                new[] { Big("cutList") },
                new[] { Big("sketch") },
            },
        },
        new()
        {
            Id = "drawing", Label = "Drafting",
            Groups = new[]
            {
                new[] { Big("openDrawing"), Big("drawing:arrange") },
                new[] { Stack("drawing:add:front", "drawing:add:top", "drawing:add:right"), Stack("drawing:add:isometric", "drawing:add:left", "drawing:add:back") },
                new[] { Big("drawing:projected"), Big("drawing:section"), Stack("drawing:detail", "drawing:auxiliary", "drawing:flat") },
                new[] { Big("drawing:pdf"), Stack("drawing:svg", "drawing:dxf") },
                new[] { Big("zoomFit"), Big("backToModel") },
            },
            Labels = new[] { "Drawing", "Model Views", "Views", "Export", "" },
        },
        new()
        {
            Id = "annotation", Label = "Annotation",
            Groups = new[]
            {
                new[] { Big("drawing:dimension") },
                new[] { Stack("drawing:centerMark", "drawing:centerline"), Stack("drawing:note", "drawing:holeCallout") },
                new[] { Stack("drawing:balloon", "drawing:autoBalloon"), Stack("drawing:bom", "drawing:cutList") },
                new[] { Big("drawing:pdf"), Big("backToModel") },
            },
        },
        new()
        {
            Id = "view", Label = "View",
            Groups = new[]
            {
                new[] { Big("zoomFit"), Big("normalTo") },
                new[] { Stack("viewFront", "viewTop", "viewRight"), Stack("viewBack", "viewBottom", "viewLeft"), Big("viewIsometric") },
                new[] { Stack("style:shadedEdges", "style:shaded", "style:wireframe"), Stack("style:hiddenRemoved", "style:hiddenVisible", "perspective") },
            },
        },
    };

    private static readonly HashSet<string> RibbonSpecialTabs = new(StringComparer.Ordinal)
    {
        "sheetMetal", "surfaces", "weldments", "drawing", "annotation", "assembly", "analysis",
    };

    private const float RibbonPadTop = 4f;
    private const float RibbonPadBottom = 2f;
    private const float RibbonPadX = 6f;
    private const float RibbonMinContentH = 60f;
    private const float RibbonRowH = 20f;
    private const float RibbonStackGap = 1f;
    private const float RibbonGroupGap = 1f;
    private const float RibbonGroupPadX = 4f;
    private const float RibbonLabelLineH = 11f * 1.15f;
    private const float RibbonTabLineH = 12f * 1.4f;
    private const float RibbonTabPadX = 12f;
    private const float RibbonTabPadTop = 3f;
    private const float RibbonTabPadBottom = 4f;
    private const float RibbonTabH = 1f + RibbonTabPadTop + RibbonTabLineH + RibbonTabPadBottom;
    private const float RibbonTabsStripH = 1f + RibbonTabH;
    private const float RibbonTabsPadX = 6f;
    private const float RibbonScrollW = 28f;

    private sealed class RibbonToolBox
    {
        public string Cmd = "";
        public RectangleF Rect;
        public RectangleF? Caret;
        public string[]? Menu;
        public bool Row;
        public bool CompactHide;
        public List<string>? Lines;
    }

    private sealed class RibbonTabBox
    {
        public string Id = "";
        public string Label = "";
        public RectangleF Rect;
        public bool Selected;
    }

    private sealed class RibbonLayout
    {
        public float Width;
        public string Tab = "";
        public bool Compact;
        public float ToolsH;
        public float TabsStripH;
        public float CmH;
        public float ContentW;
        public float MaxScroll;
        public readonly List<RibbonToolBox> Tools = new();
        public readonly List<(float X, float Top, float Bottom)> GroupSeps = new();
        public readonly List<RibbonTabBox> Tabs = new();
    }

    private sealed class RibbonPlan
    {
        public string Kind = "";
        public RibbonItem Item = null!;
        public float W;
        public float H;
        public bool Split;
        public bool Hide;
        public List<string>? Lines;
    }

    private sealed class RibbonGroup
    {
        public float X;
        public float InnerW;
        public bool Border;
        public string? Name;
        public readonly List<RibbonPlan> Plans = new();
    }

    private sealed class RibbonHit
    {
        public string Kind = "";
        public string Id = "";
        public RibbonToolBox? Tool;
        public string Key => Kind + ":" + Id;
    }

    private static readonly Bitmap RibbonMeasureBmp = new(1, 1);
    private static readonly Graphics RibbonMeasureG = Graphics.FromImage(RibbonMeasureBmp);

    private string _ribbonTab = "features";
    private float _ribbonScroll;
    private RibbonLayout? _ribbonLayout;
    private float _ribbonLayoutW = -1f;
    private string _ribbonLayoutTab = "";
    private string _ribbonLayoutLang = "";
    private string _ribbonHover = "";
    private string _ribbonDown = "";
    private bool _ribbonTabFocused;

    private static bool InDrawing => false;

    private static bool RibbonTabVisible(RibbonTab t)
    {
        if (t.Id == "drawing") return true;
        return (t.Id == "annotation") == InDrawing;
    }

    private float RibbonHeightCss => EnsureRibbonLayout().CmH;

    private RibbonLayout EnsureRibbonLayout() => EnsureRibbonLayout(Width / ChromeStyle.Scale(this));

    private RibbonLayout EnsureRibbonLayout(float width)
    {
        var lang = Loc.Current.ToString();
        if (_ribbonLayout != null && Math.Abs(_ribbonLayoutW - width) < 0.01f && _ribbonLayoutTab == _ribbonTab &&
            _ribbonLayoutLang == lang)
            return _ribbonLayout;
        var layout = ComputeRibbonLayout(width, _ribbonTab);
        _ribbonLayout = layout;
        _ribbonLayoutW = width;
        _ribbonLayoutTab = _ribbonTab;
        _ribbonLayoutLang = lang;
        _ribbonScroll = Math.Clamp(_ribbonScroll, 0f, layout.MaxScroll);
        return layout;
    }

    private RibbonLayout ComputeRibbonLayout(float width, string tabId)
    {
        var g = RibbonMeasureG;
        var tab = RibbonTabs.FirstOrDefault(t => t.Id == tabId) ?? RibbonTabs[0];
        var visible = RibbonTabs.Where(RibbonTabVisible).ToList();
        if (!visible.Any(t => t.Id == tab.Id)) tab = RibbonTabs[0];
        var special = RibbonSpecialTabs.Contains(tab.Id);
        var first = BuildRibbonLayout(g, tab, visible, width, compact: false, special);
        if (first.ContentW > width + 1f) return BuildRibbonLayout(g, tab, visible, width, compact: true, special);
        return first;
    }

    private static SizeF RawMeasure(Graphics g, string text, Font font)
    {
        using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        return g.MeasureString(text, font, int.MaxValue, sf);
    }

    private static void RawText(Graphics g, string text, Font font, Color color, RectangleF r,
        StringAlignment align = StringAlignment.Near, bool ellipsis = true)
    {
        if (string.IsNullOrEmpty(text) || r.Width <= 0) return;
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = StringAlignment.Center,
            Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, r, sf);
    }

    private float RibbonRowWidth(Graphics g, string cmd, bool compactHide)
    {
        if (compactHide) return 26f;
        var label = Loc.T(_commands?.Label(cmd) ?? cmd);
        return 32f + RawMeasure(g, label, ChromeStyle.Ui(11)).Width;
    }

    private (float W, float LabelW, List<string> Lines) RibbonBigSize(Graphics g, Font font, string cmd, bool special)
    {
        var label = Loc.T(_commands?.Label(cmd) ?? cmd);
        var natural = RawMeasure(g, label, font).Width;
        if (special)
        {
            float longest = 0f;
            foreach (var word in label.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                longest = Math.Max(longest, RawMeasure(g, word, font).Width);
            var labelW = Math.Max(longest, Math.Min(natural, 68f));
            var lines = WrapRibbonLabel(g, font, label, labelW, anywhere: false);
            var w = Math.Max(52f, Math.Max(26f, labelW) + 10f);
            return (w, labelW, lines);
        }
        else
        {
            var w = Math.Clamp(Math.Max(26f, natural) + 10f, 52f, 78f);
            var lines = WrapRibbonLabel(g, font, label, w - 10f, anywhere: true);
            return (w, w - 10f, lines);
        }
    }

    private static string AddSplitLine(List<string> lines, Graphics g, Font font, string word, float maxW, bool anywhere)
    {
        if (!anywhere) return word;
        var piece = "";
        foreach (var ch in word)
        {
            var t = piece + ch;
            if (piece.Length > 0 && RawMeasure(g, t, font).Width > maxW + 0.01f)
            {
                lines.Add(piece);
                piece = ch.ToString();
            }
            else
            {
                piece = t;
            }
        }
        return piece;
    }

    private static List<string> WrapRibbonLabel(Graphics g, Font font, string text, float maxW, bool anywhere)
    {
        var lines = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            lines.Add(text);
            return lines;
        }
        string? cur = null;
        foreach (var word in words)
        {
            if (cur == null)
            {
                cur = AddSplitLine(lines, g, font, word, maxW, anywhere);
                continue;
            }
            var test = cur + " " + word;
            if (RawMeasure(g, test, font).Width <= maxW + 0.01f)
            {
                cur = test;
            }
            else
            {
                lines.Add(cur);
                cur = AddSplitLine(lines, g, font, word, maxW, anywhere);
            }
        }
        if (cur != null) lines.Add(cur);
        return lines;
    }

    private RibbonLayout BuildRibbonLayout(Graphics g, RibbonTab tab, List<RibbonTab> visibleTabs, float width,
        bool compact, bool special)
    {
        var layout = new RibbonLayout { Width = width, Tab = tab.Id, Compact = compact };
        var labelFont = ChromeStyle.Ui(11);
        float x = RibbonPadX;
        float maxContentH = RibbonMinContentH;
        var groups = new List<RibbonGroup>();
        for (var gi = 0; gi < tab.Groups.Length; gi++)
        {
            var name = tab.Labels != null && gi < tab.Labels!.Length ? tab.Labels[gi] : null;
            var groupName = string.IsNullOrEmpty(name) ? null : name!.ToLowerInvariant();
            var hideCompact = compact && groupName == "constrain";
            var gr = new RibbonGroup { X = x, Name = groupName, Border = gi < tab.Groups.Length - 1 };
            foreach (var item in tab.Groups[gi])
            {
                RibbonPlan plan;
                if (item.IsStack)
                {
                    float sw = 0f;
                    foreach (var s in item.Stack!)
                        sw = Math.Max(sw, RibbonRowWidth(g, s.Cmd, hideCompact));
                    var n = item.Stack!.Length;
                    plan = new RibbonPlan
                    {
                        Kind = "stack", Item = item, W = sw, H = n * RibbonRowH + (n - 1) * RibbonStackGap, Hide = hideCompact,
                    };
                }
                else if (item.Size == "row")
                {
                    plan = new RibbonPlan
                    {
                        Kind = "row", Item = item, W = RibbonRowWidth(g, item.Cmd, hideCompact), H = RibbonRowH, Hide = hideCompact,
                    };
                }
                else
                {
                    var (w, _, lines) = RibbonBigSize(g, labelFont, item.Cmd, special);
                    var split = item.Menu != null;
                    plan = new RibbonPlan
                    {
                        Kind = "big", Item = item, W = w, Lines = lines, Split = split,
                        H = 1f + 4f + 26f + 3f + lines.Count * RibbonLabelLineH + (split ? 12f : 3f) + 1f,
                    };
                }
                if (gr.Plans.Count > 0)
                {
                    gr.InnerW += RibbonGroupGap;
                    gr.Plans.Add(plan);
                    gr.InnerW += plan.W;
                }
                else
                {
                    gr.Plans.Add(plan);
                    gr.InnerW += plan.W;
                }
                maxContentH = Math.Max(maxContentH, plan.H);
            }
            groups.Add(gr);
            x += RibbonGroupPadX * 2 + gr.InnerW + (gr.Border ? 1f : 0f);
        }

        var contentH = maxContentH;
        var toolsH = RibbonPadTop + contentH + RibbonPadBottom;
        layout.ToolsH = toolsH;
        foreach (var gr in groups)
        {
            var cx = gr.X + RibbonGroupPadX;
            foreach (var plan in gr.Plans)
            {
                if (plan.Kind == "stack")
                {
                    var cmds = plan.Item.Stack!;
                    var top = RibbonPadTop + (contentH - plan.H) / 2f;
                    for (var i = 0; i < cmds.Length; i++)
                    {
                        layout.Tools.Add(new RibbonToolBox
                        {
                            Cmd = cmds[i].Cmd,
                            Rect = new RectangleF(cx, top + i * (RibbonRowH + RibbonStackGap), plan.W, RibbonRowH),
                            Row = true,
                            CompactHide = plan.Hide,
                        });
                    }
                }
                else if (plan.Kind == "row")
                {
                    layout.Tools.Add(new RibbonToolBox
                    {
                        Cmd = plan.Item.Cmd,
                        Rect = new RectangleF(cx, RibbonPadTop + (contentH - RibbonRowH) / 2f, plan.W, RibbonRowH),
                        Row = true,
                        CompactHide = plan.Hide,
                    });
                }
                else
                {
                    layout.Tools.Add(new RibbonToolBox
                    {
                        Cmd = plan.Item.Cmd,
                        Rect = new RectangleF(cx, RibbonPadTop, plan.W, contentH),
                        Caret = plan.Split
                            ? new RectangleF(cx + 1f, RibbonPadTop + contentH - 1f - 11f, plan.W - 2f, 11f)
                            : null,
                        Menu = plan.Item.Menu,
                        Lines = plan.Lines,
                    });
                }
                cx += plan.W + RibbonGroupGap;
            }
            if (gr.Border)
                layout.GroupSeps.Add((gr.X + RibbonGroupPadX * 2 + gr.InnerW + 0.5f, RibbonPadTop, RibbonPadTop + contentH));
        }
        layout.ContentW = x + RibbonPadX;
        layout.MaxScroll = Math.Max(0f, layout.ContentW - width);

        float tx = RibbonTabsPadX;
        foreach (var t in visibleTabs)
        {
            var sel = t.Id == tab.Id;
            var font = ChromeStyle.Ui(12, bold: sel);
            var label = Loc.T(t.Label);
            var tw = (float)Math.Ceiling(RawMeasure(g, label, font).Width) + RibbonTabPadX * 2 + 2f;
            layout.Tabs.Add(new RibbonTabBox
            {
                Id = t.Id,
                Label = label,
                Rect = new RectangleF(tx, toolsH + 1f + (sel ? 1f : 0f), tw, RibbonTabH),
                Selected = sel,
            });
            tx += tw;
        }
        layout.TabsStripH = RibbonTabsStripH;
        layout.CmH = toolsH + RibbonTabsStripH + 1f;
        return layout;
    }

    private static GraphicsPath TopRound(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath TopRoundBorder(RectangleF r, float radius, float width)
    {
        var inset = width / 2f;
        var rr = RectangleF.Inflate(r, -inset, -inset);
        var d = Math.Min(radius * 2, Math.Min(rr.Width, rr.Height));
        var path = new GraphicsPath();
        path.AddArc(rr.X, rr.Y, d, d, 180, 90);
        path.AddArc(rr.Right - d, rr.Y, d, d, 270, 90);
        path.AddLine(rr.Right, r.Bottom, rr.X, r.Bottom);
        return path;
    }

    private static GraphicsPath BottomRound(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddLine(r.X, r.Y, r.Right, r.Y);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 270, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void PaintRibbon(Graphics g, float w)
    {
        var layout = EnsureRibbonLayout(w);
        var chrome = ParametricTheme.Color("--chrome");
        using (var bg = new SolidBrush(chrome)) g.FillRectangle(bg, 0, 0, w, layout.CmH);
        // The rule under the ribbon; the selected tab paints over it.
        using (var pen = new Pen(ParametricTheme.Color("--border")))
            g.DrawLine(pen, 0, layout.CmH - 0.5f, w, layout.CmH - 0.5f);

        var over = layout.ContentW > w + 1f;
        var scroll = over ? Math.Clamp(_ribbonScroll, 0f, layout.MaxScroll) : 0f;
        if (over) _ribbonScroll = scroll;

        var saved = g.Save();
        g.SetClip(new RectangleF(0, 0, w, layout.ToolsH), CombineMode.Intersect);
        g.TranslateTransform(-scroll, 0);
        using (var sp = new Pen(ParametricTheme.Color("--border")))
            foreach (var (sx, top, bottom) in layout.GroupSeps) g.DrawLine(sp, sx, top, sx, bottom);
        foreach (var t in layout.Tools) PaintRibbonTool(g, t);
        g.Restore(saved);

        if (over && scroll > 1f)
            PaintRibbonScroll(g, new RectangleF(0, 0, RibbonScrollW, layout.ToolsH), true, chrome);
        if (over && scroll + w < layout.ContentW - 1f)
            PaintRibbonScroll(g, new RectangleF(w - RibbonScrollW, 0, RibbonScrollW, layout.ToolsH), false, chrome);

        PaintRibbonTabs(g, layout);
    }

    private void PaintRibbonTool(Graphics g, RibbonToolBox t)
    {
        var c = _commands?.Get(t.Cmd);
        var label = Loc.T(c?.Label ?? t.Cmd);
        var enabled = _commands?.IsEnabled(t.Cmd) == true;
        var pressed = enabled && c?.Checked != null && _commands!.IsChecked(t.Cmd);
        var hot = _ribbonHover == "tool:" + t.Cmd && enabled;
        var down = _ribbonDown == "tool:" + t.Cmd && enabled;
        if (pressed)
        {
            ChromeStyle.Fill(g, t.Rect, 3, ParametricTheme.Color("--accent-weak"));
            ChromeStyle.Stroke(g, t.Rect, 3, ParametricTheme.Color("--accent-border"));
        }
        else if (down)
        {
            ChromeStyle.Fill(g, t.Rect, 3, ParametricTheme.Color("--active"));
        }
        else if (hot)
        {
            ChromeStyle.Fill(g, t.Rect, 3, ParametricTheme.Color("--hover"));
        }

        var text = ParametricTheme.Color("--text");
        var bg = pressed ? ParametricTheme.Color("--accent-weak") : ParametricTheme.Color("--chrome");
        var fg = enabled ? text : ChromeStyle.Mixed(text, bg, 0.6f);
        var icon = c?.Icon ?? ParaIcon("settings");
        if (t.Row)
        {
            var ix = t.Rect.X + (t.CompactHide ? 4f : 3f) + 1f;
            ChromeStyle.Icon(g, icon, new RectangleF(ix, t.Rect.Y + (t.Rect.Height - 16f) / 2f, 16, 16), fg);
            if (!t.CompactHide)
            {
                var tx = ix + 16f + 5f;
                RawText(g, label, ChromeStyle.Ui(11), fg,
                    new RectangleF(tx, t.Rect.Y, Math.Max(0, t.Rect.Right - 7f - tx), t.Rect.Height), StringAlignment.Near, ellipsis: false);
            }
        }
        else
        {
            var ix = t.Rect.X + (t.Rect.Width - 26f) / 2f;
            ChromeStyle.Icon(g, icon, new RectangleF(ix, t.Rect.Y + 5f, 26, 26), fg);
            if (t.Lines != null)
            {
                var lf = ChromeStyle.Ui(11);
                var y = t.Rect.Y + 34f;
                foreach (var line in t.Lines)
                {
                    RawText(g, line, lf, fg, new RectangleF(t.Rect.X + 5f, y, t.Rect.Width - 10f, RibbonLabelLineH),
                        StringAlignment.Center, ellipsis: false);
                    y += RibbonLabelLineH;
                }
            }
        }
        if (t.Caret is { } cr && t.Menu != null)
        {
            var chot = _ribbonHover == "caret:" + t.Cmd;
            if (chot)
            {
                using var path = BottomRound(cr, 3);
                using var br = new SolidBrush(ParametricTheme.Color("--active"));
                g.FillPath(br, path);
            }
            var cc = ParametricTheme.Color(chot ? "--text" : "--text-3");
            ChromeStyle.Icon(g, ParaIcon("chevronDown"),
                new RectangleF(cr.X + (cr.Width - 10f) / 2f, cr.Y + (cr.Height - 10f) / 2f, 10, 10), cc);
        }
    }

    private void PaintRibbonScroll(Graphics g, RectangleF r, bool toStart, Color chrome)
    {
        var clear = Color.FromArgb(0, chrome.R, chrome.G, chrome.B);
        using (var br = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width, Math.Max(1f, r.Height)),
                   toStart ? chrome : clear, toStart ? clear : chrome, 0f))
        {
            br.InterpolationColors = new ColorBlend
            {
                Colors = toStart ? new[] { chrome, chrome, clear } : new[] { clear, chrome, chrome },
                Positions = toStart ? new[] { 0f, 0.55f, 1f } : new[] { 0f, 0.45f, 1f },
            };
            g.FillRectangle(br, r);
        }
        var hot = _ribbonHover == (toStart ? "scroll:start" : "scroll:end");
        ChromeStyle.Icon(g, ParaIcon(toStart ? "chevronLeft" : "chevronRight"),
            new RectangleF(r.X + (r.Width - 16f) / 2f, r.Y + (r.Height - 16f) / 2f, 16, 16),
            ParametricTheme.Color(hot ? "--text" : "--text-2"));
    }

    private void PaintRibbonTabs(Graphics g, RibbonLayout layout)
    {
        var font = ChromeStyle.Ui(12);
        var bold = ChromeStyle.Ui(12, bold: true);
        void PaintTab(RibbonTabBox t)
        {
            var r = t.Rect;
            var hot = _ribbonHover == "rtab:" + t.Id;
            var tr = new RectangleF(r.X + RibbonTabPadX, r.Y + 1f + RibbonTabPadTop, r.Width - RibbonTabPadX * 2, RibbonTabLineH);
            if (t.Selected)
            {
                using (var path = TopRound(r, 3))
                using (var br = new SolidBrush(ParametricTheme.Color("--panel")))
                    g.FillPath(br, path);
                using (var path = TopRoundBorder(r, 3, 1f))
                using (var pen = new Pen(ParametricTheme.Color("--border")))
                    g.DrawPath(pen, path);
                RawText(g, t.Label, bold, ParametricTheme.Color("--text"), tr, StringAlignment.Center, ellipsis: false);
            }
            else
            {
                if (hot)
                {
                    using var path = TopRound(r, 3);
                    using var br = new SolidBrush(ParametricTheme.Color("--hover"));
                    g.FillPath(br, path);
                }
                RawText(g, t.Label, font, ParametricTheme.Color(hot ? "--text" : "--text-2"), tr,
                    StringAlignment.Center, ellipsis: false);
            }
        }
        foreach (var t in layout.Tabs)
            if (!t.Selected) PaintTab(t);
        foreach (var t in layout.Tabs)
            if (t.Selected) PaintTab(t);
    }

    // ---- ribbon pointer and keyboard ----

    private RibbonHit? RibbonHitAt(PointF p)
    {
        var layout = EnsureRibbonLayout();
        if (p.Y < layout.ToolsH)
        {
            var over = layout.ContentW > layout.Width + 1f;
            var scroll = over ? Math.Clamp(_ribbonScroll, 0f, layout.MaxScroll) : 0f;
            if (over && scroll > 1f && p.X < RibbonScrollW) return new RibbonHit { Kind = "scroll", Id = "start" };
            if (over && scroll + layout.Width < layout.ContentW - 1f && p.X > layout.Width - RibbonScrollW)
                return new RibbonHit { Kind = "scroll", Id = "end" };
            var q = new PointF(p.X + scroll, p.Y);
            foreach (var t in layout.Tools)
            {
                if (t.Caret is { } cr && t.Menu != null && cr.Contains(q))
                    return new RibbonHit { Kind = "caret", Id = t.Cmd, Tool = t };
                if (t.Rect.Contains(q))
                    return new RibbonHit { Kind = "tool", Id = t.Cmd, Tool = t };
            }
            return null;
        }
        if (p.Y < layout.CmH)
        {
            foreach (var tb in layout.Tabs)
                if (tb.Rect.Contains(p)) return new RibbonHit { Kind = "rtab", Id = tb.Id };
        }
        return null;
    }

    private void RibbonMouseMove(PointF p, Point screenPx)
    {
        var hit = RibbonHitAt(p);
        var key = hit?.Key ?? "";
        if (key != _ribbonHover)
        {
            _ribbonHover = key;
            Invalidate();
        }
        var enabled = hit == null || hit.Kind != "tool" || _commands?.IsEnabled(hit.Id) == true;
        Cursor = hit == null || !enabled ? Cursors.Default : Cursors.Hand;
        if (hit == null)
        {
            Tooltips.Hide();
            return;
        }
        if (hit.Kind == "tool")
        {
            if (!enabled)
            {
                Tooltips.Hide();
                return;
            }
            var c = _commands!.Get(hit.Id);
            var tip = new TipSpec(c?.Label ?? hit.Id, c?.Description,
                c?.Shortcut == null ? null : ParaCommandRegistry.FormatShortcut(c.Shortcut));
            Tooltips.Hover(this, tip, screenPx);
        }
        else if (hit.Kind == "scroll")
        {
            Tooltips.Hover(this, new TipSpec(hit.Id == "start" ? "More commands to the left" : "More commands to the right"), screenPx);
        }
        else
        {
            Tooltips.Hide();
        }
    }

    private void RibbonMouseDown(PointF p)
    {
        var hit = RibbonHitAt(p);
        _ribbonDown = hit?.Key ?? "";
        if (hit != null) Tooltips.Hide();
        Invalidate();
    }

    private void RibbonMouseUp(PointF p)
    {
        var down = _ribbonDown;
        _ribbonDown = "";
        Invalidate();
        if (down.Length == 0) return;
        var hit = RibbonHitAt(p);
        if (hit == null || hit.Key != down) return;
        switch (hit.Kind)
        {
            case "tool":
                if (_commands.IsEnabled(hit.Id)) _commands.Run(hit.Id);
                break;
            case "caret":
                OpenRibbonCaretMenu(hit);
                break;
            case "rtab":
                SetRibbonTab(hit.Id);
                _ribbonTabFocused = true;
                break;
            case "scroll":
                ScrollRibbon(hit.Id == "start" ? -1 : 1);
                break;
        }
    }

    private void RibbonMouseLeave()
    {
        if (_ribbonHover.Length == 0) return;
        _ribbonHover = "";
        Invalidate();
    }

    private void OpenRibbonCaretMenu(RibbonHit hit)
    {
        var t = hit.Tool;
        if (t?.Caret is not { } cr || t.Menu == null) return;
        var layout = EnsureRibbonLayout();
        var scroll = Math.Clamp(_ribbonScroll, 0f, layout.MaxScroll);
        var items = t.Menu.Select(id => CmdItem(id)).ToList();
        var s = ChromeStyle.Scale(this);
        var pt = PointToScreen(new Point((int)Math.Round((cr.X - scroll) * s), (int)Math.Round(cr.Bottom * s)));
        Tooltips.Hide();
        MenuPopup.ShowMenu(_host, items, new Rectangle(pt.X, pt.Y, 0, 0), theme: ParametricTheme.Ui());
    }

    private void ScrollRibbon(int dir)
    {
        var layout = EnsureRibbonLayout();
        if (layout.ContentW <= layout.Width + 1f) return;
        var step = Math.Max(80f, layout.Width * 0.7f);
        _ribbonScroll = Math.Clamp(Math.Clamp(_ribbonScroll, 0f, layout.MaxScroll) + dir * step, 0f, layout.MaxScroll);
        Invalidate();
    }

    private bool RibbonWheel(PointF p, int delta)
    {
        var layout = EnsureRibbonLayout();
        if (p.Y >= layout.ToolsH) return false;
        if (delta == 0 || (ModifierKeys & Keys.Control) != 0) return false;
        if (layout.ContentW <= layout.Width + 1f) return false;
        _ribbonScroll = Math.Clamp(Math.Clamp(_ribbonScroll, 0f, layout.MaxScroll) - delta * (100f / 120f), 0f, layout.MaxScroll);
        Invalidate();
        return true;
    }

    private void SetRibbonTab(string id)
    {
        if (_ribbonTab == id) return;
        _ribbonTab = id;
        _ribbonScroll = 0f;
        _ribbonHover = "";
        _ribbonDown = "";
        ArrangeChildren();
        Invalidate();
    }

    private void CycleRibbonTab(Keys code)
    {
        var tabs = RibbonTabs.Where(RibbonTabVisible).ToList();
        var i = tabs.FindIndex(t => t.Id == _ribbonTab);
        var j = code switch
        {
            Keys.Right => (i + 1) % tabs.Count,
            Keys.Left => (i - 1 + tabs.Count) % tabs.Count,
            Keys.Home => 0,
            Keys.End => tabs.Count - 1,
            _ => -1,
        };
        if (j < 0 || j >= tabs.Count) return;
        if (tabs[j].Id != _ribbonTab) SetRibbonTab(tabs[j].Id);
        else Invalidate();
    }
}
