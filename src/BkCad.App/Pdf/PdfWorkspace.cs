// PDF workspace: hosts the bundled PDF editor (src/BkCad.PdfApp) in WebView2.
// The page is served from an in-process virtual host (pdf.bkcad.local) mapped to
// the pdf-app\ folder in the program directory, so it runs in a secure context
// without a network server. Opening and saving files go through this class over
// the chrome.webview message bridge (see src/lib/host.js in the PDF app).

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.App.Pdf;

internal sealed class PdfWorkspace : Panel
{
    internal const string VirtualHost = "pdf.bkcad.local";
    private const string StartUrl = "https://pdf.bkcad.local/index.html";

    private const string PictureFilter = "Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|All files (*.*)|*.*";
    internal const string AllFilesFilter = "All files (*.*)|*.*";
    private const string PdfFilter = "PDF documents (*.pdf)|*.pdf|" + PictureFilter;
    internal const string SavePdfFilter = "PDF (*.pdf)|*.pdf|" + AllFilesFilter;
    internal const string SaveBk2dFilter = "BkCad dimension file (*.bk2d)|*.bk2d|" + AllFilesFilter;
    internal const string SaveExcelFilter = "Excel workbook (*.xlsx)|*.xlsx|" + AllFilesFilter;

    private const int MaxRecognitionBytes = 24 * 1024 * 1024;
    private const int MaxRecognitionCount = 4;
    private const int MaxDimensionOpens = 4;

    private sealed class PendingRecognition
    {
        public MemoryStream Stream = new();
        public CancellationTokenSource? Cancel;
        public bool Ended;
    }

    private readonly PdfWebView _webView;
    private readonly Label _fallback;
    private readonly PdfSaveHost _saveHost;
    private readonly Dictionary<string, PendingRecognition> _recognitions = new();
    private readonly HashSet<string> _dimensionOpens = new();
    private readonly Queue<object> _pendingPosts = new();
    private static readonly JsonSerializerOptions BridgeJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private ThemeMode _theme = ThemeMode.System;
    private bool _ready;
    private bool _started;
    private bool _starting;
    private bool _wantFocus;
    private TaskCompletionSource<bool>? _saveWait;
    private readonly Dictionary<string, TaskCompletionSource<string>> _exports = new();
    private TaskCompletionSource<bool>? _importWait;
    private string? _importToken;
    private Dictionary<string, string> _shortcuts;

    internal static string ResolveDimensionLogUser(string? signedInUser, string? windowsUser)
    {
        var user = (signedInUser ?? "").Trim();
        if (user.Length == 0) user = (windowsUser ?? "").Trim();
        return user.Length > 128 ? user[..128] : user;
    }

    private static string DimensionLogUser() =>
        ResolveDimensionLogUser(RoamService.Shared.Username, Environment.UserName);

    private Dictionary<string, object> BeginRecognition()
    {
        if (_recognitions.Count >= MaxRecognitionCount)
            throw new InvalidOperationException(Loc.T("Too many dimension recognition requests are open."));
        var token = Guid.NewGuid().ToString("N");
        _recognitions[token] = new PendingRecognition();
        return new Dictionary<string, object> { ["token"] = token };
    }

    private void WriteRecognitionChunk(string token, string data)
    {
        if (!_recognitions.TryGetValue(token, out var entry) || entry.Ended)
            throw new InvalidOperationException(Loc.T("The dimension recognition request is no longer active."));
        var bytes = Convert.FromBase64String(data);
        if (entry.Stream.Length + bytes.Length > MaxRecognitionBytes)
            throw new InvalidOperationException(
                Loc.F("The drawing image is too large (limit {0} MB).", MaxRecognitionBytes / 1024 / 1024));
        entry.Stream.Write(bytes, 0, bytes.Length);
    }

