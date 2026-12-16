// PDF workspace: hosts the bundled PDF editor (src/BkCad.PdfApp) in WebView2.
// The page is served from an in-process virtual host (pdf.bkcad.local) mapped to
// the pdf-app\ folder in the program directory, so it runs in a secure context
// without a network server. Opening and saving files go through this class over
// the chrome.webview message bridge (see src/lib/host.js in the PDF app).

using System.Diagnostics;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BkCad.App.Pdf;

internal sealed class PdfWorkspace : Panel
{
    private const string VirtualHost = "pdf.bkcad.local";
    private const string StartUrl = "https://pdf.bkcad.local/index.html";

    private const string PictureFilter = "Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|All files (*.*)|*.*";
    private const string AllFilesFilter = "All files (*.*)|*.*";
    private const string PdfFilter = "PDF documents (*.pdf)|*.pdf|" + PictureFilter;
    private const string SavePdfFilter = "PDF (*.pdf)|*.pdf|" + AllFilesFilter;

    private sealed class PendingSave
    {
        public required string TempPath;
        public required string TargetPath;
        public required FileStream Stream;
    }

    private readonly WebView2 _webView;
    private readonly Label _fallback;
    private readonly Dictionary<string, PendingSave> _saves = new();
    private string? _pendingPath;
    private string _lastDir = "";
    private ThemeMode _theme = ThemeMode.System;
    private bool _ready;
    private bool _started;
    private bool _wantFocus;

    /// <summary>The PDF app reports the open document's name and unsaved state.</summary>
    public event Action<string, bool>? TitleChanged;

