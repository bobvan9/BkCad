// Background translation service: a hidden BkCad.App.exe --bk-translate-service
// process keeps the screenshot-translate and translation-window hotkeys alive
// after the main window closes. When the GUI is running it binds this process
// over a per-profile named pipe and takes the hotkeys over; on exit the service
// resumes them. The startup entry and the "Run translation as a background
// service" option are per user.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal static class TranslateServiceProtocol
{
    public const string ServiceName = "BKTranslateService";
    public const string ServiceDisplayName = "BkCad Translate Service";
    public const string ServiceArgument = "--bk-translate-service";
    public const string WaitHostArgument = "--wait-host";
    public const string Bind = "bind";
    public const string Session = "session";
    public const string Clear = "clear";
    public const string Reload = "reload";
    public const string Resume = "resume";
    public const string Shutdown = "shutdown";

    public static readonly UTF8Encoding Utf8 = new(false);
    public static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string Key => "BkCad.TranslateService." + SingleInstance.ProfileSessionId();
    public static string PipeName => Key;
    public static string MutexName => @"Local\" + Key;
}

internal sealed class TranslateServiceMessage
{
    public string Type { get; set; } = "";
    public string? Username { get; set; }
    public string? Token { get; set; }
    public bool Remember { get; set; }
    public string? ProfileJson { get; set; }
}

internal static class TranslateServiceAutoStart
{
    public const string ValueName = TranslateServiceProtocol.ServiceName;

    public static AutoStartRegistration Create(string? executable = null, string? runKey = null,
        string? approvedKey = null, string? valueName = null)
    {
        var exe = executable ?? Environment.ProcessPath ?? "";
        var command = exe.Length > 0 ? "\"" + exe + "\" " + TranslateServiceProtocol.ServiceArgument : "";
        return new AutoStartRegistration(
            command,
            runKey ?? AutoStartRegistration.DefaultRunKey,
            approvedKey ?? AutoStartRegistration.DefaultApprovedKey,
            valueName ?? ValueName);
    }

    public static bool IsEnabled() => Create().IsEnabled();

    public static bool SetEnabled(bool enabled) => Create().SetEnabled(enabled);
}