    private MemoryStream EndRecognition(string token, out CancellationTokenSource cancel)
    {
        if (!_recognitions.TryGetValue(token, out var entry) || entry.Ended)
            throw new InvalidOperationException(Loc.T("The dimension recognition request is no longer active."));
        if (entry.Stream.Length == 0)
        {
            _recognitions.Remove(token);
            entry.Stream.Dispose();
            throw new InvalidOperationException(Loc.T("The drawing image is empty."));
        }
        entry.Ended = true;
        cancel = new CancellationTokenSource();
        entry.Cancel = cancel;
        return entry.Stream;
    }

    private void AbortRecognition(string token)
    {
        if (!_recognitions.Remove(token, out var entry)) return;
        if (!entry.Ended)
        {
            entry.Stream.Dispose();
            return;
        }
        try { entry.Cancel?.Cancel(); }
        catch (ObjectDisposedException)
        {
            // The recognition already finished.
        }
    }

    private static readonly object EnvGate = new();
    private static string? _envDir;
    private static Task<CoreWebView2Environment>? _envTask;

    /// <summary>The PDF app reports the open document's name and unsaved state.</summary>
    public event Action<string, bool>? TitleChanged;

    /// <summary>The PDF app entered or left its pure viewing page (no ribbon or edit menu).</summary>
    public event Action? ViewingChanged;

    /// <summary>The file the workspace is showing, when it came from or was saved to a file.</summary>
    public string? CurrentPath { get; private set; }

