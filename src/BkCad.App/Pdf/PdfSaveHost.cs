// File saving for WebView2 PDF pages (the workspace and the standalone dimension window):
// direct writes go through the host's chunked bridge, and saves that need a place ask through
// the native Save dialog, then replace the target atomically from a temporary file beside it.

using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.App.Pdf;

internal sealed class PdfSaveHost : IDisposable
{
    private sealed class PendingSave
    {
        public required string TempPath;
        public required string TargetPath;
        public required FileStream Stream;
        public bool Track;
    }

    private readonly Func<Form?> _owner;
    private readonly Action<string>? _onTrackedSave;
    private readonly Dictionary<string, PendingSave> _saves = new();

    /// <summary>The folder the last native save dialog or save used, shared with the Open dialog.</summary>
    public string LastDir { get; set; } = "";

    public PdfSaveHost(Func<Form?> owner, Action<string>? onTrackedSave = null)
    {
        _owner = owner;
        _onTrackedSave = onTrackedSave;
    }

    public object? Begin(string name, string path, string source, bool ask, bool track)
    {
        string target;
        var hasDirectTarget = PdfWorkspace.TryGetLocalFilePath(path, out var directTarget);
        if (!ask && hasDirectTarget)
        {
            target = directTarget;
        }
        else
        {
            var sourcePath = source.Length > 0 ? source : path;
            var initialDirectory = PdfWorkspace.ResolveInitialSaveDirectory(
                sourcePath, AppStore.LoadPdfSaveDirectory(), LastDir);
            var extension = Path.GetExtension(name);
            var isPdf = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
            var isBk2d = extension.Equals(".bk2d", StringComparison.OrdinalIgnoreCase);
            var isXlsx = extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
            using var dlg = new SaveFileDialog
            {
                Title = Loc.T(isPdf ? "Save PDF" : isBk2d ? "Save dimension file" : isXlsx ? "Save Excel" : "Save file"),
                Filter = Loc.T(isPdf ? PdfWorkspace.SavePdfFilter : isBk2d ? PdfWorkspace.SaveBk2dFilter
                    : isXlsx ? PdfWorkspace.SaveExcelFilter : PdfWorkspace.AllFilesFilter),
                FileName = name,
                DefaultExt = extension.TrimStart('.'),
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = initialDirectory,
            };
            if (dlg.ShowDialog(_owner()) != DialogResult.OK) return null;
            target = dlg.FileName;
        }
        var dir = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException(Loc.T("The file has no folder."));
        var temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
            FileOptions.Asynchronous);
        var token = Guid.NewGuid().ToString("N");
        _saves[token] = new PendingSave { TempPath = temp, TargetPath = target, Stream = stream, Track = track };
        LastDir = dir;
        return new Dictionary<string, object>
        {
            ["token"] = token,
            ["path"] = target,
            ["name"] = Path.GetFileName(target),
        };
    }

    public async Task WriteChunkAsync(string token, string data)
    {
        if (!_saves.TryGetValue(token, out var save))
            throw new InvalidOperationException(Loc.T("The save is no longer active."));
        var bytes = Convert.FromBase64String(data);
        await save.Stream.WriteAsync(bytes);
    }

    public object End(string token)
    {
        if (!_saves.Remove(token, out var save))
            throw new InvalidOperationException(Loc.T("The save is no longer active."));
        try
        {
            save.Stream.Dispose();
            if (File.Exists(save.TargetPath))
                File.Replace(save.TempPath, save.TargetPath, null, ignoreMetadataErrors: true);
            else
                File.Move(save.TempPath, save.TargetPath);
        }
        catch (Exception ex)
        {
            try { File.Delete(save.TempPath); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"PDF: temporary save file could not be removed: {save.TempPath}", cleanup);
            }
            AppLog.Warn($"PDF save failed; error rethrown to the caller for {save.TargetPath}.", ex);
            throw;
        }
        if (save.Track) _onTrackedSave?.Invoke(save.TargetPath);
        AppLog.Info($"Saved {Path.GetExtension(save.TargetPath).TrimStart('.').ToUpperInvariant()} file: {save.TargetPath}");
        return new Dictionary<string, object>
        {
            ["path"] = save.TargetPath,
            ["name"] = Path.GetFileName(save.TargetPath),
        };
    }

    public void Abort(string token)
    {
        if (!_saves.Remove(token, out var save)) return;
        try { save.Stream.Dispose(); }
        catch (Exception ex)
        {
            AppLog.Warn($"PDF: aborted save stream could not be disposed: {save.TargetPath}", ex);
        }
        try { File.Delete(save.TempPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"PDF: aborted save file could not be removed: {save.TempPath}", ex);
        }
    }

    public void Dispose()
    {
        foreach (var token in _saves.Keys.ToArray()) Abort(token);
    }
}
