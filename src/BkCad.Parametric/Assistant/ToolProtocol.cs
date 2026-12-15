// Ported from reference/everything/src/parametric/src/assistant/tools.ts (AGPL-3.0-only).
// The result and schema types the conversation loop and the tools share.

using System.Text.Json.Nodes;

namespace BkCad.Parametric.Assistant;

public sealed class ToolResult
{
    public bool Ok { get; set; }
    public string Content { get; set; } = "";
    /// <summary>The document changed.</summary>
    public bool? Changed { get; set; }
    /// <summary>A screenshot (data URL) the model should look at.</summary>
    public string? Image { get; set; }
}

/// <summary>A tool's function schema for the model: { type: 'function', function: { name, description, parameters } }.</summary>
public sealed class ToolSpec
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public JsonObject Parameters { get; set; } = new();

    public JsonObject ToJson() => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = Name,
            ["description"] = Description,
            ["parameters"] = Parameters.DeepClone(),
        },
    };
}