internal sealed class TranslateServiceClient : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly object _gate = new();
    private bool _disposed;
    private bool _broken;

    private TranslateServiceClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, TranslateServiceProtocol.Utf8, detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
        _writer = new StreamWriter(pipe, TranslateServiceProtocol.Utf8, 4096, leaveOpen: true) { AutoFlush = true };
    }

    public static TranslateServiceClient? Connect(int timeoutMs = 200)
    {
        NamedPipeClientStream? pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", TranslateServiceProtocol.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeoutMs);
            return new TranslateServiceClient(pipe);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            pipe?.Dispose();
            return null;
        }
    }

    public bool Bind(int timeoutMs = 3000)
    {
        lock (_gate)
        {
            if (_disposed || _broken) return false;
            try
            {
                WriteLocked(new TranslateServiceMessage { Type = TranslateServiceProtocol.Bind });
                var read = _reader.ReadLineAsync();
                if (!read.Wait(timeoutMs))
                {
                    _broken = true;
                    return false;
                }
                if (read.Result != "ok")
                {
                    _broken = true;
                    return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or AggregateException)
            {
                _broken = true;
                return false;
            }
        }
    }

    public bool SendSession(RoamHostSession? session) => Send(session == null
        ? new TranslateServiceMessage { Type = TranslateServiceProtocol.Clear }
        : new TranslateServiceMessage
        {
            Type = TranslateServiceProtocol.Session,
            Username = session.Username,
            Token = session.AccessToken,
            Remember = session.Remember,
            ProfileJson = session.ProfileJson,
        });

    public bool SendReload() => Send(new TranslateServiceMessage { Type = TranslateServiceProtocol.Reload });

    public bool SendResume() => Send(new TranslateServiceMessage { Type = TranslateServiceProtocol.Resume });

    public bool SendShutdown() => Send(new TranslateServiceMessage { Type = TranslateServiceProtocol.Shutdown });

    private bool Send(TranslateServiceMessage message)
    {
        lock (_gate)
        {
            if (_disposed || _broken) return false;
            try
            {
                WriteLocked(message);
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                _broken = true;
                return false;
            }
        }
    }

    private void WriteLocked(TranslateServiceMessage message)
    {
        _writer.WriteLine(JsonSerializer.Serialize(message, TranslateServiceProtocol.JsonOptions));
        _writer.Flush();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _writer.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            try { _reader.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            try { _pipe.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }
}

internal static class TranslateBackgroundService
{
    private static readonly object Gate = new();
    private static TranslateServiceClient? _client;

    /// <summary>On the first launch after install/upgrade, turns the background service on and registers its login entry.</summary>
    public static void EnsureInitialized()
    {
        if (AppStore.HasSavedTranslateServiceSetting()) return;
        if (!TranslateServiceAutoStart.SetEnabled(true))
        {
            AppLog.Warn("Translate service: could not register the default startup entry.");
            return;
        }
        if (!AppStore.SaveTranslateServiceEnabled(true))
        {
            TranslateServiceAutoStart.SetEnabled(false);
            return;
        }
        AppLog.Info("Translate service: enabled by default and registered to start with Windows.");
    }

    public static bool IsSettingEnabled() => AppStore.LoadTranslateServiceEnabled();

    /// <summary>Takes the service over while the GUI runs (the service suspends its own hotkeys), starting one if needed.</summary>
    public static void StartHost()
    {
        lock (Gate)
        {
            if (!AppStore.LoadTranslateServiceEnabled()) return;
            if (_client != null) return;

            var deadline = Environment.TickCount64 + 3500;
            Process? child = null;
            var spawns = 0;
            while (Environment.TickCount64 < deadline)
            {
                if (TryBindExisting(out var client))
                {
                    _client = client;
                    if (client.SendSession(RoamService.Shared.HostSession())) return;
                    _client = null;
                    client.Dispose();
                    continue;
                }
                if (child == null || (child.HasExited && spawns < 3))
                {
                    if (child != null)
                    {
                        child.Dispose();
                        Thread.Sleep(60);
                    }
                    child = SpawnService(Environment.ProcessId);
                    if (child == null) return;
                    spawns++;
                }
                else
                {
                    Thread.Sleep(60);
                }
            }
            child?.Dispose();
            AppLog.Warn("Translate service: background process did not start; translation shortcuts stay with BkCad while it is running.");
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        if (enabled)
        {
            if (!AppStore.SaveTranslateServiceEnabled(true)) return false;
            if (!TranslateServiceAutoStart.SetEnabled(true))
            {
                AppStore.SaveTranslateServiceEnabled(false);
                return false;
            }
            StartHost();
            return true;
        }
        var saved = AppStore.SaveTranslateServiceEnabled(false);
        var startupCleared = TranslateServiceAutoStart.SetEnabled(false);
        StopService();
        return saved && startupCleared;
    }

    /// <summary>Hands the current ERP session to the service whenever the app's session changes.</summary>
    public static void SyncSession()
    {
        TranslateServiceClient? client;
        lock (Gate) client = _client;
        if (client == null) return;
        if (client.SendSession(RoamService.Shared.HostSession())) return;
        AppLog.Warn("Translate service: session update failed; reconnecting.");
        lock (Gate)
        {
            if (ReferenceEquals(_client, client)) _client = null;
        }
        client.Dispose();
        StartHost();
    }

    /// <summary>Called after the app's tray window released the hotkeys: lets the service resume them.</summary>
    public static void HostStopped(bool forUpdate)
    {
        TranslateServiceClient? client;
        lock (Gate)
        {
            client = _client;
            _client = null;
        }
        var session = RoamService.Shared.HostSession();
        if (forUpdate || !AppStore.LoadTranslateServiceEnabled())
        {
            if (client != null)
            {
                client.SendShutdown();
                client.Dispose();
            }
            else
            {
                TrySendControl(c => c.SendShutdown());
            }
            return;
        }
        if (client != null)
        {
            var sent = client.SendSession(session);
            client.Dispose();
            if (sent) return;
        }
        if (TrySendControl(c => c.SendSession(session) && c.SendResume())) return;
        SpawnService(waitHostPid: null);
    }

    private static void StopService()
    {
        TranslateServiceClient? client;
        lock (Gate)
        {
            client = _client;
            _client = null;
        }
        if (client != null)
        {
            client.SendShutdown();
            client.Dispose();
            return;
        }
        TrySendControl(c => c.SendShutdown());
    }

    private static bool TryBindExisting(out TranslateServiceClient client)
    {
        client = null!;
        var candidate = TranslateServiceClient.Connect(150);
        if (candidate == null) return false;
        if (candidate.Bind(1000))
        {
            client = candidate;
            return true;
        }
        candidate.Dispose();
        return false;
    }

    private static bool TrySendControl(Func<TranslateServiceClient, bool> action)
    {
        using var client = TranslateServiceClient.Connect(150);
        if (client == null) return false;
        return action(client);
    }

    private static Process? SpawnService(int? waitHostPid)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                AppLog.Warn("Translate service: executable path is unknown.");
                return null;
            }
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            info.ArgumentList.Add(TranslateServiceProtocol.ServiceArgument);
            if (waitHostPid is { } pid)
            {
                info.ArgumentList.Add(TranslateServiceProtocol.WaitHostArgument);
                info.ArgumentList.Add(pid.ToString(CultureInfo.InvariantCulture));
            }
            var process = Process.Start(info);
            if (process == null) AppLog.Warn("Translate service: background process could not be started.");
            return process;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Warn("Translate service: background process could not be started.", ex);
            return null;
        }
    }
}

