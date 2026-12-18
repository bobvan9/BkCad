// Process-wide sink for errors caught inside the model libraries, which do
// not reference the desktop app. The app wires this to its file log during
// start-up; headless callers (tests, tools) fall back to the debugger output.
// Identical failures are reported once per process so hot paths such as
// snapping and painting cannot flood the log.

using System.Collections.Concurrent;

namespace BkCad.Core;

public static class Diagnostics
{
    private static readonly ConcurrentDictionary<string, byte> Seen = new(StringComparer.Ordinal);

    /// <summary>Receives a context line and the exception; the app sets this to its log.</summary>
    public static Action<string, Exception>? Error { get; set; }

    public static void Report(string context, Exception error)
    {
        var key = string.Concat(context, "\0", error.GetType().FullName, "\0", error.Message);
        if (!Seen.TryAdd(key, 0)) return;
        if (Error is { } sink)
        {
            sink(context, error);
            return;
        }
        System.Diagnostics.Debug.WriteLine($"{context}: {error}");
    }
}
