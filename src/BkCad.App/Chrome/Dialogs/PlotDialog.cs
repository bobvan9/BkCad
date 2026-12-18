// Ported from reference/everything/src/cad/src/ui/dialogs.js plotDialog
// (AGPL-3.0-only): paper, orientation, area (extents/display/window), fit or
// a standard scale, margins, centering, monochrome and lineweights, with a
// live preview page; settings persist between sessions (localStorage
// 'cad.plot' in the reference) while the plot window belongs to its drawing.

using System.Globalization;
using System.Text.Json;
using BkCad.App.Roam;
using BkCad.Core;
using BkCad.Editor;
using BkCad.Io.Export;
using BkCad.Rendering;
using SkiaSharp;

namespace BkCad.App.Chrome;

/// <summary>The plot dialog's persisted settings (the reference's 'cad.plot' entry).</summary>
internal sealed class PlotState
{
    public string Paper = "A3";
    public string Orientation = "landscape";
    public string AreaMode = "extents";
    public bool Fit = true;
    public double PaperMm = 1;
    public double Units = 100;
    public bool Center = true;
    public double Margins = 10;
    public bool Monochrome = true;
    public bool Lineweights = true;
    /// <summary>The plot window belongs to its drawing (not saved with the settings).</summary>
    public double[]? Window;
}

internal static class PlotStore
{
    private sealed record Dto(string? Paper, string? Orientation, string? AreaMode, bool Fit, double PaperMm,
        double Units, bool Center, double Margins, bool Monochrome, bool Lineweights);

    private static string FilePath => Path.Combine(AppStore.Dir, "plot.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static PlotState Load()
    {
        var st = new PlotState();
        try
        {
            if (!File.Exists(FilePath)) return st;
            var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(FilePath), Json);
            if (dto != null)
            {
                if (Plot.FindPaper(dto.Paper) != null) st.Paper = dto.Paper!;
                st.Orientation = dto.Orientation is "portrait" ? "portrait" : "landscape";
                st.AreaMode = dto.AreaMode is "display" or "window" ? dto.AreaMode : "extents";
                st.Fit = dto.Fit;
                st.PaperMm = dto.PaperMm;
                st.Units = dto.Units;
                st.Center = dto.Center;
                st.Margins = dto.Margins;
                st.Monochrome = dto.Monochrome;
                st.Lineweights = dto.Lineweights;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Plot settings could not be read; defaults used.", ex);
        }
        if (!(st.PaperMm > 0)) st.PaperMm = 1;
        if (!(st.Units > 0)) st.Units = 100;
        if (!(st.Margins >= 0 && st.Margins <= 50)) st.Margins = 10;
        return st;
    }

    public static void Save(PlotState st)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var dto = new Dto(st.Paper, st.Orientation, st.AreaMode, st.Fit, st.PaperMm, st.Units,
                st.Center, st.Margins, st.Monochrome, st.Lineweights);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(dto, Json));
            RoamService.Shared.NotifyLocalChanged();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Plot settings could not be saved.", ex);
        }
    }
}

internal sealed class PlotDialog : ShellDialog
{
    private readonly EditorDoc _doc;
    private readonly Func<double[]> _cameraBounds;
    private readonly PlotState _st;

    private readonly ComboBox _paper;
    private readonly ComboBox _orient;
    private readonly ComboBox _areaSel;
    private readonly Button _pick;
    private readonly CheckBox _fit;
    private readonly TextBox _mmIn;
    private readonly TextBox _unitsIn;
    private readonly Label _scaleText;
    private readonly TextBox _margins;
    private readonly CheckBox _center;
    private readonly CheckBox _mono;
    private readonly CheckBox _lw;
    private readonly TableLayoutPanel _scaleRow;
    private readonly Panel _previewHost;
    private readonly PictureBox _preview = new() { Location = new Point(0, 0), SizeMode = PictureBoxSizeMode.StretchImage };
    private readonly System.Windows.Forms.Timer _drawTimer = new() { Interval = 150 };

    private List<DisplayItem>? _items;
    private double[]? _itemsArea;
    private bool _loading = true;

    public string? Result { get; private set; }