internal static class TranslateServiceHost
{
    public static int Run(string[] args)
    {
        var waitHostPid = ParseWaitHostPid(args);
        if (!AppStore.LoadTranslateServiceEnabled())
        {
            AppLog.Info("Translate service: turned off in Options; exiting.");
            return 0;
        }

        Mutex? mutex = null;
        var createdNew = false;
        try
        {
            mutex = new Mutex(initiallyOwned: true, TranslateServiceProtocol.MutexName, out createdNew);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            AppLog.Warn("Translate service: instance mutex could not be created.", ex);
            return 0;
        }
        if (!createdNew)
        {
            mutex.Dispose();
            return 0;
        }
        try
        {
            AppLog.Info($"{TranslateServiceProtocol.ServiceName} starting (pid {Environment.ProcessId}).");
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) => AppLog.Crash("Translate service UI thread", e.Exception);
            using var runtime = new TranslateServiceRuntime(app, waitHostPid);
            app.Dispatcher.BeginInvoke(new Action(runtime.Start));
            app.Run();
            AppLog.Info($"{TranslateServiceProtocol.ServiceName} exited.");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("Translate service failed.", ex);
            return 1;
        }
        finally
        {
            try { mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            mutex.Dispose();
        }
    }

    private static int ParseWaitHostPid(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] != TranslateServiceProtocol.WaitHostArgument) continue;
            if (int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && pid > 0)
                return pid;
        }
        return 0;
    }
}

internal sealed class TranslateServiceRuntime : IDisposable
{
    private sealed class PipeConnection
    {
        public PipeConnection(NamedPipeServerStream stream) => Stream = stream;
        public NamedPipeServerStream Stream { get; }
    }

