// Ported from reference/everything/src/parametric/src/assistant/host.ts (AGPL-3.0-only).
// What the assistant's tools work against: the document, the geometry of the
// last rebuild and a way to wait for the next one. The app implements it
// (app/assistant-host.ts); tests implement it with the kernel, so every
// modeling tool can be checked against real geometry.

using BkCad.Parametric.App;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;

namespace BkCad.Parametric.Assistant;

public interface AssistantHost
{
    DocStore Store { get; }
    /// <summary>Faces, edges, plane frames and bounding box of the last rebuild.</summary>
    IReadOnlyList<FaceInfo> Faces { get; }
    IReadOnlyList<EdgeInfo> Edges { get; }
    IReadOnlyDictionary<string, Frame> Frames { get; }
    BBox? Bbox { get; }
    FeatureStatus? FeatureStatus(string id);
    /// <summary>Resolves once the geometry reflects the document.</summary>
    Task Settle();
    Task<MassProperties?> MassProperties();
    Task<MeasureResult> Measure(MeasureTarget a, MeasureTarget b);
    /// <summary>Leaves sketch and feature editing so changes apply to the whole model.</summary>
    void PrepareForEdit();
    /// <summary>The interface around the model; missing when running without one.</summary>
    AssistantUI? Ui { get; }
}

public interface AssistantUI
{
    List<SelItem> Selection();
    /// <summary>Sketch being edited, PropertyManager title and whether the drawing sheet is shown.</summary>
    UiMode Mode();
    void SetView(SetViewOptions o);
    /// <summary>Screenshot of the graphics area (optionally from another orientation, restored after).</summary>
    string? Capture(CaptureOptions o);
    void Select(List<SelItem> items);
    void ShowDrawing(bool on);
    void ArrangeDrawing();
    void AddDrawingView(string kind);
    /// <summary>Inside a document change: keeps the views on a sheet whose size, orientation or scale (from oldScale) changed.</summary>
    void FitDrawingViews(DrawingDoc d, double oldScale);
    bool RunCommand(string id);
    /// <summary>Renames the part and its saved file, as Rename Part does.</summary>
    Task RenamePart(string name);
}

/// <summary>What the interface is showing: sketch being edited, PropertyManager title, drawing sheet shown.</summary>
public sealed class UiMode
{
    public string? Sketch { get; set; }
    public string? Panel { get; set; }
    public bool Drawing { get; set; }
}

public sealed class SetViewOptions
{
    public string? Orientation { get; set; }
    public Frame? NormalTo { get; set; }
    public bool Fit { get; set; }
    public string? Style { get; set; }
}

public sealed class CaptureOptions
{
    public string? Orientation { get; set; }
    public string? Style { get; set; }
    public double? Size { get; set; }
}