    private PlotDialog(EditorDoc doc, Func<double[]> cameraBounds, PlotState st) : base("Plot", 780)
    {
        _doc = doc;
        _cameraBounds = cameraBounds;
        _st = st;
        var s = ChromeStyle.Scale(this);

        _paper = Dlg.Combo(Plot.PaperSizes.Select(p =>
                new ComboOption(p.Id, Loc.F("{0} ({1} x {2} mm)", Loc.T(p.Label), Math.Round(p.W), Math.Round(p.H)))),
            st.Paper, (int)(300 * s));
        _orient = Dlg.Combo([new("landscape", "Landscape"), new("portrait", "Portrait")], st.Orientation);
        _areaSel = Dlg.Combo([new("extents", "Extents"), new("display", "Display"), new("window", "Window")], st.AreaMode);
        _pick = Dlg.SmallButton("Pick window");
        _pick.Margin = new Padding(6, 3, 0, 3);
        _pick.Click += (_, _) =>
        {
            Read();
            Result = "pick";
            Close();
        };
        _pick.Visible = st.AreaMode == "window";
        var inline = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0),
        };
        inline.Controls.Add(_areaSel);
        inline.Controls.Add(_pick);

        _fit = Dlg.Check("Fit to paper", st.Fit);
        _mmIn = Dlg.Input(Plot.Num(st.PaperMm), (int)(90 * s));
        _unitsIn = Dlg.Input(Plot.Num(st.Units), (int)(90 * s));
        _scaleRow = new TableLayoutPanel
        {
            ColumnCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 2, 0, 2),
        };
        _scaleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _scaleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _scaleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _scaleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _scaleRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var mmLabel = Dlg.Label("mm =");
        mmLabel.Margin = new Padding(6, 6, 6, 0);
        var unitLabel = Dlg.Label("units");
        unitLabel.Margin = new Padding(6, 6, 0, 0);
        _scaleRow.Controls.Add(_mmIn, 0, 0);
        _scaleRow.Controls.Add(mmLabel, 1, 0);
        _scaleRow.Controls.Add(_unitsIn, 2, 0);
        _scaleRow.Controls.Add(unitLabel, 3, 0);
        _scaleText = Dlg.Label("", muted: true);

        _margins = Dlg.Input(Plot.Num(st.Margins), (int)(90 * s));
        _center = Dlg.Check("Center the plot", st.Center);
        _mono = Dlg.Check("Black and white (monochrome)", st.Monochrome);
        _lw = Dlg.Check("Plot lineweights", st.Lineweights);

        var left = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Row(Control c)
        {
            c.Dock = DockStyle.Top;
            left.RowCount++;
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Controls.Add(c, 0, left.RowCount - 1);
        }
        Row(Dlg.Field("Paper size", _paper));
        Row(Dlg.Field("Orientation", _orient));
        Row(Dlg.Field("Plot area", inline));
        Row(Dlg.Section("Scale", _fit, _scaleRow, _scaleText));
        var row2 = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        // A field's label column is a fixed 168 px, so the margins cell takes its own
        // width and the center check fills the rest; a 50/50 split leaves the input ~0 wide.
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row2.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row2.Controls.Add(Dlg.Field("Margins (mm)", _margins), 0, 0);
        _center.Anchor = AnchorStyles.Left;
        _center.Margin = new Padding(8, 3, 0, 3);
        row2.Controls.Add(_center, 1, 0);
        Row(row2);
        Row(_mono);
        Row(_lw);

        _previewHost = new Panel
        {
            Width = (int)(360 * s),
            Height = (int)(260 * s),
            Margin = new Padding((int)(16 * s), (int)(4 * s), 0, 0),
        };
        _previewHost.Controls.Add(_preview);
        var two = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        two.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        two.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        two.Controls.Add(left, 0, 0);
        two.Controls.Add(_previewHost, 1, 0);
        Add(two);

        // Turning Fit to paper off starts from the largest standard scale that fits.
        _fit.CheckedChanged += (_, _) =>
        {
            if (!_fit.Checked)
            {
                var area = PlotRecord.AreaFor(_st.AreaMode, _st.Window, _cameraBounds, _doc.Index);
                var fitted = Plot.ComputePlot(SettingsFor(area));
                var std = Plot.StandardScale(fitted.Scale, _doc.Drawing.Header.Units);
                _mmIn.Text = Plot.Num(std.Paper);
                _unitsIn.Text = Plot.Num(std.Drawing);
            }
            Edited(immediate: true);
        };
        foreach (var cb in new[] { _paper, _orient, _areaSel })
            cb.SelectedIndexChanged += (_, _) => Edited(immediate: true);
        _areaSel.SelectedIndexChanged += (_, _) =>
        {
            Read();
            _pick.Visible = _st.AreaMode == "window";
        };
        _center.CheckedChanged += (_, _) => Edited(immediate: true);
        _mono.CheckedChanged += (_, _) => Edited(immediate: true);
        _lw.CheckedChanged += (_, _) => Edited(immediate: true);
        _mmIn.TextChanged += (_, _) => Edited(immediate: false);
        _unitsIn.TextChanged += (_, _) => Edited(immediate: false);
        _margins.TextChanged += (_, _) => Edited(immediate: false);
        _drawTimer.Tick += (_, _) =>
        {
            _drawTimer.Stop();
            Draw();
        };

        Action("Cancel", primary: false);
        Action("Print...", primary: false, () =>
        {
            Read();
            Result = "print";
            return true;
        });
        Action("Save PNG", primary: false, () =>
        {
            Read();
            Result = "png";
            return true;
        });
        Action("Save PDF", primary: true, () =>
        {
            Read();
            Result = "pdf";
            return true;
        });
        _loading = false;
        Shown += (_, _) => Draw();
    }

    public static string? Show(IWin32Window owner, EditorDoc doc, Func<double[]> cameraBounds, PlotState st)
    {
        using var dlg = new PlotDialog(doc, cameraBounds, st);
        dlg.ShowDialog(owner);
        return dlg.Result;
    }

    /// <summary>The plot settings for an area (the reference's settingsFor).</summary>
    public PlotSettings SettingsFor(double[] area) => new()
    {
        Paper = _st.Paper,
        Orientation = _st.Orientation,
        Area = area,
        PaperScale = _st.Fit ? null : (_st.PaperMm, _st.Units),
        Units = _doc.Drawing.Header.Units,
        Margins = _st.Margins,
        Center = _st.Center,
        Monochrome = _st.Monochrome,
        Lineweights = _st.Lineweights,
        Title = _doc.Name,
    };

    /// <summary>Take the fields in, keeping the last valid value of a bad number.</summary>
    private void Read()
    {
        if (_loading) return;
        _st.Paper = Dlg.SelectedValue<string>(_paper) ?? _st.Paper;
        _st.Orientation = Dlg.SelectedValue<string>(_orient) ?? _st.Orientation;
        _st.AreaMode = Dlg.SelectedValue<string>(_areaSel) ?? _st.AreaMode;
        _st.Fit = _fit.Checked;
        _st.PaperMm = Valid(_mmIn, v => v > 0, _st.PaperMm);
        _st.Units = Valid(_unitsIn, v => v > 0, _st.Units);
        _st.Center = _center.Checked;
        _st.Margins = Valid(_margins, v => v >= 0 && v <= 50, _st.Margins);
        _st.Monochrome = _mono.Checked;
        _st.Lineweights = _lw.Checked;
        _scaleRow.Enabled = !_st.Fit;
        _mmIn.Enabled = _unitsIn.Enabled = !_st.Fit;
        _pick.Visible = _st.AreaMode == "window";
    }

    private double Valid(TextBox tb, Func<double, bool> ok, double prev)
    {
        var v = double.TryParse(tb.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : double.NaN;
        var good = tb.Text.Trim() != "" && double.IsFinite(v) && ok(v);
        var back = good ? T.BgInput : T.IsDark ? Color.FromArgb(92, 36, 36) : Color.FromArgb(255, 205, 205);
        if (tb.BackColor != back) tb.BackColor = back;
        return good ? v : prev;
    }

    /// <summary>Take the fields in and show the resulting scale (cheap; the preview is drawn by Draw).</summary>
    private (double[] Area, PlotSettings S, PlotLayout Plot) UpdateState()
    {
        Read();
        var area = PlotRecord.AreaFor(_st.AreaMode, _st.Window, _cameraBounds, _doc.Index);
        var s = SettingsFor(area);
        var plot = Plot.ComputePlot(s, area);
        _scaleText.Text = Loc.F("Scale {0}", plot.ScaleText);
        return (area, s, plot);
    }

    private void Edited(bool immediate)
    {
        if (_loading) return;
        UpdateState();
        _drawTimer.Stop();
        if (immediate) Draw();
        else _drawTimer.Start();
    }

    private void Draw()
    {
        var (area, s, plot) = UpdateState();
        if (_items == null || _itemsArea == null || !_itemsArea.SequenceEqual(area))
        {
            _items = PlotRecord.RecordDrawing(_doc.Drawing, _doc.Index,
                Math.Max(area[2] - area[0], area[3] - area[1]) / 2000, area);
            _itemsArea = area;
        }
        const double boxW = 360, boxH = 260;
        var k = Math.Min(boxW / plot.PageW, boxH / plot.PageH) * 0.92;
        var dpr = Math.Min(2, DeviceDpi / 96.0);
        var cw = (int)Math.Round(plot.PageW * k);
        var ch = (int)Math.Round(plot.PageH * k);
        var ps = s.Clone();
        ps.Dpi = k * dpr * 25.4;
        ps.Background = "#ffffff";
        using var bmp = new SKBitmap(new SKImageInfo(
            Math.Max(1, (int)Math.Round(cw * dpr)), Math.Max(1, (int)Math.Round(ch * dpr)),
            SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            try
            {
                PlotRaster.RenderToCanvas(canvas, _items, ps, cw * dpr, ch * dpr);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Plot preview rendering failed.", ex);
            }
            using var pen = new SKPaint
            {
                Color = new SKColor(31, 111, 235, 153),
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
            };
            pen.PathEffect = SKPathEffect.CreateDash([4f, 3f], 0);
            var pr = plot.Printable;
            canvas.DrawRect(SKRect.Create(
                (float)(pr.X * k * dpr), (float)((plot.PageH - pr.Y - pr.H) * k * dpr),
                (float)(pr.W * k * dpr), (float)(pr.H * k * dpr)), pen);
            pen.PathEffect.Dispose();
            canvas.Flush();
        }
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());
        using var decoded = Image.FromStream(ms);
        var old = _preview.Image;
        _preview.Image = new Bitmap(decoded);
        old?.Dispose();
        _preview.Size = new Size(Math.Max(1, cw), Math.Max(1, ch));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _drawTimer.Dispose();
            _preview.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