    private readonly System.Windows.Application _app;
    private readonly int _waitHostPid;
    private readonly string _pipeName = TranslateServiceProtocol.PipeName;
    private readonly object _leaseLock = new();
    private TranslateServiceMessageWindow? _window;
    private PipeConnection? _hostLease;
    private int _everBound;
    private int _shutdownRequested;
    private volatile bool _suspended;

    public TranslateServiceRuntime(System.Windows.Application app, int waitHostPid)
    {
        _app = app;
        _waitHostPid = waitHostPid;
        _suspended = waitHostPid > 0;
    }

    private bool ShuttingDown => Volatile.Read(ref _shutdownRequested) != 0;

    public void Start()
    {
        try
        {
            if (ShuttingDown) return;
            _window = new TranslateServiceMessageWindow
            {
                Hotkey = OnHotkey,
                WindowHotkey = OnWindowHotkey,
            };
            TranslateAccess.Changed += OnTranslateAccessChanged;
            RoamService.Shared.SessionChanged += OnSessionChanged;
            StartPipeListener();
            if (_waitHostPid > 0)
            {
                LoadEnvironment();
                StartHostWatcher(_waitHostPid);
                return;
            }
            _suspended = false;
            ReloadFromDisk();
            if (RoamService.Shared.Connected) _ = RefreshAccessAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Translate service: startup failed.", ex);
            Interlocked.Exchange(ref _shutdownRequested, 1);
            try { _app.Shutdown(); } catch (InvalidOperationException) { }
        }
    }

    private void LoadEnvironment()
    {
        Loc.Set(AppStore.LoadLanguage());
        ThemeManager.Set(AppStore.LoadTheme());
        AppModules.Load();
    }

    private void ReloadFromDisk()
    {
        LoadEnvironment();
        DetachHotkeys();
        ScreenTranslator.Load();
        ScreenTranslateHotkey.Load();
        TranslateWindowHotkey.Load();
        if (!_suspended && !ShuttingDown) AttachHotkeys();
    }

    private void AttachHotkeys()
    {
        if (_window is not { Handle: var handle } || handle == IntPtr.Zero) return;
        ScreenTranslateHotkey.Attach(handle);
        TranslateWindowHotkey.Attach(handle);
    }

    private void DetachHotkeys()
    {
        ScreenTranslateHotkey.Detach();
        TranslateWindowHotkey.Detach();
    }

    private void OnHotkey()
    {
        try { ScreenTranslator.StartFromHotkey(); }
        catch (Exception ex) { AppLog.Warn("Translate service: screenshot shortcut failed.", ex); }
    }

    private void OnWindowHotkey()
    {
        try { ScreenTranslator.OpenWindowFromHotkey(); }
        catch (Exception ex) { AppLog.Warn("Translate service: translation window shortcut failed.", ex); }
    }

    private void OnSessionChanged(bool active, string username)
    {
        QueueUi(() =>
        {
            if (ShuttingDown) return;
            TranslateAccess.Reset();
            ScreenTranslator.Load();
            if (!active) OnlineTranslateWindow.CloseOpen();
            if (active && !_suspended) _ = RefreshAccessAsync();
        });
    }

    private void OnTranslateAccessChanged()
    {
        QueueUi(() =>
        {
            if (ShuttingDown || _suspended) return;
            if (TranslateAccess.IsBlocked)
            {
                ScreenTranslator.DisableForAccount();
                OnlineTranslateWindow.CloseOpen();
            }
            ScreenTranslator.Load();
        });
    }

    private async Task RefreshAccessAsync()
    {
        try
        {
            await TranslateAccess.RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Translate service: access check failed.", ex);
        }
    }

    private bool SuspendForHost()
    {
        if (ShuttingDown) return false;
        _suspended = true;
        DetachHotkeys();
        try { OnlineTranslateWindow.CloseOpen(); }
        catch (Exception ex) { AppLog.Warn("Translate service: translation window could not be closed.", ex); }
        ScreenTranslator.CloseOverlays();
        return true;
    }

