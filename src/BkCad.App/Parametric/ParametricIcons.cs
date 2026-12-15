// The parametric icon set: the CAD glyphs of ui/icons.ts (24px grid, 1.5px
// round strokes) and the Lucide glyphs it maps, in the SVG markup subset
// SvgIcons paints. Accent and soft fills become translucent currentColor
// fills, so the icons stay one ink colour like the rest of the chrome.

namespace BkCad.App.Parametric;

internal static class ParametricIcons
{
    private static string Cls(string? cls)
    {
        if (string.IsNullOrEmpty(cls)) return "";
        var attrs = new List<string>();
        foreach (var c in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (c)
            {
                case "a": attrs.Add("fill=\"currentColor\" fill-opacity=\".28\""); break;
                case "a2": attrs.Add("fill=\"currentColor\" fill-opacity=\".16\""); break;
                case "s": attrs.Add("fill=\"currentColor\" fill-opacity=\".10\""); break;
                case "f": attrs.Add("fill=\"currentColor\" stroke=\"none\""); break;
                case "nostroke": attrs.Add("stroke=\"none\""); break;
                case "thin": attrs.Add("stroke-width=\"1\""); break;
                case "thick": attrs.Add("stroke-width=\"2.5\""); break;
                case "thick-a": attrs.Add("stroke-width=\"3.5\""); break;
            }
        }
        return attrs.Count > 0 ? " " + string.Join(" ", attrs) : "";
    }

    private static string P(string d, string? cls = null) => $"<path d=\"{d}\"{Cls(cls)}/>";

    private static string C(double cx, double cy, double r, string? cls = null) =>
        $"<circle cx=\"{Iv(cx)}\" cy=\"{Iv(cy)}\" r=\"{Iv(r)}\"{Cls(cls)}/>";

    private static string DOT(double cx, double cy) => C(cx, cy, 1.4, "f");

    private static string DASH(string d, string dash = "3 2") => $"<path d=\"{d}\" stroke-dasharray=\"{dash}\"/>";

