// The per-test finally blocks delete their %TEMP%\BkCad.PdfUi.Tests\<guid> folder,
// but WebView2 child processes keep files open, so the delete silently fails and the
// folders pile up (551 folders / 751 MB had accumulated by 2027-01-01). Sweeping at
// the start and end of the run keeps that folder small.

using System.Runtime.CompilerServices;

namespace BkCad.PdfUi.Tests;

internal static class TempSweep
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests");

    [ModuleInitializer]
    internal static void Start()
    {
        // A run that started less than five minutes ago may still own its folder.
        Sweep(TimeSpan.FromMinutes(5));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Sweep(TimeSpan.Zero);
    }

    /// <summary>Deletes the subfolders whose last write is older than <paramref name="minAge"/>; locked ones are left for the next run.</summary>
    internal static void Sweep(TimeSpan minAge)
    {
        if (!Directory.Exists(Root)) return;
        var cutoff = DateTime.UtcNow - minAge;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) > cutoff) continue;
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // Still open in a WebView2 process; the next run picks it up.
            }
        }
    }
}
