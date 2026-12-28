using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Erp;
using BkCad.App.Pdf;
using Microsoft.Web.WebView2.Core;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class ErpWorkspaceThemeTests
{
    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Mirrors the ERP page contract: App.razor defines the host helpers and exposes
    // pending-theme consumption until the Blazor circuit registers its bridge.
    private const string StubHtml = """
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8" />
        <title>ERP stub</title>
        <script>
            window.bkDesktopIsHost = function () { return typeof window.__bkcadErpSession === "function"; };
            window.__bkcadErpThemeClasses = ['skyblue', 'darkblue', 'teal', 'warm', 'grey', 'purple', 'indigo', 'pink', 'cyan', 'green', 'darkpurple', 'amber', 'dark'];
            window.bkDesktopPaintTheme = function (css) {
                try {
                    var body = document.body;
                    if (!body) return;
                    window.__bkcadErpThemeClasses.forEach(function (c) { body.classList.remove(c); });
                    if (css && css !== 'default') body.classList.add(css);
                } catch (e) { }
            };
            window.bkDesktopApplyTheme = function (value, css) {
                try {
                    window.__bkcadErpPendingTheme = { value: value, css: css };
                    window.bkDesktopPaintTheme(css);
                    if (window.__bkcadErpThemeBridge) {
                        window.__bkcadErpPendingTheme = null;
                        var p = window.__bkcadErpThemeBridge.invokeMethodAsync("ApplyDesktopTheme", value);
                        if (p && p.catch) p.catch(function () { });
                    }
                } catch (e) { }
            };
            window.bkDesktopRegisterThemeBridge = function (bridge, id) {
                window.__bkcadErpThemeBridge = bridge;
                window.__bkcadErpThemeBridgeId = id;
                var pending = window.__bkcadErpPendingTheme;
                if (pending) {
                    window.__bkcadErpPendingTheme = null;
                    try {
                        var p = bridge.invokeMethodAsync("ApplyDesktopTheme", pending.value);
                        if (p && p.catch) p.catch(function () { });
                    } catch (e) { }
                }
            };
            window.bkDesktopUnregisterThemeBridge = function (id) {
                if (window.__bkcadErpThemeBridgeId === id) {
                    window.__bkcadErpThemeBridge = null;
                    window.__bkcadErpThemeBridgeId = null;
                }
            };
            window.__invoked = [];
            window.__simHost = null;
            window.__simRegistered = false;
            setTimeout(function () {
                window.__simHost = window.bkDesktopIsHost();
                if (!window.__simHost) return;
                window.bkDesktopRegisterThemeBridge({
                    invokeMethodAsync: function (name, value) {
                        window.__invoked.push([name, value]);
                        return Promise.resolve();
                    }
                }, 'stub-bridge');
                window.__simRegistered = true;
            }, 400);
        </script>
        </head>
        <body><h1>ERP stub</h1></body>
        </html>
        """;

    private const string StateExpression = """
        JSON.stringify({
          ready: document.readyState,
          host: typeof window.bkDesktopIsHost === 'function' ? window.bkDesktopIsHost() : null,
          registered: window.__simRegistered === true,
          className: document.body ? document.body.className : '',
          invoked: window.__invoked || []
        })
        """;

    [Fact]
    public async Task ErpWorkspacePushesMappedThemeThroughDesktopBridge()
    {
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var stubPath = Path.Combine(root, "erp-stub.html");
        File.WriteAllText(stubPath, StubHtml);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousUrl = Environment.GetEnvironmentVariable("BkCad_ERP_URL");
        var previousMode = ThemeManager.Mode;
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        Environment.SetEnvironmentVariable("BkCad_ERP_URL", new Uri(stubPath).AbsoluteUri);
        try
        {
            await UiHost.RunAsync(async () =>
            {
                ThemeManager.Set(ThemeMode.Light);
                using var form = new Form
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1000, 700),
                };
                var workspace = new ErpWorkspace { Dock = DockStyle.Fill };
                form.Controls.Add(workspace);
                form.Show();
                try
                {
                    workspace.Activate();
                    var webView = (PdfWebView)typeof(ErpWorkspace).GetField("_webView", AnyInstance)!.GetValue(workspace)!;
                    CoreWebView2? core = null;
                    for (var i = 0; i < 80 && core == null; i++)
                    {
                        await Task.Delay(200);
                        core = webView.CoreWebView2;
                    }
                    Assert.NotNull(core);
                    var web = core!;

                    // Defaults: light mode maps to Minimal grey (5); the first push arrives
                    // before the bridge registers, so the pending value must be replayed.
                    var initial = await WaitForStateAsync(web,
                        r => r.GetProperty("ready").GetString() == "complete" &&
                             r.TryGetProperty("host", out var host) && host.ValueKind == JsonValueKind.True &&
                             r.GetProperty("registered").GetBoolean() &&
                             r.GetProperty("className").GetString() == "grey" &&
                             InvokedValues(r).SequenceEqual(new[] { 5 }),
                        "initial grey theme with pending replay");
                    Assert.Equal(new[] { 5 }, InvokedValues(Parse(initial)));
                    Assert.All(InvokedCalls(Parse(initial)), call => Assert.Equal("ApplyDesktopTheme", call.Name));

                    // Applying the same resolved dark/light value again is not a change.
                    workspace.ApplyTheme(ThemeMode.Light);
                    await Task.Delay(250);
                    Assert.Equal(new[] { 5 }, InvokedValues(Parse(await EvalTextAsync(web, StateExpression))));

                    // Switching BkCad to dark pushes Starry black (13) through the live bridge.
                    ThemeManager.Set(ThemeMode.Dark);
                    workspace.ApplyTheme(ThemeMode.Dark);
                    await WaitForStateAsync(web,
                        r => r.GetProperty("className").GetString() == "dark" &&
                             InvokedValues(r).SequenceEqual(new[] { 5, 13 }),
                        "dark theme push after switching BkCad to dark");

                    // Custom mapping saved from Options takes effect immediately.
                    Assert.True(ErpThemeStore.Save(new ErpThemeSettings(true, ErpTheme.Skyblue, ErpTheme.Indigo)));
                    await WaitForStateAsync(web,
                        r => r.GetProperty("className").GetString() == "indigo" &&
                             InvokedValues(r).SequenceEqual(new[] { 5, 13, 7 }),
                        "custom dark mapping Indigo");
                    ThemeManager.Set(ThemeMode.Light);
                    workspace.ApplyTheme(ThemeMode.Light);
                    await WaitForStateAsync(web,
                        r => r.GetProperty("className").GetString() == "skyblue" &&
                             InvokedValues(r).SequenceEqual(new[] { 5, 13, 7, 1 }),
                        "custom light mapping Skyblue");

                    // Turning follow off stops pushes while keeping what is shown.
                    Assert.True(ErpThemeStore.Save(new ErpThemeSettings(false, ErpTheme.Skyblue, ErpTheme.Indigo)));
                    ThemeManager.Set(ThemeMode.Dark);
                    workspace.ApplyTheme(ThemeMode.Dark);
                    await Task.Delay(350);
                    var paused = Parse(await EvalTextAsync(web, StateExpression));
                    Assert.Equal("skyblue", paused.GetProperty("className").GetString());
                    Assert.Equal(new[] { 5, 13, 7, 1 }, InvokedValues(paused));

                    // Turning follow back on syncs the current mode again.
                    Assert.True(ErpThemeStore.Save(new ErpThemeSettings(true, ErpTheme.Skyblue, ErpTheme.Indigo)));
                    await WaitForStateAsync(web,
                        r => r.GetProperty("className").GetString() == "indigo" &&
                             InvokedValues(r).SequenceEqual(new[] { 5, 13, 7, 1, 7 }),
                        "re-enabled theme sync");
                }
                finally
                {
                    try { workspace.Dispose(); } catch { }
                    try { if (!form.IsDisposed) form.Close(); } catch { try { form.Dispose(); } catch { } }
                    ThemeManager.Set(previousMode);
                }
            }, TimeSpan.FromSeconds(120));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            Environment.SetEnvironmentVariable("BkCad_ERP_URL", previousUrl);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task ErpWorkspacePageThemePickStopsFollowingAppTheme()
    {
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var stubPath = Path.Combine(root, "erp-stub.html");
        File.WriteAllText(stubPath, StubHtml);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousUrl = Environment.GetEnvironmentVariable("BkCad_ERP_URL");
        var previousMode = ThemeManager.Mode;
        var originalSettings = ErpThemeStore.Load();
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        Environment.SetEnvironmentVariable("BkCad_ERP_URL", new Uri(stubPath).AbsoluteUri);
        try
        {
            await UiHost.RunAsync(async () =>
            {
                ThemeManager.Set(ThemeMode.Light);
                Assert.True(ErpThemeStore.Save(new ErpThemeSettings(true, ErpTheme.Skyblue, ErpTheme.Indigo)));
                using var form = new Form
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1000, 700),
                };
                var workspace = new ErpWorkspace { Dock = DockStyle.Fill };
                form.Controls.Add(workspace);
                form.Show();
                try
                {
                    workspace.Activate();
                    var webView = (PdfWebView)typeof(ErpWorkspace).GetField("_webView", AnyInstance)!.GetValue(workspace)!;
                    CoreWebView2? core = null;
                    for (var i = 0; i < 80 && core == null; i++)
                    {
                        await Task.Delay(200);
                        core = webView.CoreWebView2;
                    }
                    Assert.NotNull(core);
                    var web = core!;

                    await WaitForStateAsync(web,
                        r => r.GetProperty("ready").GetString() == "complete" &&
                             r.GetProperty("registered").GetBoolean() &&
                             r.GetProperty("className").GetString() == "skyblue" &&
                             InvokedValues(r).SequenceEqual(new[] { 1 }),
                        "initial skyblue theme before the page picks its own");

                    // The page picker inside BkCad wins: host stops following the app theme.
                    await web.ExecuteScriptAsync("window.__bkcadErpThemePicked(2)");
                    var deadline = DateTime.UtcNow.AddSeconds(10);
                    while (ErpThemeStore.Load().FollowAppTheme && DateTime.UtcNow < deadline)
                        await Task.Delay(50);
                    var picked = ErpThemeStore.Load();
                    Assert.False(picked.FollowAppTheme);
                    Assert.Equal(ErpTheme.Skyblue, picked.LightTheme);
                    Assert.Equal(ErpTheme.Indigo, picked.DarkTheme);

                    // Invalid picks leave the stored preference untouched.
                    await web.ExecuteScriptAsync("window.__bkcadErpThemePicked('abc'); window.__bkcadErpThemePicked(999);");
                    await Task.Delay(200);
                    Assert.False(ErpThemeStore.Load().FollowAppTheme);

                    // Subsequent app theme changes no longer override the page choice.
                    ThemeManager.Set(ThemeMode.Dark);
                    workspace.ApplyTheme(ThemeMode.Dark);
                    await Task.Delay(350);
                    var state = Parse(await EvalTextAsync(web, StateExpression));
                    Assert.Equal("skyblue", state.GetProperty("className").GetString());
                    Assert.Equal(new[] { 1 }, InvokedValues(state));
                }
                finally
                {
                    try { workspace.Dispose(); } catch { }
                    try { if (!form.IsDisposed) form.Close(); } catch { try { form.Dispose(); } catch { } }
                    ThemeManager.Set(previousMode);
                    ErpThemeStore.Save(originalSettings);
                }
            }, TimeSpan.FromSeconds(120));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            Environment.SetEnvironmentVariable("BkCad_ERP_URL", previousUrl);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task ErpWorkspaceStartsAtProvidedCurrentPage()
    {
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return;
        }

        using var server = new LoopbackHttpServer(StubHtml);
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousUrl = Environment.GetEnvironmentVariable("BkCad_ERP_URL");
        var previousMode = ThemeManager.Mode;
        var homeUrl = server.Url("/home");
        var detailUrl = server.Url("/detail?id=42");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        Environment.SetEnvironmentVariable("BkCad_ERP_URL", homeUrl);
        try
        {
            await UiHost.RunAsync(async () =>
            {
                ThemeManager.Set(ThemeMode.Light);
                using var sourceForm = new Form
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1000, 700),
                };
                var source = new ErpWorkspace { Dock = DockStyle.Fill };
                sourceForm.Controls.Add(source);
                sourceForm.Show();
                try
                {
                    source.Activate();
                    var sourceCore = await WaitForCoreAsync(source);
                    await WaitForUrlAsync(source, homeUrl);

                    sourceCore.Navigate(detailUrl);
                    await WaitForUrlAsync(source, detailUrl);
                    var currentUrl = source.CurrentUrl;
                    Assert.Equal(detailUrl, currentUrl);

                    server.ClearRequests();
                    using var targetForm = new Form
                    {
                        StartPosition = FormStartPosition.Manual,
                        Location = new Point(80, 80),
                        Size = new Size(1000, 700),
                    };
                    var target = new ErpWorkspace(currentUrl) { Dock = DockStyle.Fill };
                    targetForm.Controls.Add(target);
                    targetForm.Show();
                    try
                    {
                        target.Activate();
                        await WaitForCoreAsync(target);
                        await WaitForUrlAsync(target, detailUrl);
                        Assert.Contains(server.Requests,
                            line => line.StartsWith("GET /detail?id=42 ", StringComparison.Ordinal));
                        Assert.DoesNotContain(server.Requests,
                            line => line.StartsWith("GET /home ", StringComparison.Ordinal));

                        target.GoHome();
                        await WaitForUrlAsync(target, homeUrl);
                    }
                    finally
                    {
                        try { target.Dispose(); } catch { }
                        try { if (!targetForm.IsDisposed) targetForm.Close(); } catch { try { targetForm.Dispose(); } catch { } }
                    }
                }
                finally
                {
                    try { source.Dispose(); } catch { }
                    try { if (!sourceForm.IsDisposed) sourceForm.Close(); } catch { try { sourceForm.Dispose(); } catch { } }
                }
            }, TimeSpan.FromSeconds(120));
        }
        finally
        {
            ThemeManager.Set(previousMode);
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            Environment.SetEnvironmentVariable("BkCad_ERP_URL", previousUrl);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<CoreWebView2> WaitForCoreAsync(ErpWorkspace workspace)
    {
        var webView = (PdfWebView)typeof(ErpWorkspace).GetField("_webView", AnyInstance)!.GetValue(workspace)!;
        CoreWebView2? core = null;
        for (var i = 0; i < 80 && core == null; i++)
        {
            await Task.Delay(200);
            core = webView.CoreWebView2;
        }
        Assert.NotNull(core);
        return core!;
    }

    private static async Task WaitForUrlAsync(ErpWorkspace workspace, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (string.Equals(workspace.CurrentUrl, expected, StringComparison.Ordinal)) return;
            await Task.Delay(100);
        }
        Assert.Fail($"Timed out waiting for ERP URL {expected}; current: {workspace.CurrentUrl ?? "<none>"}");
    }

    private sealed class LoopbackHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly byte[] _body;

        public ConcurrentQueue<string> Requests { get; } = new();
        public int Port { get; }

        public LoopbackHttpServer(string html)
        {
            _body = Encoding.UTF8.GetBytes(html);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public string Url(string pathAndQuery) => $"http://127.0.0.1:{Port}{pathAndQuery}";

        public void ClearRequests()
        {
            while (Requests.TryDequeue(out _)) { }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var request = new StringBuilder();
                    while (request.Length < 65536)
                    {
                        var n = await stream.ReadAsync(buffer.AsMemory(), _cts.Token);
                        if (n == 0) break;
                        request.Append(Encoding.ASCII.GetString(buffer, 0, n));
                        if (request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                    }
                    var line = request.ToString().Split("\r\n", 2, StringSplitOptions.None)[0];
                    if (line.Length > 0) Requests.Enqueue(line);
                    var head = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {_body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head, _cts.Token);
                    await stream.WriteAsync(_body, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static int[] InvokedValues(JsonElement state) =>
        state.GetProperty("invoked").EnumerateArray().Select(call => call[1].GetInt32()).ToArray();

    private static (string Name, int Value)[] InvokedCalls(JsonElement state) =>
        state.GetProperty("invoked").EnumerateArray()
            .Select(call => (call[0].GetString() ?? "", call[1].GetInt32()))
            .ToArray();

    private static async Task<string> WaitForStateAsync(
        CoreWebView2 web,
        Func<JsonElement, bool> predicate,
        string description,
        int timeoutMs = 20000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            last = await EvalTextAsync(web, StateExpression);
            try
            {
                if (predicate(Parse(last))) return last;
            }
            catch (JsonException)
            {
                // Page still navigating; poll again.
            }
            await Task.Delay(150);
        }
        Assert.Fail($"Timed out waiting for {description}; last state: {last}");
        return last;
    }

    private static async Task<string> EvalTextAsync(CoreWebView2 web, string expression)
    {
        var raw = await web.ExecuteScriptAsync(expression);
        return JsonSerializer.Deserialize<string>(raw) ?? "";
    }
}