    private static string RECT(double x, double y, double w, double h, double rx = 0, string? cls = null) =>
        $"<rect x=\"{Iv(x)}\" y=\"{Iv(y)}\" width=\"{Iv(w)}\" height=\"{Iv(h)}\"{(rx > 0 ? $" rx=\"{Iv(rx)}\"" : "")}{Cls(cls)}/>";

    private static string Iv(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private const string CubeTop = "M12 3l8 4-8 4-8-4z";
    private const string CubeLeft = "M4 7l8 4v10l-8-4z";
    private const string CubeRight = "M20 7l-8 4v10l8-4z";

    /// <summary>The CAD glyphs of ui/icons.ts (module add-ons such as surface icons included).</summary>
    public static readonly IReadOnlyDictionary<string, string> Markup = new Dictionary<string, string>
    {
        // Sketching and features.
        ["sketch"] = P("M2.5 18.5l5-4h14l-5 4z", "a") + P("M14.5 3.5l2.5 2.5-7 7H7.5V10.5z") + P("M12.5 5.5l2.5 2.5"),
        ["line"] = P("M5 19L19 5") + DOT(5, 19) + DOT(19, 5),
        ["rectangle"] = RECT(4, 6, 16, 12, 0.5) + DOT(4, 6) + DOT(20, 18),
        ["centerRectangle"] = RECT(4, 6, 16, 12, 0.5) + DASH("M4 6l16 12M20 6L4 18", "2 2") + DOT(12, 12),
        ["circle"] = C(12, 12, 8) + DOT(12, 12) + DASH("M12 12h8", "2 2"),
        ["perimeterCircle"] = C(12, 12, 8) + DOT(5, 8) + DOT(19, 8) + DOT(12, 20),
        ["arc3"] = P("M4 17a9 9 0 0 1 16 0") + DOT(4, 17) + DOT(20, 17) + DOT(12, 8),
        ["centerArc"] = P("M18 16a7 7 0 1 0-12 0") + DOT(12, 14) + DASH("M12 14L6 16M12 14l6 2", "2 2"),
        ["tangentArc"] = P("M3 18h7") + P("M10 18a6 6 0 0 0 6-6V5") + DOT(10, 18),
        ["polygon"] = P("M12 3.5l7.4 4.25v8.5L12 20.5l-7.4-4.25v-8.5z") + DASH("M12 12V3.5", "2 2") + DOT(12, 12),
        ["slot"] = P("M8 7.5h8a4.5 4.5 0 0 1 0 9H8a4.5 4.5 0 0 1 0-9z") + DOT(8, 12) + DOT(16, 12),
        ["spline"] = P("M3 17c3-10 6-10 9-5s6 5 9-5") + DOT(3, 17) + DOT(12, 12) + DOT(21, 7),
        ["point"] = C(12, 12, 2.5, "f") + P("M12 4v4M12 16v4M4 12h4M16 12h4", "thin"),
        ["centerline"] = DASH("M4 20L20 4", "5 2 1.5 2"),
        ["construction"] = DASH("M12 4a8 8 0 1 1 0 16 8 8 0 0 1 0-16z", "3 2.5"),
        ["relation"] = P("M3 19h13M8 19V5") + P("M8 15h4v4", "thin") + P("M17 6h4M19 4v4"),
        ["showRelations"] = P("M4 19L15 6") + RECT(14, 13, 6, 6, 1) + P("M16 16h2", "thin"),
        ["sketchFillet"] = P("M5 4v8a7 7 0 0 0 7 7h8") + DASH("M5 12v7h7", "2 2"),
        ["sketchChamfer"] = P("M5 4v9l6 6h9") + DASH("M5 13v6h6", "2 2"),
        ["trim"] = P("M4 12h7") + DASH("M11 12h9", "2 2") + P("M14 4v16") + P("M9 7l-2-2M9 17l-2 2", "thin"),
        ["extend"] = P("M3 12h10") + DASH("M13 12h5", "2 2") + P("M20 4v16") + P("M15 9.5l3 2.5-3 2.5"),
        ["offset"] = P("M4 15c4-7 12-7 16 0") + DASH("M4 20c4-7 12-7 16 0", "2.5 2") + P("M12 10v4", "thin"),
        ["mirrorEntities"] = DASH("M12 3v18", "4 2 1 2") + P("M9 7L4 17h5z", "a") + P("M15 7l5 10h-5z"),
        ["sketchPattern"] = RECT(3, 9, 5, 6) + RECT(10, 9, 5, 6) + DASH("M17 9h5v6h-5z", "2 1.5"),
        ["convertEntities"] = P("M4 9l6-4h10l-6 4z", "s") + P("M4 9v8h10V9") + P("M14 9l6-4v8l-6 4") + P("M8 20l4 2 4-2", "thin"),
        ["extrude"] = P("M5 12l7-3.5 7 3.5-7 3.5z", "a") + P("M5 12v6l7 3.5 7-3.5v-6") + P("M12 15.5v6") + P("M12 2v7M9.5 4.5L12 2l2.5 2.5"),
        ["extrudeCut"] = P("M4 9l8-4 8 4-8 4z", "s") + P("M4 9v8l8 4 8-4V9") + P("M12 13v8") + P("M9 9.5l3-1.5 3 1.5-3 1.5z", "a") + P("M12 1v6M10 5l2 2 2-2"),
        ["revolve"] = P("M7 5v14h4a4 4 0 0 0 0-8H7", "a") + DASH("M4 3v18", "4 2 1 2") + P("M16 4.5a8.5 8.5 0 0 1 0 15") + P("M14 18l2 1.6-.4 2.4"),
        ["revolveCut"] = P("M7 5h5v14H7z", "s") + P("M9 9h3v6H9z", "a") + DASH("M4 3v18", "4 2 1 2") + P("M16 4.5a8.5 8.5 0 0 1 0 15") + P("M14 18l2 1.6-.4 2.4"),
        ["sweep"] = P("M3 19c5 0 6-12 15-12", "thick-a") + P("M3 19c5 0 6-12 15-12") +
                    "<ellipse cx=\"19\" cy=\"7\" rx=\"2\" ry=\"3.5\"/><ellipse cx=\"3.5\" cy=\"19\" rx=\"1.6\" ry=\"2.8\" fill=\"currentColor\" fill-opacity=\".28\"/>",
        ["loft"] = P("M3 18l5-3h12l-5 3z", "a") + "<ellipse cx=\"13\" cy=\"6\" rx=\"4\" ry=\"1.8\"/>" + P("M3 18L9 6M15 18l2-12M20 15l1-9") + DASH("M8 15l1-9", "2 2"),
        ["fillet"] = P("M4 20V4h7a9 9 0 0 1 9 9v7z", "s") + P("M11 4a9 9 0 0 1 9 9", "thick-a") + P("M4 20V4h7a9 9 0 0 1 9 9v7z"),
        ["chamfer"] = P("M4 20V4h9l7 7v9z", "s") + P("M13 4l7 7", "thick-a") + P("M4 20V4h9l7 7v9z"),
        ["shell"] = P("M4 8l8-4 8 4-8 4z") + P("M7 8l5-2.5L17 8l-5 2.5z", "a") + P("M4 8v9l8 4 8-4V8") + P("M12 12v9"),
        ["hole"] = RECT(3, 5, 18, 14, 1, "s") + C(12, 12, 4.5, "a") + C(12, 12, 4.5) + DASH("M12 3v18", "3 1.5 1 1.5"),
        ["draft"] = P("M8 4h8l4 16H4z", "s") + P("M8 4h8l4 16H4z") + DASH("M12 2v20", "3 1.5 1 1.5"),
        ["linearPattern"] = RECT(2.5, 8, 5, 5, 0, "a") + RECT(9.5, 8, 5, 5) + RECT(16.5, 8, 5, 5) + P("M3 18h17M18 16l2 2-2 2", "thin"),
        ["circularPattern"] = C(12, 4.5, 2, "a") + C(18.5, 8.2, 2) + C(18.5, 15.8, 2) + C(12, 19.5, 2) + C(5.5, 15.8, 2) + C(5.5, 8.2, 2) + DOT(12, 12),
        ["mirror"] = DASH("M12 2v20", "4 2 1 2") + P("M3 8l6-2v12l-6-2z", "a") + P("M21 8l-6-2v12l6-2z"),
        ["plane"] = P("M3 17l5-10h13l-5 10z", "a") + P("M3 17l5-10h13l-5 10z"),
        ["axis"] = DASH("M4 20L20 4", "5 2 1.5 2") + DOT(12, 12),
        ["origin"] = P("M5 19V5M5 19h14") + P("M3 7l2-2 2 2M17 17l2 2-2 2") + DOT(5, 19),
        ["material"] = P("M4 8l8-4 8 4-8 4z", "a") + P("M4 8v8l8 4 8-4V8M12 12v8") + P("M6 13.5l4 2M6 16.5l4 2M14 15.5l4-2M14 18.5l4-2", "thin"),
        ["part"] = P(CubeTop, "a") + P(CubeLeft, "s") + P(CubeRight),
        ["sketchFeature"] = P("M3 17l5-4h13l-5 4z", "s") + P("M7 15l4-6 4 4 3-5", "thin"),
        ["rollback"] = P("M3 12h18", "thick") + P("M8 8l-4 4 4 4"),
        ["rebuild"] = P("M12 8l4 2v4l-4 2-4-2v-4z", "a") + P("M20 12a8 8 0 0 1-14 5.3M4 12a8 8 0 0 1 14-5.3") + P("M18 3v4h-4M6 21v-4h4"),
        ["cutList"] = P("M3 5h18v14H3z", "s") + P("M3 10h18M3 14.5h18M9 5v14", "thin"),

        // Sheet metal.
        ["sheetMetal"] = P("M3 10l9-4.5 9 4.5-9 4.5z", "a") + P("M3 10l9-4.5 9 4.5-9 4.5z") + P("M3 10v2l9 4.5 9-4.5v-2") + P("M3 16l9 4.5 9-4.5", "thin"),
        ["baseFlange"] = P("M3 15l9-4.5 9 4.5-9 4.5z", "a") + P("M3 15l9-4.5 9 4.5-9 4.5z") + P("M3 15v1.5l9 4.5 9-4.5V15") + P("M12 3v5M9.5 5.5L12 8l2.5-2.5", "thin"),
        ["edgeFlange"] = P("M3 15l9 4.5 9-4.5-9-4.5z", "s") + P("M12 10.5l9 4.5V7l-9-4.5z", "a") + P("M3 15l9 4.5 9-4.5") + P("M3 15l9-4.5") + P("M12 10.5l9 4.5V7l-9-4.5z"),
        ["sketchedBend"] = P("M3 19l8-4h10l-8 4z", "s") + P("M11 15L8 5h10l3 10z", "a") + P("M3 19l8-4h10l-8 4z") + P("M11 15L8 5h10l3 10") + DASH("M2 17h4", "1.5 1.5"),
        ["hem"] = P("M3 7h12a5 5 0 0 1 0 10H7", "thick-a") + P("M3 7h12a5 5 0 0 1 0 10H7"),
        ["flatPattern"] = P("M9 3h6v6h6v6h-6v6H9v-6H3V9h6z", "a") + P("M9 3h6v6h6v6h-6v6H9v-6H3V9h6z") + DASH("M9 9h6M9 15h6M9 9v6M15 9v6", "1.5 1.5"),
        ["sheetThickness"] = P("M4 8h16M4 16h16") + P("M12 2.5V8M12 21.5V16") + P("M10 5.5L12 8l2-2.5M10 18.5l2-2.5 2 2.5", "thin"),
        ["bendRadius"] = P("M4 20v-8a8 8 0 0 1 8-8h8") + DASH("M12 12L6.5 6.5", "2 1.5") + DOT(12, 12),
        ["angle"] = P("M4 20h16M4 20L16 6") + P("M11 20a7 7 0 0 0-2.2-5.1", "thin"),

        // Drawings.
        ["makeDrawing"] = P("M5 2.5h10l4 4v15H5z", "s") + P("M15 2.5v4h4") + P("M8 10h4v4H8z", "a") + P("M14 10h2.5v4H14M8 16h4v2.5H8"),
        ["drawingProjected"] = P("M3 8h7v8H3z", "a") + P("M15 8h6v8h-6z") + P("M10 12h3", "thin") + P("M11.5 10.5l1.5 1.5-1.5 1.5", "thin"),
        ["drawingSection"] = P("M4 6h7v12H4z") + P("M13 6h7v12h-7z", "s") + P("M13 10l4-4M13 14l7-7M13 18l7-7M17 18l3-3", "thin") + P("M12 3v18", "thin"),
        ["drawingDetail"] = P("M3 14h8v6H3z") + C(9, 15, 3, "a") + P("M11.5 13l3.5-3.5") + C(17.5, 7, 4),
        ["drawingAuxiliary"] = P("M3 12h6v8H3z") + P("M9 12l3-4") + P("M13 4l6 4-3 5-6-4z", "a"),
        ["drawingCenterMark"] = C(12, 12, 6) + P("M12 3v4M12 10.5v3M12 17v4M3 12h4M10.5 12h3M17 12h4", "thin"),
        ["drawingHoleCallout"] = C(7, 16, 4) + P("M10 13l5-5h6") + P("M14 5h7", "thin"),

        // Weldments.
        ["structuralMember"] = P("M3 10h8v8H3z", "a") + P("M5.5 12.5h3v3h-3z") + P("M3 10l9-7h8l-9 7M11 18l9-7V3"),
        ["trimExtend"] = P("M3 9h10v6H3z", "a") + DASH("M13 12h4", "2 1.5") + P("M17 3v18") + P("M21 6l-3 3M21 11l-3 3M21 16l-3 3", "thin"),
        ["endCap"] = P("M3 8h12v8H3z", "s") + DASH("M3 10.5h12M3 13.5h12", "2 2") + P("M15 5.5h4v13h-4z", "a"),
        ["gusset"] = P("M6 18V8l10 10z", "a") + P("M4 3v17h17"),
        ["weldBead"] = P("M4 20h17M4 20V3") + P("M4 20v-7l7 7z", "a") + P("M6 17.5l1.5-1.5M6 14.5l1.5 1.5", "thin"),

        // Surface features (ui/surface-icons.ts).
        ["surfaceExtrude"] = P("M3 18c3-2.5 6-2.5 9 0s6 2.5 9 0V11c-3 2.5-6 2.5-9 0s-6-2.5-9 0z", "a") + P("M3 18c3-2.5 6-2.5 9 0s6 2.5 9 0", "thick-a") + P("M3 18V11c3-2.5 6-2.5 9 0s6 2.5 9 0v7") + P("M12 2v7M9.5 4.5L12 2l2.5 2.5"),
        ["surfaceRevolve"] = DASH("M4 3v18", "4 2 1 2") + P("M8 5c5 3 5 11 0 14h8c5-3 5-11 0-14z", "a") + P("M8 5c5 3 5 11 0 14M16 5c5 3 5 11 0 14") + P("M8 5h8M8 19h8", "thin"),
        ["surfaceSweep"] = P("M3 20c5 0 6-12 15-12", "thick-a") + P("M3 15c5 0 6-12 15-12") + P("M3 20c5 0 6-12 15-12") + P("M3 15v5M18 3v5"),
        ["surfaceLoft"] = P("M3 19c3-2 6-2 9 0M11 6c3-2 6-2 9 0", "thick-a") + P("M3 19L11 6M12 19l8-13", "thin") + P("M3 19c3-2 6-2 9 0M11 6c3-2 6-2 9 0"),
        ["surfacePlanar"] = P("M3 17l5-10h13l-5 10z", "a") + P("M3 17l5-10h13l-5 10z") + P("M7 13h9", "thin"),
        ["surfaceOffset"] = P("M3 20c3-2.5 6-2.5 9 0s6 2.5 9 0", "thick-a") + P("M3 20c3-2.5 6-2.5 9 0s6 2.5 9 0") + DASH("M3 10c3-2.5 6-2.5 9 0s6 2.5 9 0", "2.5 2") + P("M12 13.5v5M10.5 15l1.5-1.5 1.5 1.5", "thin"),
        ["surfaceFill"] = P("M5 7c4-3 10-3 14 0 2 4 1 9-3 11-4 2-9 1-11-3-1.5-3-1.5-6 0-8z", "a") + P("M5 7c4-3 10-3 14 0 2 4 1 9-3 11-4 2-9 1-11-3-1.5-3-1.5-6 0-8z", "thick") + P("M8 12c3-1.5 5-1.5 8 0", "thin"),
        ["surfaceTrim"] = P("M3 17c3-2.5 6-2.5 9 0V9C9 6.5 6 6.5 3 9z", "a") + P("M3 17c3-2.5 6-2.5 9 0V9C9 6.5 6 6.5 3 9z") + DASH("M12 17c3 2.5 6 2.5 9 0V9c-3 2.5-6 2.5-9 0", "2 2") + P("M12 3v18", "thin"),
        ["surfaceExtend"] = P("M3 17c3-2.5 6-2.5 9 0V9C9 6.5 6 6.5 3 9z", "a") + P("M3 17c3-2.5 6-2.5 9 0V9C9 6.5 6 6.5 3 9z") + DASH("M12 17c2 1.6 4 2.2 6 1.5M12 9c2 1.6 4 2.2 6 1.5", "2 2") + P("M16 13h5M19 11l2 2-2 2", "thin"),
        ["surfaceKnit"] = P("M3 17c2-2 5-2 8 0V8C8 6 5 6 3 8z", "a") + P("M13 17c3 2 6 2 8 0V8c-2 2-5 2-8 0z", "s") + P("M3 17c2-2 5-2 8 0V8C8 6 5 6 3 8zM13 17c3 2 6 2 8 0V8c-2 2-5 2-8 0z") + P("M10 10.5h4M10 13.5h4M10 16.5h4", "thin"),
        ["thicken"] = P("M3 14c3-2.5 6-2.5 9 0s6 2.5 9 0V9c-3 2.5-6 2.5-9 0S6 6.5 3 9z", "a") + P("M3 14c3-2.5 6-2.5 9 0s6 2.5 9 0v4c-3 2.5-6 2.5-9 0s-6-2.5-9 0z", "s") + P("M3 9c3-2.5 6-2.5 9 0s6 2.5 9 0v9c-3 2.5-6 2.5-9 0s-6-2.5-9 0z") + P("M3 14c3-2.5 6-2.5 9 0s6 2.5 9 0", "thin"),
        ["thickenCut"] = P("M3 8l9-4 9 4v10l-9 4-9-4z", "s") + P("M3 8l9-4 9 4v10l-9 4-9-4z") + P("M7 11c2-1.5 4-1.5 5 0s3 1.5 5 0v4c-2 1.5-4 1.5-5 0s-3-1.5-5 0z", "a") + P("M7 11c2-1.5 4-1.5 5 0s3 1.5 5 0v4c-2 1.5-4 1.5-5 0s-3-1.5-5 0z"),
        ["surfaceCut"] = P("M4 13l8-4 8 4v6l-8 4-8-4z", "s") + P("M4 13v6l8 4 8-4v-6") + DASH("M4 13l8 4 8-4M12 17v6", "2 1.5") + P("M2 12c3-3 7-3 10-1s7 2 10-1", "thick-a") + P("M12 2v6M10 6l2 2 2-2", "thin"),
        ["deleteFace"] = DASH("M4 8l8-4 8 4-8 4z", "2 2") + P("M4 8v9l8 4 8-4V8", "s") + P("M4 8v9l8 4 8-4V8M12 12v9") + P("M10 6.5l4 3M14 6.5l-4 3", "thin"),

        // View and display commands.
        ["zoomFit"] = P("M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5") + RECT(8, 8, 8, 8, 0, "a"),
        ["zoomArea"] = C(10, 10, 6) + P("M14.5 14.5L20 20") + DASH("M7 7h6v6H7z", "1.5 1.5"),
        ["previousView"] = P("M9 7L4 12l5 5") + P("M4 12h10a6 6 0 0 1 0 12", "thin") + RECT(14, 4, 6, 5, 1),
        ["normalTo"] = P("M3 17l5-8h13l-5 8z", "a") + P("M12 13V3M9.5 5.5L12 3l2.5 2.5"),
        ["sectionView"] = P(CubeTop, "s") + P(CubeLeft) + P(CubeRight) + P("M2 12l10-5 10 5-10 5z", "a"),
        ["viewFront"] = P(CubeTop) + P(CubeLeft, "a") + P(CubeRight),
        ["viewBack"] = P(CubeTop) + DASH(CubeLeft) + P(CubeRight) + P(CubeLeft, "a2"),
        ["viewLeft"] = P(CubeTop) + P(CubeLeft) + DASH(CubeRight) + P(CubeRight, "a2"),
        ["viewRight"] = P(CubeTop) + P(CubeLeft) + P(CubeRight, "a"),
        ["viewTop"] = P(CubeTop, "a") + P(CubeLeft) + P(CubeRight),
        ["viewBottom"] = DASH(CubeTop) + P(CubeTop, "a2") + P(CubeLeft) + P(CubeRight),
        ["viewIso"] = P(CubeTop, "a") + P(CubeLeft, "a2") + P(CubeRight, "s"),
        ["viewOrientation"] = P(CubeTop) + P(CubeLeft) + P(CubeRight, "a") + P("M17 20.5l3 1.5", "thin"),
        ["shadedEdges"] = P(CubeTop, "a") + P(CubeLeft, "a2") + P(CubeRight, "s"),
        ["shaded"] = P(CubeTop, "a nostroke") + P(CubeLeft, "a2 nostroke") + P(CubeRight, "s nostroke"),
        ["hiddenRemoved"] = P(CubeTop) + P(CubeLeft) + P(CubeRight),
        ["hiddenVisible"] = P(CubeTop) + P(CubeLeft) + P(CubeRight) + DASH("M4 17l8-4 8 4M12 13V3", "1.5 1.5"),
        ["wireframe"] = P(CubeTop) + P(CubeLeft) + P(CubeRight) + P("M4 17l8-4 8 4M12 13V3", "thin"),
        ["perspective"] = P("M3 6l18-3v18L3 18z") + P("M8 8.5l8-1.5v10l-8-1.5z", "a"),

        // Measure tools.
        ["measure"] = P("M3 15l12-12 6 6-12 12z") + P("M7 11l2 2M10 8l2 2M13 5l2 2", "thin"),
        ["massProperties"] = P("M6 8h12l2 12H4z", "a") + C(12, 5, 2) + P("M10 15h4", "thin"),
        ["smartDimension"] = P("M4 6v12M20 6v12") + P("M4 12h16") + P("M7 9.5L4 12l3 2.5M17 9.5l3 2.5-3 2.5") + P("M9.5 5.5h5", "thin"),

        // The 3 x 3 dot grid of the Apps launcher.
        ["apps"] = string.Concat(new[] { 5.0, 12.0, 19.0 }.SelectMany(y => new[] { 5.0, 12.0, 19.0 }.Select(x => C(x, y, 2, "f")))),
    };

    /// <summary>The Lucide glyphs of ui/icons.ts, from the pinned lucide 1.55.0.</summary>
    public static readonly IReadOnlyDictionary<string, string> Lucide = new Dictionary<string, string>
    {
        ["new"] = "<path d=\"M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z\"/><path d=\"M14 2v5a1 1 0 0 0 1 1h5\"/><path d=\"M9 15h6\"/><path d=\"M12 18v-6\"/>",
        ["open"] = "<path d=\"m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2\"/>",
        ["save"] = "<path d=\"M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z\"/><path d=\"M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7\"/><path d=\"M7 3v4a1 1 0 0 0 1 1h7\"/>",
        ["undo"] = "<path d=\"M9 14 4 9l5-5\"/><path d=\"M4 9h10.5a5.5 5.5 0 0 1 5.5 5.5a5.5 5.5 0 0 1-5.5 5.5H11\"/>",
        ["redo"] = "<path d=\"m15 14 5-5-5-5\"/><path d=\"M20 9H9.5A5.5 5.5 0 0 0 4 14.5A5.5 5.5 0 0 0 9.5 20H13\"/>",
        ["settings"] = "<path d=\"M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
        ["search"] = "<path d=\"m21 21-4.34-4.34\"/><circle cx=\"11\" cy=\"11\" r=\"8\"/>",
        ["close"] = "<path d=\"M18 6 6 18\"/><path d=\"m6 6 12 12\"/>",
        ["check"] = "<path d=\"M20 6 9 17l-5-5\"/>",
        ["chevronDown"] = "<path d=\"m6 9 6 6 6-6\"/>",
        ["chevronRight"] = "<path d=\"m9 18 6-6-6-6\"/>",
        ["chevronLeft"] = "<path d=\"m15 18-6-6 6-6\"/>",
        ["chevronUp"] = "<path d=\"m18 15-6-6-6 6\"/>",
        ["help"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3\"/><path d=\"M12 17h.01\"/>",
        ["copy"] = "<rect width=\"14\" height=\"14\" x=\"8\" y=\"8\" rx=\"2\" ry=\"2\"/><path d=\"M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2\"/>",
        ["download"] = "<path d=\"M12 15V3\"/><path d=\"M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4\"/><path d=\"m7 10 5 5 5-5\"/>",
        ["eye"] = "<path d=\"M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
        ["eyeOff"] = "<path d=\"M10.733 5.076a10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.747 10.747 0 0 1-1.444 2.49\"/><path d=\"M14.084 14.158a3 3 0 0 1-4.242-4.242\"/><path d=\"M17.479 17.499a10.75 10.75 0 0 1-15.417-5.151 1 1 0 0 1 0-.696 10.75 10.75 0 0 1 4.446-5.143\"/><path d=\"m2 2 20 20\"/>",
        ["import"] = "<path d=\"M4 11V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.706.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2v-1\"/><path d=\"M14 2v5a1 1 0 0 0 1 1h5\"/><path d=\"M2 15h10\"/><path d=\"m9 18 3-3-3-3\"/>",
        ["export"] = "<path d=\"M4.226 20.925A2 2 0 0 0 6 22h12a2 2 0 0 0 2-2V8a2.4 2.4 0 0 0-.706-1.706l-3.588-3.588A2.4 2.4 0 0 0 14 2H6a2 2 0 0 0-2 2v3.127\"/><path d=\"M14 2v5a1 1 0 0 0 1 1h5\"/><path d=\"m5 11-3 3\"/><path d=\"m5 17-3-3h10\"/>",
        ["keyboard"] = "<path d=\"M10 8h.01\"/><path d=\"M12 12h.01\"/><path d=\"M14 8h.01\"/><path d=\"M16 12h.01\"/><path d=\"M18 8h.01\"/><path d=\"M6 8h.01\"/><path d=\"M7 16h10\"/><path d=\"M8 12h.01\"/><rect width=\"20\" height=\"16\" x=\"2\" y=\"4\" rx=\"2\"/>",
        ["signIn"] = "<path d=\"m10 17 5-5-5-5\"/><path d=\"M15 12H3\"/><path d=\"M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4\"/>",
        ["signOut"] = "<path d=\"m16 17 5-5-5-5\"/><path d=\"M21 12H9\"/><path d=\"M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4\"/>",
        ["menu"] = "<path d=\"M4 5h16\"/><path d=\"M4 12h16\"/><path d=\"M4 19h16\"/>",
        ["system"] = "<rect width=\"20\" height=\"14\" x=\"2\" y=\"3\" rx=\"2\"/><line x1=\"8\" x2=\"16\" y1=\"21\" y2=\"21\"/><line x1=\"12\" x2=\"12\" y1=\"17\" y2=\"21\"/>",
        ["dark"] = "<path d=\"M20.985 12.486a9 9 0 1 1-9.473-9.472c.405-.022.617.46.402.803a6 6 0 0 0 8.268 8.268c.344-.215.825-.004.803.401\"/>",
        ["light"] = "<circle cx=\"12\" cy=\"12\" r=\"4\"/><path d=\"M12 2v2\"/><path d=\"M12 20v2\"/><path d=\"m4.93 4.93 1.41 1.41\"/><path d=\"m17.66 17.66 1.41 1.41\"/><path d=\"M2 12h2\"/><path d=\"M20 12h2\"/><path d=\"m6.34 17.66-1.41 1.41\"/><path d=\"m19.07 4.93-1.41 1.41\"/>",
        ["more"] = "<circle cx=\"12\" cy=\"12\" r=\"1\"/><circle cx=\"19\" cy=\"12\" r=\"1\"/><circle cx=\"5\" cy=\"12\" r=\"1\"/>",
        ["appearance"] = "<path d=\"M12 22a1 1 0 0 1 0-20 10 9 0 0 1 10 9 5 5 0 0 1-5 5h-2.25a1.75 1.75 0 0 0-1.4 2.8l.3.4a1.75 1.75 0 0 1-1.4 2.8z\"/><circle cx=\"13.5\" cy=\"6.5\" r=\".5\" fill=\"currentColor\"/><circle cx=\"17.5\" cy=\"10.5\" r=\".5\" fill=\"currentColor\"/><circle cx=\"6.5\" cy=\"12.5\" r=\".5\" fill=\"currentColor\"/><circle cx=\"8.5\" cy=\"7.5\" r=\".5\" fill=\"currentColor\"/>",
        ["edit"] = "<path d=\"M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497z\"/><path d=\"m15 5 4 4\"/>",
        ["share"] = "<circle cx=\"18\" cy=\"5\" r=\"3\"/><circle cx=\"6\" cy=\"12\" r=\"3\"/><circle cx=\"18\" cy=\"19\" r=\"3\"/><line x1=\"8.59\" x2=\"15.42\" y1=\"13.51\" y2=\"17.49\"/><line x1=\"15.41\" x2=\"8.59\" y1=\"6.51\" y2=\"10.49\"/>",
        ["equations"] = "<path d=\"M18 7V5a1 1 0 0 0-1-1H6.5a.5.5 0 0 0-.4.8l4.5 6a2 2 0 0 1 0 2.4l-4.5 6a.5.5 0 0 0 .4.8H17a1 1 0 0 0 1-1v-2\"/>",
        ["trash"] = "<path d=\"M10 11v6\"/><path d=\"M14 11v6\"/><path d=\"M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6\"/><path d=\"M3 6h18\"/><path d=\"M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2\"/>",
        ["upload"] = "<path d=\"M12 3v12\"/><path d=\"m17 8-5-5-5 5\"/><path d=\"M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4\"/>",
        ["info"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"M12 16v-4\"/><path d=\"M12 8h.01\"/>",
        ["warning"] = "<path d=\"m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3\"/><path d=\"M12 9v4\"/><path d=\"M12 17h.01\"/>",
        ["error"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"m15 9-6 6\"/><path d=\"m9 9 6 6\"/>",
        ["ruler"] = "<path d=\"M21.3 15.3a2.4 2.4 0 0 1 0 3.4l-2.6 2.6a2.4 2.4 0 0 1-3.4 0L2.7 8.7a2.41 2.41 0 0 1 0-3.4l2.6-2.6a2.41 2.41 0 0 1 3.4 0Z\"/><path d=\"m14.5 12.5 2-2\"/><path d=\"m11.5 9.5 2-2\"/><path d=\"m8.5 6.5 2-2\"/><path d=\"m17.5 15.5 2-2\"/>",
        ["weight"] = "<circle cx=\"12\" cy=\"5\" r=\"3\"/><path d=\"M6.5 8a2 2 0 0 0-1.905 1.46L2.1 18.5A2 2 0 0 0 4 21h16a2 2 0 0 0 1.925-2.54L19.4 9.5A2 2 0 0 0 17.48 8Z\"/>",
        ["lock"] = "<rect width=\"18\" height=\"11\" x=\"3\" y=\"11\" rx=\"2\" ry=\"2\"/><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"/>",
        ["unlock"] = "<rect width=\"18\" height=\"11\" x=\"3\" y=\"11\" rx=\"2\" ry=\"2\"/><path d=\"M7 11V7a5 5 0 0 1 9.9-1\"/>",
        ["tree"] = "<path d=\"M8 5h13\"/><path d=\"M13 12h8\"/><path d=\"M13 19h8\"/><path d=\"M3 10a2 2 0 0 0 2 2h3\"/><path d=\"M3 5v12a2 2 0 0 0 2 2h3\"/>",
        ["panelLeft"] = "<rect width=\"18\" height=\"18\" x=\"3\" y=\"3\" rx=\"2\"/><path d=\"M9 3v18\"/>",
        ["panelRight"] = "<rect width=\"18\" height=\"18\" x=\"3\" y=\"3\" rx=\"2\"/><path d=\"M15 3v18\"/>",
        ["files"] = "<path d=\"M15 2h-4a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h8a2 2 0 0 0 2-2V8\"/><path d=\"M16.706 2.706A2.4 2.4 0 0 0 15 2v5a1 1 0 0 0 1 1h5a2.4 2.4 0 0 0-.706-1.706z\"/><path d=\"M5 7a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h8a2 2 0 0 0 1.732-1\"/>",
        ["plus"] = "<path d=\"M5 12h14\"/><path d=\"M12 5v14\"/>",
        ["minus"] = "<path d=\"M5 12h14\"/>",
        ["grip"] = "<circle cx=\"9\" cy=\"12\" r=\"1\"/><circle cx=\"9\" cy=\"5\" r=\"1\"/><circle cx=\"9\" cy=\"19\" r=\"1\"/><circle cx=\"15\" cy=\"12\" r=\"1\"/><circle cx=\"15\" cy=\"5\" r=\"1\"/><circle cx=\"15\" cy=\"19\" r=\"1\"/>",
        ["reset"] = "<path d=\"M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8\"/><path d=\"M3 3v5h5\"/>",
        ["cloud"] = "<path d=\"M17.5 19H9a7 7 0 1 1 6.71-9h1.79a4.5 4.5 0 1 1 0 9Z\"/>",
        ["device"] = "<path d=\"M10 16h.01\"/><path d=\"M2.212 11.577a2 2 0 0 0-.212.896V18a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-5.527a2 2 0 0 0-.212-.896L18.55 5.11A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z\"/><path d=\"M21.946 12.013H2.054\"/><path d=\"M6 16h.01\"/>",
        ["users"] = "<path d=\"M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2\"/><path d=\"M16 3.128a4 4 0 0 1 0 7.744\"/><path d=\"M22 21v-2a4 4 0 0 0-3-3.87\"/><circle cx=\"9\" cy=\"7\" r=\"4\"/>",
        ["pin"] = "<path d=\"M12 17v5\"/><path d=\"M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z\"/>",
        ["scissors"] = "<circle cx=\"6\" cy=\"6\" r=\"3\"/><path d=\"M8.12 8.12 12 12\"/><path d=\"M20 4 8.12 15.88\"/><circle cx=\"6\" cy=\"18\" r=\"3\"/><path d=\"M14.8 14.8 20 20\"/>",
        ["select"] = "<path d=\"M4.037 4.688a.495.495 0 0 1 .651-.651l16 6.5a.5.5 0 0 1-.063.947l-6.124 1.58a2 2 0 0 0-1.438 1.435l-1.579 6.126a.5.5 0 0 1-.947.063z\"/>",
        ["pan"] = "<path d=\"M18 11V6a2 2 0 0 0-2-2a2 2 0 0 0-2 2\"/><path d=\"M14 10V4a2 2 0 0 0-2-2a2 2 0 0 0-2 2v2\"/><path d=\"M10 10.5V6a2 2 0 0 0-2-2a2 2 0 0 0-2 2v8\"/><path d=\"M18 8a2 2 0 1 1 4 0v6a8 8 0 0 1-8 8h-2c-2.8 0-4.5-.86-5.99-2.34l-3.6-3.6a2 2 0 0 1 2.83-2.82L7 15\"/>",
        ["zoomIn"] = "<circle cx=\"11\" cy=\"11\" r=\"8\"/><line x1=\"21\" x2=\"16.65\" y1=\"21\" y2=\"16.65\"/><line x1=\"11\" x2=\"11\" y1=\"8\" y2=\"14\"/><line x1=\"8\" x2=\"14\" y1=\"11\" y2=\"11\"/>",
        ["zoomOut"] = "<circle cx=\"11\" cy=\"11\" r=\"8\"/><line x1=\"21\" x2=\"16.65\" y1=\"21\" y2=\"16.65\"/><line x1=\"8\" x2=\"14\" y1=\"11\" y2=\"11\"/>",
        ["rotate"] = "<path d=\"m15.194 13.707 3.814 1.86-1.86 3.814\"/><path d=\"M16.47214 7.52786 A 5 10 0 1 0 13 21.79796\"/><path d=\"M21.79796 11 A 10 5 0 1 0 19 15.57071\"/>",
        ["text"] = "<path d=\"M12 4v16\"/><path d=\"M4 7V5a1 1 0 0 1 1-1h14a1 1 0 0 1 1 1v2\"/><path d=\"M9 20h6\"/>",
        ["file"] = "<path d=\"M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z\"/><path d=\"M14 2v5a1 1 0 0 0 1 1h5\"/><path d=\"M10 9H8\"/><path d=\"M16 13H8\"/><path d=\"M16 17H8\"/>",
        ["upToLine"] = "<path d=\"m18 9-6-6-6 6\"/><path d=\"M12 3v14\"/><path d=\"M5 21h14\"/>",
        ["downToLine"] = "<path d=\"M12 17V3\"/><path d=\"m6 11 6 6 6-6\"/><path d=\"M19 21H5\"/>",
        ["assistant"] = "<path d=\"M11.017 2.814a1 1 0 0 1 1.966 0l1.051 5.558a2 2 0 0 0 1.594 1.594l5.558 1.051a1 1 0 0 1 0 1.966l-5.558 1.051a2 2 0 0 0-1.594 1.594l-1.051 5.558a1 1 0 0 1-1.966 0l-1.051-5.558a2 2 0 0 0-1.594-1.594l-5.558-1.051a1 1 0 0 1 0-1.966l5.558-1.051a2 2 0 0 0 1.594-1.594z\"/><path d=\"M20 2v4\"/><path d=\"M22 4h-4\"/><circle cx=\"4\" cy=\"20\" r=\"2\"/>",
        ["send"] = "<path d=\"m5 12 7-7 7 7\"/><path d=\"M12 19V5\"/>",
        ["stop"] = "<rect width=\"18\" height=\"18\" x=\"3\" y=\"3\" rx=\"2\"/>",
        ["newChat"] = "<path d=\"M12 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7\"/><path d=\"M18.375 2.625a1 1 0 0 1 3 3l-9.013 9.014a2 2 0 0 1-.853.505l-2.873.84a.5.5 0 0 1-.62-.62l.84-2.873a2 2 0 0 1 .506-.852z\"/>",
        ["camera"] = "<path d=\"M13.997 4a2 2 0 0 1 1.76 1.05l.486.9A2 2 0 0 0 18.003 7H20a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2h1.997a2 2 0 0 0 1.759-1.048l.489-.904A2 2 0 0 1 10.004 4z\"/><circle cx=\"12\" cy=\"13\" r=\"3\"/>",
        ["attach"] = "<path d=\"m16 6-8.414 8.586a2 2 0 0 0 2.829 2.829l8.414-8.586a4 4 0 1 0-5.657-5.657l-8.379 8.551a6 6 0 1 0 8.485 8.485l8.379-8.551\"/>",
        ["image"] = "<rect width=\"18\" height=\"18\" x=\"3\" y=\"3\" rx=\"2\" ry=\"2\"/><circle cx=\"9\" cy=\"9\" r=\"2\"/><path d=\"m21 15-3.086-3.086a2 2 0 0 0-2.828 0L6 21\"/>",
        ["external"] = "<path d=\"M15 3h6v6\"/><path d=\"M10 14 21 3\"/><path d=\"M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6\"/>",
    };

    public static bool TryGet(string name, out string markup)
    {
        if (Markup.TryGetValue(name, out var hit) || Lucide.TryGetValue(name, out hit))
        {
            markup = hit;
            return true;
        }
        markup = "";
        return false;
    }
}