    private void ResumeNow()
    {
        if (ShuttingDown) return;
        lock (_leaseLock)
        {
            if (_hostLease != null) return;
        }
        if (!AppStore.LoadTranslateServiceEnabled())
        {
            RequestShutdown();
            return;
        }
        _suspended = false;
        TranslateAccess.Reset();
        ReloadFromDisk();
        if (RoamService.Shared.Connected) _ = RefreshAccessAsync();
    }

    private void QueueUi(Action action)
    {
        try
        {
            _app.Dispatcher.BeginInvoke(action);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException or ObjectDisposedException)
        {
            // The service dispatcher is shutting down.
        }
    }

    private bool RunOnUiSync(Action action)
    {
        try
        {
            if (_app.Dispatcher.CheckAccess()) action();
            else _app.Dispatcher.Invoke(action);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException or ObjectDisposedException)
        {
            AppLog.Warn("Translate service: UI dispatch failed while shutting down.", ex);
            return false;
        }
    }

    private bool BindHost(PipeConnection connection)
    {
        var suspended = false;
        if (!RunOnUiSync(() => suspended = SuspendForHost())) return false;
        if (!suspended) return false;
        lock (_leaseLock) _hostLease = connection;
        Interlocked.Exchange(ref _everBound, 1);
        return true;
    }

    private void StartHostWatcher(int pid)
    {
        var thread = new Thread(() =>
        {
            while (!ShuttingDown && Volatile.Read(ref _everBound) == 0)
            {
                if (!IsProcessAlive(pid))
                {
                    QueueUi(() =>
                    {
                        if (ShuttingDown || Volatile.Read(ref _everBound) != 0) return;
                        lock (_leaseLock)
                        {
                            if (_hostLease != null) return;
                        }
                        ResumeNow();
                    });
                    return;
                }
                Thread.Sleep(200);
            }
        })
        {
            IsBackground = true,
            Name = "BkCad translate service host watcher",
        };
        thread.Start();
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private void StartPipeListener()
    {
        var thread = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "BkCad translate service pipe",
        };
        thread.Start();
    }

