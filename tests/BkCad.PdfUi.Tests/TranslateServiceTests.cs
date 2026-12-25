using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;
using Microsoft.Win32;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class TranslateServiceTests
{
    private const string Tok1 = "aaaaaaaaaaaaaaaaaaaa.bbbbbbbbbb.cccccccccc";
    private const string Tok2 = "dddddddddddddddddddd.eeeeeeeeee.ffffffffff";

    private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed class DataDirScope : IDisposable
    {
        private readonly string? _old;

        public DataDirScope()
        {
            _old = Environment.GetEnvironmentVariable("BKCad_DATA");
            Dir = Path.Combine(Path.GetTempPath(), "BkCad.TranslateService.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
        }

        public string Dir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    // ---- Setting and protocol ----------------------------------------------

    [Fact]
    public void AppStore_TranslateServiceSetting_DefaultsOnAndPersistsOffAndOn()
    {
        using var scope = new DataDirScope();
        Assert.False(AppStore.HasSavedTranslateServiceSetting());
        Assert.True(AppStore.LoadTranslateServiceEnabled());

        Assert.True(AppStore.SaveTranslateServiceEnabled(false));
        Assert.True(AppStore.HasSavedTranslateServiceSetting());
        Assert.False(AppStore.LoadTranslateServiceEnabled());
        Assert.Equal("off", File.ReadAllText(Path.Combine(scope.Dir, "translate-service.txt")));

        Assert.True(AppStore.SaveTranslateServiceEnabled(true));
        Assert.True(AppStore.LoadTranslateServiceEnabled());
        Assert.Equal("on", File.ReadAllText(Path.Combine(scope.Dir, "translate-service.txt")));

        File.WriteAllText(Path.Combine(scope.Dir, "translate-service.txt"), " OFF ");
        Assert.False(AppStore.LoadTranslateServiceEnabled());
        File.WriteAllText(Path.Combine(scope.Dir, "translate-service.txt"), "anything");
        Assert.True(AppStore.LoadTranslateServiceEnabled());
    }

    [Fact]
    public void Localization_BackgroundServiceOptionUsesRequestedChineseLabel()
    {
        Assert.Equal("翻译功能以服务在后台运行",
            TranslationsZh.Map["Run translation as a background service"]);
        Assert.Equal("BkCad 退出后，翻译快捷键仍在后台可用。",
            TranslationsZh.Map["Keep translation shortcuts working in the background after BkCad exits."]);
        Assert.Equal("无法修改后台翻译服务设置。",
            TranslationsZh.Map["Could not change the background translation service setting."]);

        var previous = Loc.Current;
        try
        {
            Loc.Set(Lang.Zh);
            Assert.Equal("翻译功能以服务在后台运行", Loc.T("Run translation as a background service"));
        }
        finally
        {
            Loc.Set(previous);
        }
    }

    [Fact]
    public void Protocol_KeyAndArgumentSeparateProfilesAndSessions()
    {
        Assert.Equal("BKTranslateService", TranslateServiceProtocol.ServiceName);
        Assert.Equal("BkCad Translate Service", TranslateServiceProtocol.ServiceDisplayName);
        Assert.Equal("--bk-translate-service", TranslateServiceProtocol.ServiceArgument);
        Assert.Equal("--wait-host", TranslateServiceProtocol.WaitHostArgument);

        string key1, key2;
        using (new DataDirScope())
        {
            key1 = TranslateServiceProtocol.Key;
            Assert.Equal(TranslateServiceProtocol.PipeName, key1);
            Assert.Equal(@"Local\" + key1, TranslateServiceProtocol.MutexName);
            Assert.StartsWith("BkCad.TranslateService.", key1);
            Assert.EndsWith("." + Process.GetCurrentProcess().SessionId, key1);
        }
        using (new DataDirScope())
        {
            key2 = TranslateServiceProtocol.Key;
        }
        Assert.NotEqual(key1, key2);
    }

    // ---- Startup registration ----------------------------------------------

    [Fact]
    public void ServiceAutoStart_RegistersTheSameExecutableWithTheServiceArgument()
    {
        var root = @"Software\BkCad.Tests\" + Guid.NewGuid().ToString("N");
        var runKey = root + @"\Run";
        var approvedKey = root + @"\Approved";
        var exe = Environment.ProcessPath!;
        var registration = TranslateServiceAutoStart.Create(exe, runKey, approvedKey, null);
        try
        {
            Assert.Equal("BKTranslateService", TranslateServiceAutoStart.ValueName);
            Assert.Equal("\"" + exe + "\" --bk-translate-service", registration.Command);
            Assert.False(registration.IsEnabled());

            Assert.True(registration.SetEnabled(true));
            Assert.True(registration.IsEnabled());
            using (var run = Registry.CurrentUser.OpenSubKey(runKey, writable: false))
                Assert.Equal("\"" + exe + "\" --bk-translate-service", run?.GetValue(TranslateServiceAutoStart.ValueName));

            using (var approved = Registry.CurrentUser.CreateSubKey(approvedKey))
                approved.SetValue(TranslateServiceAutoStart.ValueName,
                    new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.False(registration.IsEnabled());

            Assert.True(registration.SetEnabled(true));
            Assert.True(registration.IsEnabled());
            using (var approved = Registry.CurrentUser.OpenSubKey(approvedKey, writable: false))
                Assert.Null(approved?.GetValue(TranslateServiceAutoStart.ValueName));

            // The service's own entry and the app's normal startup entry are independent.
            var appRegistration = new AutoStartRegistration("\"" + exe + "\"", runKey, approvedKey, "BkCad");
            Assert.False(appRegistration.IsEnabled());

            Assert.True(registration.SetEnabled(false));
            Assert.False(registration.IsEnabled());
            using (var run = Registry.CurrentUser.OpenSubKey(runKey, writable: false))
                Assert.Null(run?.GetValue(TranslateServiceAutoStart.ValueName));
            using (var approved = Registry.CurrentUser.OpenSubKey(approvedKey, writable: false))
                Assert.Null(approved?.GetValue(TranslateServiceAutoStart.ValueName));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    // ---- Options dialog ----------------------------------------------------

    [Fact]
    public void SettingsDialog_BackgroundServiceOptionDefaultsOnAndAppliesOnlyChangedChoice()
    {
        UiHost.Run(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
            var dataDir = Path.Combine(root, "data");
            Directory.CreateDirectory(dataDir);
            var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
            var previousLang = Loc.Current;
            Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
            try
            {
                Loc.Set(Lang.En);
                var ctor = typeof(SettingsDialog).GetConstructors(AnyInstance).Single();
                var checkboxField = typeof(SettingsDialog).GetField("_translateService", AnyInstance)!;

                SettingsDialogActions Actions(bool initial, List<bool> calls, Func<bool, bool>? save = null) => new(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    GetAutoStart: () => false, SetAutoStart: _ => true,
                    GetTranslateService: () => initial,
                    SetTranslateService: v => { calls.Add(v); return save?.Invoke(v) ?? true; });

                void ClickOk(SettingsDialog dialog)
                {
                    var ok = dialog.Controls.SelectMany(Descendants).OfType<Button>().Single(b => b.Text == "OK");
                    ok.PerformClick();
                }

                // Unchanged choice does not touch the service setting.
                var calls = new List<bool>();
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(true, calls) }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.Equal("Run translation as a background service", box.Text);
                    Assert.True(box.Checked);
                    Assert.Contains(dialog.Controls.SelectMany(Descendants).OfType<Label>(),
                        l => l.Text == "Keep translation shortcuts working in the background after BkCad exits.");
                    ClickOk(dialog);
                }
                Assert.Empty(calls);

                // Turning it off applies the new value once the dialog is accepted.
                calls.Clear();
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(true, calls) }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.True(box.Checked);
                    box.Checked = false;
                    Assert.Empty(calls);
                    ClickOk(dialog);
                }
                Assert.Equal(new[] { false }, calls);

                // Turning it back on applies true.
                calls.Clear();
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, Actions(false, calls) }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.False(box.Checked);
                    box.Checked = true;
                    ClickOk(dialog);
                }
                Assert.Equal(new[] { true }, calls);

                // Without explicit callbacks the dialog reads the saved setting and shows Chinese.
                Loc.Set(Lang.Zh);
                var fallback = new SettingsDialogActions(
                    (_, _) => { }, _ => { }, _ => { }, () => new ThreeDSettings(), _ => { }, _ => { },
                    new MailAccountBook(), new MailStorageSettings(), new MailPreferences(), _ => { }, _ => { },
                    GetAutoStart: () => false, SetAutoStart: _ => true,
                    SetTranslateService: _ => true);
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, fallback }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.Equal("翻译功能以服务在后台运行", box.Text);
                    Assert.True(box.Checked);
                    Assert.Contains(dialog.Controls.SelectMany(Descendants).OfType<Label>(),
                        l => l.Text == "BkCad 退出后，翻译快捷键仍在后台可用。");
                }
                Assert.True(AppStore.SaveTranslateServiceEnabled(false));
                using (var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, fallback }))
                {
                    var box = (CheckBox)checkboxField.GetValue(dialog)!;
                    Assert.False(box.Checked);
                }
            }
            finally
            {
                Loc.Set(previousLang);
                Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }, TimeSpan.FromSeconds(30));
    }

    // ---- Host session handover ---------------------------------------------

    [Fact]
    public void RoamService_ApplyHostSessionAndClearKeepStateInMemoryOnly()
    {
        using var scope = new DataDirScope();
        var service = new RoamService(new RoamClient(new HttpClient(new NotFoundHandler()), "https://erp.test"));
        var sessions = new List<(bool On, string User)>();
        service.SessionChanged += (on, user) => sessions.Add((on, user));

        Assert.False(service.Connected);
        Assert.Null(service.HostSession());

        service.ApplyHostSession(" Alice ", Tok1, remember: false,
            profileJson: "{\"id\":7,\"username\":\"Alice\"}");
        Assert.True(service.Connected);
        Assert.Equal("alice", service.Username);
        Assert.Equal(Tok1, service.AccessToken);
        var host = service.HostSession();
        Assert.NotNull(host);
        Assert.Equal("alice", host!.Username);
        Assert.Equal(Tok1, host.AccessToken);
        Assert.False(host.Remember);
        Assert.Equal(7, JsonNode.Parse(host.ProfileJson)!["id"]!.GetValue<int>());
        Assert.Equal((true, "alice"), Assert.Single(sessions));
        Assert.False(File.Exists(RoamStateStore.FilePath));

        // A later session update for the same account replaces the token and profile.
        service.ApplyHostSession("alice", Tok2, remember: true, profileJson: "{\"id\":8}");
        Assert.Equal(Tok2, service.AccessToken);
        Assert.True(service.HostSession()!.Remember);
        Assert.Equal(8, JsonNode.Parse(service.HostSession()!.ProfileJson)!["id"]!.GetValue<int>());
        Assert.Equal((true, "alice"), sessions[^1]);
        Assert.Equal(2, sessions.Count);
        Assert.False(File.Exists(RoamStateStore.FilePath));

        // Invalid credentials are treated as a sign-out.
        service.ApplyHostSession("alice", "short", remember: true);
        Assert.False(service.Connected);
        Assert.Null(service.HostSession());
        Assert.Equal((false, "alice"), sessions[^1]);
        Assert.Equal(3, sessions.Count);

        service.ClearHostSession();
        Assert.False(service.Connected);
        Assert.Equal(3, sessions.Count);
        Assert.False(File.Exists(RoamStateStore.FilePath));
    }

    [Fact]
    public void ServiceHost_ExitsWithoutStartingWhenTheSettingIsOff()
    {
        using var scope = new DataDirScope();
        Assert.True(AppStore.SaveTranslateServiceEnabled(false));
        Assert.Equal(0, TranslateServiceHost.Run(new[] { TranslateServiceProtocol.ServiceArgument }));
    }

    // ---- Named-pipe protocol -----------------------------------------------

    [Fact]
    public async Task ServiceClient_BindsAndSendsSessionAndControlMessages()
    {
        using var scope = new DataDirScope();
        var received = new List<JsonObject>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverTask = Task.Run(async () =>
        {
            using var server = new NamedPipeServerStream(TranslateServiceProtocol.PipeName,
                PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
            ready.TrySetResult();
            await server.WaitForConnectionAsync();
            try
            {
                using var reader = new StreamReader(server, TranslateServiceProtocol.Utf8,
                    detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(server, TranslateServiceProtocol.Utf8, 4096, leaveOpen: true)
                {
                    AutoFlush = true,
                };
                string? line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    var message = JsonNode.Parse(line)!.AsObject();
                    lock (received) received.Add(message);
                    if ((string?)message["Type"] == TranslateServiceProtocol.Bind)
                        await writer.WriteLineAsync("ok");
                }
            }
            catch (IOException) { }
        });

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (var client = TranslateServiceClient.Connect(2000))
        {
            Assert.NotNull(client);
            Assert.True(client.Bind(2000));
            Assert.True(client.SendSession(new RoamHostSession("alice", Tok1, true, "{\"id\":7}")));
            Assert.True(client.SendSession(null));
            Assert.True(client.SendReload());
            Assert.True(client.SendResume());
            Assert.True(client.SendShutdown());
        }
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[]
        {
            TranslateServiceProtocol.Bind,
            TranslateServiceProtocol.Session,
            TranslateServiceProtocol.Clear,
            TranslateServiceProtocol.Reload,
            TranslateServiceProtocol.Resume,
            TranslateServiceProtocol.Shutdown,
        }, received.Select(m => (string?)m["Type"]).ToArray());

        var session = received[1];
        Assert.Equal("alice", (string?)session["Username"]);
        Assert.Equal(Tok1, (string?)session["Token"]);
        Assert.True((bool)session["Remember"]!);
        Assert.Equal("{\"id\":7}", (string?)session["ProfileJson"]);
    }

    [Fact]
    public async Task ServiceClient_BindFailureMarksTheClientBroken()
    {
        using var scope = new DataDirScope();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverTask = Task.Run(async () =>
        {
            using var server = new NamedPipeServerStream(TranslateServiceProtocol.PipeName,
                PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
            ready.TrySetResult();
            await server.WaitForConnectionAsync();
            try
            {
                using var reader = new StreamReader(server, TranslateServiceProtocol.Utf8,
                    detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(server, TranslateServiceProtocol.Utf8, 4096, leaveOpen: true)
                {
                    AutoFlush = true,
                };
                var line = await reader.ReadLineAsync();
                Assert.NotNull(line);
                await writer.WriteLineAsync("err");
                while (await reader.ReadLineAsync() != null) { }
            }
            catch (IOException) { }
        });

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (var client = TranslateServiceClient.Connect(2000))
        {
            Assert.NotNull(client);
            Assert.False(client.Bind(2000));
            Assert.False(client.SendReload());
            Assert.False(client.SendShutdown());
        }
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ServiceClient_ConnectReturnsNullWhenNoServiceIsListening()
    {
        using var scope = new DataDirScope();
        Assert.Null(TranslateServiceClient.Connect(50));
    }
}
