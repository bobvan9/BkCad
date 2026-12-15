// Ported from reference/everything/src/parametric/src/kernel/errors.ts (AGPL-3.0-only).

namespace BkCad.Parametric.Kernel;

/// <summary>A problem the user can act on: its message is shown with the feature.</summary>
public sealed class FeatureError : Exception
{
    public FeatureError(string message) : base(message) { }
}