    private void ListenLoop()
    {
        while (!ShuttingDown)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 4,
                    PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                server.WaitForConnection();
                var connection = new PipeConnection(server);
                server = null;
                var handler = new Thread(() => HandleConnection(connection))
                {
                    IsBackground = true,
                    Name = "BkCad translate service connection",
                };
                handler.Start();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
            {
                server?.Dispose();
                if (ShuttingDown) return;
                AppLog.Warn("Translate service: pipe listener restarting.", ex);
                Thread.Sleep(100);
            }
        }
    }

    private void HandleConnection(PipeConnection connection)
    {
        var stream = connection.Stream;
        try
        {
            using var reader = new StreamReader(stream, TranslateServiceProtocol.Utf8, detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(stream, TranslateServiceProtocol.Utf8, 4096, leaveOpen: true) { AutoFlush = true };
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                TranslateServiceMessage? message;
                try
                {
                    message = JsonSerializer.Deserialize<TranslateServiceMessage>(line, TranslateServiceProtocol.JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }
                if (message == null) continue;
                switch (message.Type)
                {
                    case TranslateServiceProtocol.Bind:
                        if (!BindHost(connection))
                        {
                            writer.WriteLine("err");
                            return;
                        }
                        writer.WriteLine("ok");
                        break;
                    case TranslateServiceProtocol.Session:
                        RoamService.Shared.ApplyHostSession(
                            message.Username ?? "", message.Token ?? "", message.Remember, message.ProfileJson);
                        break;
                    case TranslateServiceProtocol.Clear:
                        RoamService.Shared.ClearHostSession();
                        break;
                    case TranslateServiceProtocol.Reload:
                        QueueUi(() =>
                        {
                            if (!ShuttingDown && !_suspended) ReloadFromDisk();
                        });
                        break;
                    case TranslateServiceProtocol.Resume:
                        RunOnUiSync(ResumeNow);
                        break;
                    case TranslateServiceProtocol.Shutdown:
                        RequestShutdown();
                        return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The host or control client closed its side of the pipe.
        }
        finally
        {
            bool wasLease;
            lock (_leaseLock)
            {
                wasLease = ReferenceEquals(_hostLease, connection);
                if (wasLease) _hostLease = null;
            }
            try { stream.Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            if (wasLease && !ShuttingDown)
            {
                QueueUi(() =>
                {
                    if (ShuttingDown) return;
                    lock (_leaseLock)
                    {
                        if (_hostLease != null) return;
                    }
                    ResumeNow();
                });
            }
        }
    }

    private void RequestShutdown()
    {
        if (Interlocked.Exchange(ref _shutdownRequested, 1) == 1) return;
        QueueUi(() =>
        {
            DetachHotkeys();
            try { OnlineTranslateWindow.CloseOpen(); }
            catch (Exception ex) { AppLog.Warn("Translate service: translation window could not be closed.", ex); }
            ScreenTranslator.CloseOverlays();
            try { _app.Shutdown(); }
            catch (InvalidOperationException) { }
        });
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _shutdownRequested, 1);
        TranslateAccess.Changed -= OnTranslateAccessChanged;
        RoamService.Shared.SessionChanged -= OnSessionChanged;
        DetachHotkeys();
        try { OnlineTranslateWindow.CloseOpen(); }
        catch (Exception ex) { AppLog.Warn("Translate service: translation window could not be closed.", ex); }
        ScreenTranslator.CloseOverlays();
        var window = _window;
        _window = null;
        try { window?.Dispose(); }
        catch (Exception ex) { AppLog.Warn("Translate service: message window could not be destroyed.", ex); }
    }
}

internal sealed class TranslateServiceMessageWindow : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int GWLP_USERDATA = -21;
    private const string WindowClass = "BKTranslateServiceWindow";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string? lpszClassName;
        public IntPtr hIconSm;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterClassExW")]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    private static readonly WndProcDelegate WindowProcCallback = WindowProc;
    private static readonly object ClassLock = new();
    private static bool _classRegistered;

    private GCHandle _self;

    public Action? Hotkey;
    public Action? WindowHotkey;
    public IntPtr Handle { get; private set; }

    public TranslateServiceMessageWindow()
    {
        EnsureClassRegistered();
        Handle = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WindowClass, TranslateServiceProtocol.ServiceDisplayName, WS_POPUP,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (Handle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the translate service message window.");
        _self = GCHandle.Alloc(this);
        SetWindowLongPtr(Handle, GWLP_USERDATA, GCHandle.ToIntPtr(_self));
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered) return;
        lock (ClassLock)
        {
            if (_classRegistered) return;
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WindowProcCallback),
                hInstance = GetModuleHandleW(null),
                lpszClassName = WindowClass,
            };
            if (RegisterClassEx(ref wc) == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                const int ErrorClassAlreadyExists = 1410;
                if (error != ErrorClassAlreadyExists)
                    throw new Win32Exception(error, "Could not register the translate service window class.");
            }
            _classRegistered = true;
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        var user = GetWindowLongPtr(hwnd, GWLP_USERDATA);
        if (user != IntPtr.Zero && GCHandle.FromIntPtr(user).Target is TranslateServiceMessageWindow window)
            return window.Dispatch(hwnd, msg, wParam, lParam);
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private IntPtr Dispatch(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            if (id == ScreenTranslateHotkey.HotkeyId)
            {
                Hotkey?.Invoke();
                return IntPtr.Zero;
            }
            if (id == TranslateWindowHotkey.HotkeyId)
            {
                WindowHotkey?.Invoke();
                return IntPtr.Zero;
            }
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            DestroyWindow(Handle);
            Handle = IntPtr.Zero;
        }
        if (_self.IsAllocated) _self.Free();
    }
}