    public PdfWorkspace()
    {
        BackColor = ThemeManager.Active.BgApp;
        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = ThemeManager.Active.BgApp,
        };
        _fallback = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
            Padding = new Padding(32),
        };
        Controls.Add(_webView);
        Controls.Add(_fallback);
        ApplyTheme(_theme);
    }

    public bool Dirty { get; private set; }

    /// <summary>Shows and focuses the PDF workspace, starting the web app on first use.</summary>
    public void Activate()
    {
        _wantFocus = true;
        EnsureStarted();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    /// <summary>Queues a file for the PDF app to open; it opens once the app is up.</summary>
    public void OpenPath(string path)
    {
        _pendingPath = path;
        FlushPending();
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        var theme = ThemeManager.Active;
        BackColor = theme.BgApp;
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _webView.DefaultBackgroundColor = theme.BgApp;
        if (_webView.CoreWebView2 == null) return;
        _webView.CoreWebView2.Profile.PreferredColorScheme = mode switch
        {
            ThemeMode.Light => CoreWebView2PreferredColorScheme.Light,
            ThemeMode.Dark => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
    }

    private async void EnsureStarted()
    {
        if (_started) return;
        _started = true;
        var assets = Path.Combine(AppContext.BaseDirectory, "pdf-app");
        if (!File.Exists(Path.Combine(assets, "index.html")))
        {
            ShowFallback(Loc.T("The PDF component is missing. Reinstall BkCad to restore it."));
            return;
        }
        try
        {
            var dataDir = Path.Combine(AppStore.Dir, "pdf-webview");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            if (IsDisposed) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;
            var core = _webView.CoreWebView2;
            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.AreHostObjectsAllowed = false;
            core.SetVirtualHostNameToFolderMapping(VirtualHost, assets,
                CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            ApplyTheme(_theme);
            core.Navigate(StartUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowFallback(Loc.T(
                "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use PDF files."));
        }
        catch (Exception ex)
        {
            ShowFallback(Loc.F("The PDF workspace could not start. {0}", ex.Message));
        }
    }

    private void ShowFallback(string message)
    {
        var theme = ThemeManager.Active;
        _webView.Visible = false;
        _fallback.Text = message;
        _fallback.Font = ChromeStyle.Ui(13);
        _fallback.BackColor = theme.BgApp;
        _fallback.ForeColor = theme.FgMuted;
        _fallback.Visible = true;
    }

    // Bridge -----------------------------------------------------------------

    private void Post(object payload) =>
        _webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));

    private void ReplyOk(string idRaw, object? result) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":true,\"result\":{JsonSerializer.Serialize(result)}}}");

    private void ReplyError(string idRaw, string error) =>
        PostRaw($"{{\"id\":{idRaw},\"ok\":false,\"error\":{JsonSerializer.Serialize(error)}}}");

    private void PostRaw(string json) => _webView.CoreWebView2?.PostWebMessageAsJson(json);

    private void FlushPending()
    {
        if (!_ready || _pendingPath is not { Length: > 0 } path) return;
        _pendingPath = null;
        Post(new { type = "open-path", path });
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
        var type = typeEl.GetString();
        if (!root.TryGetProperty("id", out var idEl))
        {
            OnNotification(type, root);
            return;
        }
        _ = HandleRequestAsync(idEl.GetRawText(), type ?? "", root);
    }

    private void OnNotification(string? type, JsonElement message)
    {
        if (type == "ready")
        {
            _ready = true;
            FlushPending();
            if (_wantFocus && Visible) _webView.Focus();
        }
        else if (type == "title")
        {
            var name = ReadString(message, "name");
            var dirty = ReadBool(message, "dirty");
            Dirty = dirty;
            TitleChanged?.Invoke(name.Length > 0 ? name : Loc.T("Untitled.pdf"), dirty);
        }
    }

    private async Task HandleRequestAsync(string idRaw, string type, JsonElement p)
    {
        try
        {
            switch (type)
            {
                case "open-dialog":
                {
                    // A modal dialog must not run inside WebMessageReceived itself.
                    await Task.Yield();
                    ReplyOk(idRaw, ShowOpenDialog(ReadBool(p, "multi", true)));
                    break;
                }
                case "read-chunk":
                {
                    var text = await ReadChunkAsync(ReadString(p, "path"), ReadLong(p, "offset"),
                        (int)Math.Clamp(ReadLong(p, "length", 512 * 1024), 1, 4 * 1024 * 1024));
                    ReplyOk(idRaw, text);
                    break;
                }
                case "save-begin":
                {
                    await Task.Yield();
                    ReplyOk(idRaw, BeginSave(ReadString(p, "name"), ReadString(p, "path"),
                        ReadBool(p, "ask", true)));
                    break;
                }
                case "save-chunk":
                    await WriteChunkAsync(ReadString(p, "token"), ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                case "save-end":
                    ReplyOk(idRaw, EndSave(ReadString(p, "token")));
                    break;
                case "save-abort":
                    AbortSave(ReadString(p, "token"));
                    ReplyOk(idRaw, null);
                    break;
                case "rename-file":
                    ReplyOk(idRaw, RenameFile(ReadString(p, "path"), ReadString(p, "name")));
                    break;
                case "open-notices":
                    await Task.Yield();
                    OpenNotices();
                    ReplyOk(idRaw, null);
                    break;
                default:
                    ReplyError(idRaw, Loc.T("Unknown request."));
                    break;
            }
        }
        catch (Exception ex)
        {
            ReplyError(idRaw, DescribeError(ex));
        }
    }

    private static string DescribeError(Exception ex)
    {
        if (ex is FileNotFoundException missing && !string.IsNullOrEmpty(missing.FileName))
            return Loc.F("Could not find the file {0}.", missing.FileName);
        if (ex is DirectoryNotFoundException) return Loc.T("The folder could not be found.");
        if (ex is UnauthorizedAccessException) return Loc.T("Access to the file was denied.");
        if (ex.GetType() == typeof(IOException))
            return Loc.T("The file could not be read or written. It may be in use by another program.");
        return ex.Message;
    }

    private static string ReadString(JsonElement p, string name) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool ReadBool(JsonElement p, string name, bool fallback = false) =>
        p.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    private static long ReadLong(JsonElement p, string name, long fallback = 0) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
            ? n
            : fallback;

    // File requests ----------------------------------------------------------

    private List<object> ShowOpenDialog(bool multi)
    {
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Open PDF"),
            Filter = Loc.T(PdfFilter),
            Multiselect = multi,
            CheckFileExists = true,
            InitialDirectory = _lastDir,
        };
        var result = new List<object>();
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return result;
        _lastDir = Path.GetDirectoryName(dlg.FileName) ?? _lastDir;
        foreach (var path in dlg.FileNames)
        {
            long size = 0;
            try { size = new FileInfo(path).Length; } catch (IOException) { }
            result.Add(new Dictionary<string, object>
            {
                ["path"] = path,
                ["name"] = Path.GetFileName(path),
                ["size"] = size,
            });
        }
        return result;
    }

    private static async Task<string> ReadChunkAsync(string path, long offset, int length)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0) fs.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[length];
        var total = 0;
        while (total < length)
        {
            var n = await fs.ReadAsync(buffer.AsMemory(total, length - total));
            if (n == 0) break;
            total += n;
        }
        return total == 0 ? "" : Convert.ToBase64String(buffer, 0, total);
    }

    private object? BeginSave(string name, string path, bool ask)
    {
        string target;
        if (!ask && path.Length > 0)
        {
            target = path;
        }
        else
        {
            var isPdf = name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            using var dlg = new SaveFileDialog
            {
                Title = Loc.T(isPdf ? "Save PDF" : "Save file"),
                Filter = Loc.T(isPdf ? SavePdfFilter : AllFilesFilter),
                FileName = name,
                DefaultExt = Path.GetExtension(name).TrimStart('.'),
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = path.Length > 0 ? Path.GetDirectoryName(path) ?? _lastDir : _lastDir,
            };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return null;
            target = dlg.FileName;
        }
        var dir = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException(Loc.T("The file has no folder."));
        var temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
            FileOptions.Asynchronous);
        var token = Guid.NewGuid().ToString("N");
        _saves[token] = new PendingSave { TempPath = temp, TargetPath = target, Stream = stream };
        _lastDir = dir;
        return new Dictionary<string, object>
        {
            ["token"] = token,
            ["path"] = target,
            ["name"] = Path.GetFileName(target),
        };
    }

    private async Task WriteChunkAsync(string token, string data)
    {
        if (!_saves.TryGetValue(token, out var save))
            throw new InvalidOperationException(Loc.T("The save is no longer active."));
        var bytes = Convert.FromBase64String(data);
        await save.Stream.WriteAsync(bytes);
    }

    private object EndSave(string token)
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
        catch
        {
            try { File.Delete(save.TempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        return new Dictionary<string, object>
        {
            ["path"] = save.TargetPath,
            ["name"] = Path.GetFileName(save.TargetPath),
        };
    }

    private void AbortSave(string token)
    {
        if (!_saves.Remove(token, out var save)) return;
        try { save.Stream.Dispose(); } catch (IOException) { }
        try { File.Delete(save.TempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static object RenameFile(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\'))
            throw new InvalidOperationException(Loc.T("The file name is not valid."));
        var dir = Path.GetDirectoryName(path) ?? throw new InvalidOperationException(Loc.T("The file has no folder."));
        var target = Path.Combine(dir, name);
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, object> { ["path"] = path, ["name"] = Path.GetFileName(path) };
        if (File.Exists(target))
            throw new InvalidOperationException(Loc.F("A file named {0} already exists in that folder.", name));
        File.Move(path, target);
        return new Dictionary<string, object> { ["path"] = target, ["name"] = name };
    }

    private static void OpenNotices()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "pdf-app", "THIRD_PARTY_NOTICES.txt");
        if (!File.Exists(path)) throw new FileNotFoundException(Loc.T("The notices file is missing."));
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var token in _saves.Keys.ToArray()) AbortSave(token);
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
