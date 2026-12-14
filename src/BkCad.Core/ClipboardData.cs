// Ported from reference/everything/src/cad/src/editor/commands/misc.js (AGPL-3.0-only).

namespace BkCad.Core;

/// <summary>Objects and definitions carried by COPYCLIP/PASTECLIP (the reference ed.app.clipboard).</summary>
public sealed class ClipboardData
{
    public double BaseX;
    public double BaseY;
    public List<Entity> Entities = new();
    public List<Block> Blocks = new();
    public List<Layer> Layers = new();
    public List<Linetype> Linetypes = new();
    public List<TextStyle> TextStyles = new();
    public List<DimStyle> DimStyles = new();
}
