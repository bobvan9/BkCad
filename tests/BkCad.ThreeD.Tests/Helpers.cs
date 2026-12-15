using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

/// <summary>Ported from reference/everything/src/parametric/tests/helpers.ts.</summary>
public static class H
{
    private static int n;
    public static string Uid(string p) => $"{p}{++n}";

    /// <summary>Same rule as vitest's toBeCloseTo: |expected - actual| &lt; 10^-digits / 2.</summary>
    public static void CloseTo(double expected, double actual, int digits = 2)
    {
        if (!(Math.Abs(expected - actual) < Math.Pow(10, -digits) / 2))
            throw new Xunit.Sdk.XunitException($"Expected {actual} to be close to {expected} (digits: {digits}, diff: {Math.Abs(expected - actual)})");
    }
}