    public PdfWorkspace()
    {
        Title = Loc.T("Untitled.pdf");
        _shortcuts = ModuleShortcuts.ToPayload(AppStore.LoadModuleShortcuts()[ModuleKind.Pdf]);
        BackColor = ModuleTheme.Ui(ModuleKind.Pdf).BgApp;
        _saveHost = new PdfSaveHost(() => FindForm(), path => CurrentPath = path);
        _webView = new PdfWebView
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = ModuleTheme.Ui(ModuleKind.Pdf).BgApp,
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

    /// <summary>Whether the PDF app has an edit it can undo (its Undo button is on).</summary>
    public bool CanUndo { get; private set; }

    /// <summary>Whether the PDF app has an edit it can redo (its Redo button is on).</summary>
    public bool CanRedo { get; private set; }

    /// <summary>
    /// Whether the PDF app shows its pure viewing page: the host title bar then leaves out
    /// the Edit menu and the Save/Undo/Redo tools until the user chooses Edit in the page.
    /// </summary>
    public bool Viewing { get; private set; }

    /// <summary>The open document's name as its window tab shows it.</summary>
    public string Title { get; private set; } = "Untitled.pdf";

    /// <summary>Whether the window still holds only its starting blank document.</summary>
    public bool IsBlank => CurrentPath == null && !Dirty;

    /// <summary>Lets the module show its own Open dialog and hand the picks out to its windows.</summary>
    internal Func<bool, object?>? OpenDialogRequested;

    /// <summary>Shows and focuses the PDF workspace, starting the web app on first use.</summary>
    public void Activate()
    {
        _wantFocus = true;
        EnsureStarted();
        // A view that lost its compositing surface paints nothing while its page keeps
        // running, and the unchanged size never makes WebView2 rebuild that surface.
        if (_webView.CoreWebView2 != null) _webView.RefreshSurface();
        if (_webView.CoreWebView2 != null) _webView.Focus();
    }

    /// <summary>Queues a file for the PDF app to open; it opens once the app is up.</summary>
    public void OpenPath(string path)
    {
        CurrentPath = path;
        Send(new { type = "open-path", path });
    }

    /// <summary>Hands files picked in the Open dialog (pictures) to the PDF app to turn into a PDF.</summary>
    public void OpenItems(IReadOnlyList<Dictionary<string, object>> items)
    {
        if (items.Count == 0) return;
        Send(new { type = "open-paths", items });
    }

    /// <summary>
    /// Asks the PDF app to save its open document when it has unsaved changes, through the save
    /// dialog when it has no file yet. True when the document is saved; a cancelled or failed
    /// save leaves it dirty.
    /// </summary>
    public async Task<bool> SaveAsync() => !Dirty || await SaveCommandAsync();

    /// <summary>
    /// Saves the open document now, as the Save command does: over its own file, or through the
    /// save dialog when it has none.
    /// </summary>
    public async Task<bool> SaveCommandAsync()
    {
        if (_webView.CoreWebView2 == null || !_ready) return false;
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _saveWait?.TrySetResult(false);
        _saveWait = wait;
        Post(new { type = "save" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var cancel = timeout.Token.Register(() => wait.TrySetResult(false));
        return await wait.Task;
    }

    /// <summary>Asks the PDF app to close its document and show a blank one.</summary>
    public void RequestClose()
    {
        CurrentPath = null;
        if (Viewing)
        {
            Viewing = false;
            ViewingChanged?.Invoke();
        }
        Send(new { type = "close" });
    }

    /// <summary>
    /// Asks the page to write its document, history and view into the shared transfer store.
    /// The returned token stays valid until the receiving window finishes importing it.
    /// </summary>
    public async Task<string> ExportTransferAsync()
    {
        if (IsDisposed || _fallback.Visible)
            throw new InvalidOperationException(Loc.T("The PDF workspace is not available."));
        var token = Guid.NewGuid().ToString("N");
        var wait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _exports[token] = wait;
        try
        {
            Send(new { type = "transfer-export", token });
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var cancel = timeout.Token.Register(() =>
                wait.TrySetException(new TimeoutException(Loc.T("The PDF could not be moved to a new window."))));
            return await wait.Task;
        }
        catch
        {
            PdfTransfers.Release(token);
            throw;
        }
        finally
        {
            _exports.Remove(token);
        }
    }

    /// <summary>Replaces this window's page with the document stored under <paramref name="token"/>.</summary>
    public async Task ImportTransferAsync(string token)
    {
        if (IsDisposed || _fallback.Visible)
            throw new InvalidOperationException(Loc.T("The PDF workspace is not available."));
        if (!PdfTransfers.TryGet(token, out var entry) || entry == null)
            throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
        if (_importWait != null)
            throw new InvalidOperationException(Loc.T("Another PDF transfer is already in progress."));
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _importWait = wait;
        _importToken = token;
        try
        {
            Send(new { type = "transfer-import", token });
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var cancel = timeout.Token.Register(() =>
                wait.TrySetException(new TimeoutException(Loc.T("The PDF could not be moved to a new window."))));
            await wait.Task;
            CurrentPath = ReadTransferPath(entry.MetaJson);
        }
        catch
        {
            CurrentPath = null;
            throw;
        }
        finally
        {
            if (ReferenceEquals(_importWait, wait))
            {
                _importWait = null;
                _importToken = null;
            }
            PdfTransfers.Release(token);
        }
    }

    private static string? ReadTransferPath(string metaJson)
    {
        try
        {
            using var meta = JsonDocument.Parse(metaJson);
            if (meta.RootElement.ValueKind == JsonValueKind.Object &&
                meta.RootElement.TryGetProperty("path", out var path) &&
                path.ValueKind == JsonValueKind.String)
            {
                var value = path.GetString();
                return string.IsNullOrEmpty(value) ? null : value;
            }
        }
        catch (JsonException)
        {
            // A transfer without readable metadata still has its document bytes.
        }
        return null;
    }

    // A message that arrives while the page is still starting is sent once it reports ready.
    private void Send(object payload)
    {
        EnsureStarted();
        if (_ready) Post(payload);
        else _pendingPosts.Enqueue(payload);
    }

    /// <summary>Runs a command of the PDF app by ribbon id, as its own ribbon buttons do.</summary>
    public void RunCommand(string command) => Send(new { type = "command", command });

    internal void ApplyShortcuts(IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        _shortcuts = ModuleShortcuts.ToPayload(ModuleShortcuts.Normalize(ModuleKind.Pdf, shortcuts));
        if (_ready) Post(new { type = "shortcuts", shortcuts = _shortcuts });
    }

    // WebView2 refuses a second environment with different options for one data
    // folder, so every window of the process shares a single one.
    internal static Task<CoreWebView2Environment> SharedEnvironmentAsync(string dataDir)
    {
        lock (EnvGate)
        {
            if (_envTask != null && _envTask.Status is not (TaskStatus.Faulted or TaskStatus.Canceled) &&
                string.Equals(_envDir, dataDir, StringComparison.OrdinalIgnoreCase))
                return _envTask;
            _envDir = dataDir;
            _envTask = CoreWebView2Environment.CreateAsync(null, dataDir);
            return _envTask;
        }
    }

    internal static bool TryGetLocalFilePath(string? raw, out string fullPath)
    {
        fullPath = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return false;
        try
        {
            if (text.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return false;
            if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || !uri.IsFile) return false;
                text = uri.LocalPath;
            }
            text = Environment.ExpandEnvironmentVariables(text);
            if (!Path.IsPathFullyQualified(text)) return false;
            fullPath = Path.GetFullPath(text);
            return true;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or NotSupportedException
            or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool TryGetLocalDirectory(string? source, out string directory)
    {
        directory = "";
        if (!TryGetLocalFilePath(source, out var local)) return false;
        var dir = Path.GetDirectoryName(local);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        directory = dir;
        return true;
    }

    /// <summary>
    /// Where a save dialog starts: beside a locally opened file; otherwise the configured
    /// default folder (created when missing), then the Desktop, then the last used folder.
    /// </summary>
    internal static string ResolveInitialSaveDirectory(string? source, string? configuredDefault, string lastDir)
    {
        if (TryGetLocalDirectory(source, out var sourceDir)) return sourceDir;
        if (TryEnsureDirectory(configuredDefault, out var configuredDir)) return configuredDir;
        var desktop = AppStore.DefaultPdfSaveDirectory;
        if (TryEnsureDirectory(desktop, out var desktopDir)) return desktopDir;
        if (TryExistingDirectory(lastDir, out var last)) return last;
        return desktop;
    }

    private static bool TryEnsureDirectory(string? raw, out string directory)
    {
        directory = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var text = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (!Path.IsPathFullyQualified(text)) return false;
            var full = Path.GetFullPath(text);
            if (!Directory.Exists(full)) Directory.CreateDirectory(full);
            directory = full;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn($"PDF: save folder '{raw}' is not usable.", ex);
            return false;
        }
    }

    private static bool TryExistingDirectory(string? raw, out string directory)
    {
        directory = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var text = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (!Path.IsPathFullyQualified(text)) return false;
            var full = Path.GetFullPath(text);
            if (!Directory.Exists(full)) return false;
            directory = full;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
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
        if (_started || _starting) return;
        _starting = true;
        try
        {
            var assets = Path.Combine(AppContext.BaseDirectory, "pdf-app");
            if (!File.Exists(Path.Combine(assets, "index.html")))
            {
                AppLog.Error("PDF workspace unavailable: pdf-app/index.html is missing.");
                ShowFallback(Loc.T("The PDF component is missing. Reinstall BkCad to restore it."));
                return;
            }
            try
            {
                var dataDir = Path.Combine(AppStore.Dir, "pdf-webview");
                Directory.CreateDirectory(dataDir);
                var env = await SharedEnvironmentAsync(dataDir);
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
                _started = true;
            }
            catch (WebView2RuntimeNotFoundException)
            {
                AppLog.Error("PDF workspace unavailable: WebView2 runtime not found.");
                ShowFallback(Loc.T(
                    "The Microsoft Edge WebView2 runtime is not installed. Install it from https://aka.ms/webview2 to use PDF files."));
            }
            catch (Exception ex)
            {
                AppLog.Error("PDF workspace failed to start.", ex);
                ShowFallback(Loc.F("The PDF workspace could not start. {0}", ex.Message));
            }
        }
        finally
        {
            _starting = false;
        }
    }

    private void ShowFallback(string message)
    {
        var theme = ModuleTheme.Ui(ModuleKind.Pdf);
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

    private void PostRaw(string json)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostRaw(json)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
                // The dispatcher is shutting down; there is nobody left to answer.
            }
            return;
        }
        _webView.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            AppLog.Warn("PDF: malformed message from the page was ignored.", ex);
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
            AppLog.Info("PDF workspace ready.");
            Post(new { type = "shortcuts", shortcuts = _shortcuts });
            while (_pendingPosts.Count > 0) Post(_pendingPosts.Dequeue());
            if (_wantFocus && Visible) _webView.Focus();
        }
        else if (type == "title")
        {
            var name = ReadString(message, "name");
            var dirty = ReadBool(message, "dirty");
            Dirty = dirty;
            CanUndo = ReadBool(message, "canUndo");
            CanRedo = ReadBool(message, "canRedo");
            Title = name.Length > 0 ? name : Loc.T("Untitled.pdf");
            TitleChanged?.Invoke(Title, dirty);
        }
        else if (type == "view-mode")
        {
            var viewing = ReadBool(message, "viewing");
            if (Viewing == viewing) return;
            Viewing = viewing;
            ViewingChanged?.Invoke();
        }
        else if (type == "save-done")
        {
            var wait = _saveWait;
            _saveWait = null;
            wait?.TrySetResult(ReadBool(message, "saved"));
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
                    var multi = ReadBool(p, "multi", true);
                    ReplyOk(idRaw, OpenDialogRequested is { } pick ? pick(multi) : ShowOpenDialog(multi));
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
                    ReplyOk(idRaw, _saveHost.Begin(ReadString(p, "name"), ReadString(p, "path"),
                        ReadString(p, "source"), ReadBool(p, "ask", true), ReadBool(p, "track", true)));
                    break;
                }
                case "save-chunk":
                    await _saveHost.WriteChunkAsync(ReadString(p, "token"), ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                case "save-end":
                    ReplyOk(idRaw, _saveHost.End(ReadString(p, "token")));
                    break;
                case "save-abort":
                    _saveHost.Abort(ReadString(p, "token"));
                    ReplyOk(idRaw, null);
                    break;
                case "recognize-access":
                {
                    // Dimension recognition has its own account entitlement; check before the
                    // page renders or uploads anything. A fresh check also picks up backend
                    // changes without restarting the app.
                    var refusal = await DimensionAccess.RefusalMessageAsync();
                    if (refusal.Length > 0) ReplyError(idRaw, refusal);
                    else ReplyOk(idRaw, true);
                    break;
                }
                case "recognize-begin":
                    ReplyOk(idRaw, BeginRecognition());
                    break;
                case "recognize-chunk":
                    WriteRecognitionChunk(ReadString(p, "token"), ReadString(p, "data"));
                    ReplyOk(idRaw, true);
                    break;
                case "recognize-end":
                {
                    var token = ReadString(p, "token");
                    var recognition = EndRecognition(token, out var cancel);
                    using (recognition)
                    {
                        var page = (int)Math.Clamp(ReadLong(p, "page", 1), 1, 100_000);
                        var fileName = ReadString(p, "fileName");
                        var started = Environment.TickCount64;
                        AppLog.Info($"PDF dimension recognition: {fileName} page {page}, sending {recognition.Length / 1024} KB image.");
                        try
                        {
                            var result = await ErpTranslateClient.Shared
                                .RecognizeDimensionsAsync(recognition.ToArray(), page, fileName,
                                    progress => PostRaw(JsonSerializer.Serialize(new
                                    {
                                        type = "recognize-progress",
                                        token,
                                        progress,
                                    }, BridgeJson)),
                                    cancel.Token);
                            var elapsed = Environment.TickCount64 - started;
                            var toleranceNote = result.DefaultTolerance is { } tolerance
                                ? $", default tolerance {tolerance.Kind}/{tolerance.Source} filled {tolerance.AppliedCount}" : "";
                            AppLog.Info($"PDF dimension recognition: {fileName} page {page}, " +
                                $"{result.Dimensions.Count} dimension(s){(result.Truncated ? " (truncated)" : "")}{toleranceNote}, " +
                                $"server {result.ElapsedMs} ms, total {elapsed} ms.");
                            ReplyOk(idRaw, JsonSerializer.SerializeToNode(result, BridgeJson));
                        }
                        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                        {
                            AppLog.Info($"PDF dimension recognition: {fileName} page {page}, cancelled after {Environment.TickCount64 - started} ms.");
                            ReplyError(idRaw, Loc.T("Dimension recognition was cancelled."));
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"PDF dimension recognition failed: {fileName} page {page}, " +
                                $"{Environment.TickCount64 - started} ms: {ex.GetType().Name}: {ex.Message}");
                            ReplyError(idRaw, DescribeError(ex));
                        }
                        finally
                        {
                            _recognitions.Remove(token);
                            cancel.Dispose();
                        }
                    }
                    break;
                }
                case "recognize-abort":
                    AbortRecognition(ReadString(p, "token"));
                    ReplyOk(idRaw, null);
                    break;
                case "dimension-open-begin":
                {
                    if (_dimensionOpens.Count >= MaxDimensionOpens)
                        throw new InvalidOperationException(Loc.T("Too many dimension windows are being opened."));
                    if (!p.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
                    if (JsonNode.Parse(meta.GetRawText()) is not JsonObject snapshotMeta)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
                    snapshotMeta["user"] = DimensionLogUser();
                    var lengths = ReadLongArray(p, "lengths");
                    var expectedBuffers = 1;
                    if (meta.TryGetProperty("pages", out var pages) && pages.ValueKind != JsonValueKind.Null)
                    {
                        if (pages.ValueKind != JsonValueKind.Array || pages.GetArrayLength() == 0)
                            throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
                        expectedBuffers = pages.GetArrayLength();
                    }
                    if (lengths.Count != expectedBuffers)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
                    var token = Guid.NewGuid().ToString("N");
                    try
                    {
                        PdfTransfers.Create(token, snapshotMeta.ToJsonString(), lengths);
                    }
                    catch
                    {
                        PdfTransfers.Release(token);
                        throw;
                    }
                    _dimensionOpens.Add(token);
                    ReplyOk(idRaw, new Dictionary<string, object> { ["token"] = token });
                    break;
                }
                case "dimension-open-chunk":
                {
                    var token = ReadString(p, "token");
                    if (!_dimensionOpens.Contains(token) ||
                        !PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    transfer.Append(Convert.FromBase64String(ReadString(p, "data")));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "dimension-open-end":
                {
                    var token = ReadString(p, "token");
                    if (!_dimensionOpens.Remove(token))
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    if (!PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    try
                    {
                        transfer.CompleteWrite();
                        DimensionWindow.Open(FindForm(), token);
                    }
                    catch
                    {
                        PdfTransfers.Release(token);
                        throw;
                    }
                    ReplyOk(idRaw, null);
                    break;
                }
                case "dimension-open-fail":
                {
                    var token = ReadString(p, "token");
                    if (_dimensionOpens.Remove(token)) PdfTransfers.Release(token);
                    ReplyOk(idRaw, null);
                    break;
                }
                case "rename-file":
                    ReplyOk(idRaw, RenameFile(ReadString(p, "path"), ReadString(p, "name")));
                    break;
                case "clipboard-write":
                {
                    await Task.Yield();
                    AppClipboard.WritePayload(ReadString(p, "data"), ReadString(p, "text"));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "clipboard-read":
                {
                    await Task.Yield();
                    var (data, text) = AppClipboard.Read();
                    ReplyOk(idRaw, new Dictionary<string, object> { ["data"] = data, ["text"] = text });
                    break;
                }
                case "open-notices":
                    await Task.Yield();
                    OpenNotices();
                    ReplyOk(idRaw, null);
                    break;
                case "transfer-export-begin":
                {
                    var token = ReadString(p, "token");
                    if (!_exports.ContainsKey(token))
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    if (!p.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
                    var lengths = ReadLongArray(p, "lengths");
                    PdfTransfers.Create(token, meta.GetRawText(), lengths);
                    ReplyOk(idRaw, null);
                    break;
                }
                case "transfer-export-chunk":
                {
                    var token = ReadString(p, "token");
                    if (!_exports.ContainsKey(token) || !PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    transfer.Append(Convert.FromBase64String(ReadString(p, "data")));
                    ReplyOk(idRaw, true);
                    break;
                }
                case "transfer-export-end":
                {
                    var token = ReadString(p, "token");
                    if (!_exports.TryGetValue(token, out var exportWait))
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    if (!PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    transfer.CompleteWrite();
                    ReplyOk(idRaw, null);
                    exportWait.TrySetResult(token);
                    break;
                }
                case "transfer-export-fail":
                {
                    var token = ReadString(p, "token");
                    var error = ReadString(p, "error");
                    PdfTransfers.Release(token);
                    if (_exports.TryGetValue(token, out var exportWait))
                        exportWait.TrySetException(new InvalidOperationException(
                            error.Length > 0 ? error : Loc.T("The PDF could not be moved to a new window.")));
                    ReplyOk(idRaw, null);
                    break;
                }
                case "transfer-import-info":
                {
                    var token = ReadString(p, "token");
                    if (!PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    var meta = JsonNode.Parse(transfer.MetaJson);
                    ReplyOk(idRaw, new Dictionary<string, object?>
                    {
                        ["meta"] = meta,
                        ["lengths"] = transfer.Lengths,
                    });
                    break;
                }
                case "transfer-import-chunk":
                {
                    var token = ReadString(p, "token");
                    if (!PdfTransfers.TryGet(token, out var transfer) || transfer == null)
                        throw new InvalidOperationException(Loc.T("The PDF transfer is no longer active."));
                    var offset = ReadLong(p, "offset");
                    var length = (int)Math.Clamp(ReadLong(p, "length", 512 * 1024), 1, 4 * 1024 * 1024);
                    ReplyOk(idRaw, transfer.ReadChunk(offset, length));
                    break;
                }
                case "transfer-import-result":
                {
                    var token = ReadString(p, "token");
                    var ok = ReadBool(p, "ok");
                    var error = ReadString(p, "error");
                    var wait = _importWait;
                    if (wait == null || !string.Equals(_importToken, token, StringComparison.Ordinal))
                    {
                        ReplyOk(idRaw, null);
                        break;
                    }
                    _importWait = null;
                    _importToken = null;
                    ReplyOk(idRaw, null);
                    if (ok) wait.TrySetResult(true);
                    else wait.TrySetException(new InvalidOperationException(
                        error.Length > 0 ? error : Loc.T("The PDF could not be moved to a new window.")));
                    break;
                }
                default:
                    ReplyError(idRaw, Loc.T("Unknown request."));
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"PDF request {type} failed: {ex.GetType().Name}: {ex.Message}");
            ReplyError(idRaw, DescribeError(ex));
        }
    }

    internal static string DescribeError(Exception ex)
    {
        if (ex is FileNotFoundException missing && !string.IsNullOrEmpty(missing.FileName))
            return Loc.F("Could not find the file {0}.", missing.FileName);
        if (ex is DirectoryNotFoundException) return Loc.T("The folder could not be found.");
        if (ex is UnauthorizedAccessException) return Loc.T("Access to the file was denied.");
        if (ex.GetType() == typeof(IOException))
            return Loc.T("The file could not be read or written. It may be in use by another program.");
        return ex.Message;
    }

    internal static string ReadString(JsonElement p, string name) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static bool ReadBool(JsonElement p, string name, bool fallback = false) =>
        p.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    internal static long ReadLong(JsonElement p, string name, long fallback = 0) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
            ? n
            : fallback;

    internal static List<long> ReadLongArray(JsonElement p, string name)
    {
        if (!p.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
        var values = new List<long>();
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var n) || n < 0)
                throw new InvalidOperationException(Loc.T("The PDF transfer is invalid."));
            values.Add(n);
        }
        return values;
    }

    // File requests ----------------------------------------------------------

    private List<Dictionary<string, object>> ShowOpenDialog(bool multi)
    {
        var lastDir = _saveHost.LastDir;
        var result = PickOpenFiles(FindForm(), multi, ref lastDir);
        _saveHost.LastDir = lastDir;
        return result;
    }

    /// <summary>The module's Open dialog: PDF documents and pictures, as the page's Open command takes.</summary>
    internal static List<Dictionary<string, object>> PickOpenFiles(object? owner, bool multi, ref string lastDir)
    {
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("Open PDF"),
            Filter = Loc.T(PdfFilter),
            Multiselect = multi,
            CheckFileExists = true,
            InitialDirectory = lastDir,
        };
        var result = new List<Dictionary<string, object>>();
        if (dlg.ShowDialog(owner) != DialogResult.OK) return result;
        lastDir = Path.GetDirectoryName(dlg.FileName) ?? lastDir;
        foreach (var path in dlg.FileNames)
        {
            long size = 0;
            try { size = new FileInfo(path).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"PDF: file size could not be read for {path}.", ex);
            }
            result.Add(new Dictionary<string, object>
            {
                ["path"] = path,
                ["name"] = Path.GetFileName(path),
                ["size"] = size,
            });
        }
        return result;
    }

    private async Task<string> ReadChunkAsync(string path, long offset, int length)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset == 0 && path.Length > 0)
        {
            if (!SamePath(CurrentPath, path)) AppLog.Info($"Opened PDF: {path}");
            CurrentPath = path;
        }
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

    private object RenameFile(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\'))
            throw new InvalidOperationException(Loc.T("The file name is not valid."));
        if (!TryGetLocalFilePath(path, out var localPath))
            throw new InvalidOperationException(Loc.T("The file has no folder."));
        var dir = Path.GetDirectoryName(localPath) ?? throw new InvalidOperationException(Loc.T("The file has no folder."));
        var target = Path.Combine(dir, name);
        if (string.Equals(Path.GetFullPath(target), localPath, StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, object> { ["path"] = localPath, ["name"] = Path.GetFileName(localPath) };
        if (File.Exists(target))
            throw new InvalidOperationException(Loc.F("A file named {0} already exists in that folder.", name));
        File.Move(localPath, target);
        if (SamePath(CurrentPath, localPath)) CurrentPath = target;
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
            _saveWait?.TrySetResult(false);
            _saveWait = null;
            foreach (var token in _exports.Keys.ToArray())
            {
                _exports[token].TrySetCanceled();
                PdfTransfers.Release(token);
            }
            _exports.Clear();
            _importWait?.TrySetCanceled();
            _importWait = null;
            _importToken = null;
            _saveHost.Dispose();
            foreach (var token in _dimensionOpens.ToArray()) PdfTransfers.Release(token);
            _dimensionOpens.Clear();
            foreach (var token in _recognitions.Keys.ToArray()) AbortRecognition(token);
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
