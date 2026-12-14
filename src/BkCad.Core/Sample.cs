// Ported from reference/everything/src/cad/src/core/sample.js (AGPL-3.0-only).
//
// A small sample drawing (a mounting plate with a detail of its slot) that
// shows layers, linetypes, arcs, polylines, hatching, text, dimensions,
// leaders and blocks. Built in code so it always matches the data model.

namespace BkCad.Core;

public static class Sample
{
    public static Drawing SampleDrawing()
    {
        var t = Math.Tan(Math.PI / 8);
        var d = new Drawing();
        void AddLayer(string name, int color, string linetype = "Continuous", int lineweight = Schema.LwDefault, string description = "")
        {
            var l = Layer.Default(name);
            l.Color = color;
            l.Linetype = linetype;
            l.Lineweight = lineweight;
            l.Description = description;
            d.SetTable(TableKind.Layers, name, l);
        }
        // P(lay): the common properties the reference sets on sample entities.
        static string P(string lay) => lay;
        d.Transaction("Sample", () =>
        {
            foreach (var lt in Linetype.Standard) d.SetTable(TableKind.Linetypes, lt.Name, lt.Clone());
            AddLayer("Outline", 7, "Continuous", 50, "Visible edges");
            AddLayer("Hidden", 8, "Hidden", 18, "Hidden edges");
            AddLayer("Center", 1, "Center", 13, "Center lines");
            AddLayer("Hatch", 252, "Continuous", 13, "Section hatching");
            AddLayer("Dimensions", 4, "Continuous", 13, "Dimensions and notes");
            AddLayer("Title", 7, "Continuous", 35, "Title block");
            d.UpdateHeader(h =>
            {
                h.Clayer = "Outline";
                h.TextHeight = 3.5;
                h.Ltscale = 0.5;
            });

            // Plate outline with rounded corners (radius 8).
            const double r = 8;
            d.Add(new PolylineEntity
            {
                Layer = P("Outline"),
                Pts = [r, 0, 0, 160 - r, 0, t, 160, r, 0, 160, 90 - r, t, 160 - r, 90, 0, r, 90, t, 0, 90 - r, 0, 0, r, t],
                Closed = true,
                Width = 0,
            });
            // Mounting holes with center marks, as a block.
            d.SetBlock("Hole", new Block
            {
                Name = "Hole",
                Bx = 0,
                By = 0,
                Description = "Mounting hole with center lines",
                Entities =
                [
                    new CircleEntity { Layer = "0", Color = Schema.ColorByBlock, Linetype = "ByBlock", Lineweight = Schema.LwByBlock, Id = 1, Cx = 0, Cy = 0, R = 5 },
                    new LineEntity { Layer = P("Center"), Id = 2, X1 = -8, Y1 = 0, X2 = 8, Y2 = 0 },
                    new LineEntity { Layer = P("Center"), Id = 3, X1 = 0, Y1 = -8, X2 = 0, Y2 = 8 },
                ],
            });
            foreach (var (x, y) in new[] { (15.0, 15.0), (145.0, 15.0), (145.0, 75.0), (15.0, 75.0) })
                d.Add(new InsertEntity { Layer = P("Outline"), Name = "Hole", X = x, Y = y, Sx = 1, Sy = 1, Rot = 0 });
            // Central slot.
            d.Add(new PolylineEntity
            {
                Layer = P("Outline"),
                Pts = [60, 35, 0, 100, 35, 1, 100, 55, 0, 60, 55, 1],
                Closed = true,
                Width = 0,
            });
            // Bore with a hidden counterbore.
            d.Add(new CircleEntity { Layer = P("Outline"), Cx = 80, Cy = 45, R = 4 });
            d.Add(new CircleEntity { Layer = P("Hidden"), Cx = 30, Cy = 45, R = 9 });
            d.Add(new CircleEntity { Layer = P("Outline"), Cx = 30, Cy = 45, R = 6 });
            d.Add(new CircleEntity { Layer = P("Outline"), Cx = 130, Cy = 45, R = 6 });
            d.Add(new CircleEntity { Layer = P("Hidden"), Cx = 130, Cy = 45, R = 9 });
            // Center lines.
            d.Add(new LineEntity { Layer = P("Center"), X1 = -8, Y1 = 45, X2 = 168, Y2 = 45 });
            d.Add(new LineEntity { Layer = P("Center"), X1 = 80, Y1 = -8, X2 = 80, Y2 = 98 });

            // Section view to the right, hatched.
            const double sx = 200;
            d.Add(new PolylineEntity
            {
                Layer = P("Outline"),
                Pts = [sx, 0, 0, sx + 12, 0, 0, sx + 12, 90, 0, sx, 90, 0],
                Closed = true,
                Width = 0,
            });
            d.Add(new HatchEntity
            {
                Layer = P("Hatch"),
                Loops =
                [
                    [sx, 0, 0, sx + 12, 0, 0, sx + 12, 35, 0, sx, 35, 0],
                    [sx, 55, 0, sx + 12, 55, 0, sx + 12, 90, 0, sx, 90, 0],
                ],
                Pattern = "LINES",
                Scale = 0.6,
                Angle = 0,
            });
            d.Add(new LineEntity { Layer = P("Outline"), X1 = sx, Y1 = 35, X2 = sx + 12, Y2 = 35 });
            d.Add(new LineEntity { Layer = P("Outline"), X1 = sx, Y1 = 55, X2 = sx + 12, Y2 = 55 });
            d.Add(new LineEntity { Layer = P("Center"), X1 = sx - 6, Y1 = 45, X2 = sx + 18, Y2 = 45 });

            // Dimensions.
            static DimensionEntity Dim(string dimType, double x1, double y1, double x2, double y2, double lx, double ly, double rot = 0)
                => new()
                {
                    Layer = "Dimensions", DimType = dimType, Style = "Standard", Text = "",
                    X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Lx = lx, Ly = ly, Rot = rot,
                };
            d.Add(Dim("linear", 0, 0, 160, 0, 80, -16));
            d.Add(Dim("linear", 160, 0, 160, 90, 176, 45, Math.PI / 2));
            d.Add(Dim("linear", 15, 75, 145, 75, 80, 104));
            d.Add(Dim("linear", 60, 35, 100, 35, 80, 26));
            d.Add(Dim("diameter", 30, 45, 30 + 6 * Math.Cos(2.3), 45 + 6 * Math.Sin(2.3), 14, 62));
            d.Add(Dim("radius", 80, 45, 84, 45, 94, 30));
            d.Add(Dim("linear", sx, 0, sx + 12, 0, sx + 6, -16));
            d.Add(new LeaderEntity
            {
                Layer = P("Dimensions"),
                Pts = [126, 50, 116, 74, 106, 74],
                Text = "2x counterbore 18 deep 3",
                H = 2.5,
                Style = "Standard",
            });

            // Notes and a simple title block.
            d.Add(new TextEntity
            {
                Layer = P("Dimensions"), X = sx + 6, Y = 100, H = 3.5, Rot = 0,
                Value = "SECTION A-A", Style = "Standard", Halign = "center", Valign = "baseline",
                WidthFactor = 1, Oblique = 0,
            });
            d.Add(new PolylineEntity
            {
                Layer = P("Title"),
                Pts = [-20, -40, 0, 240, -40, 0, 240, 120, 0, -20, 120, 0],
                Closed = true,
                Width = 0,
            });
            d.Add(new PolylineEntity
            {
                Layer = P("Title"),
                Pts = [140, -40, 0, 240, -40, 0, 240, -24, 0, 140, -24, 0],
                Closed = true,
                Width = 0,
            });
            d.Add(new TextEntity
            {
                Layer = P("Title"), X = 144, Y = -30, H = 3.5, Rot = 0, Value = "Mounting plate",
                Style = "Standard", Halign = "left", Valign = "baseline", WidthFactor = 1, Oblique = 0,
            });
            d.Add(new TextEntity
            {
                Layer = P("Title"), X = 236, Y = -36, H = 2.5, Rot = 0, Value = "Scale 1:1   mm",
                Style = "Standard", Halign = "right", Valign = "baseline", WidthFactor = 1, Oblique = 0,
            });
            d.Add(new MTextEntity
            {
                Layer = P("Dimensions"), X = -14, Y = -26, H = 2.5, Rot = 0,
                Value = "Notes:\n1. Break all sharp edges.\n2. Material: aluminium plate, 12 thick.",
                Style = "Standard", Width = 120, Attach = "tl", LineSpacing = 1,
            });
        });
        d.ClearHistory();
        d.MarkSaved();
        return d;
    }
}
