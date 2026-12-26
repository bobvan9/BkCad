using System.Reflection;
using System.Text.Json.Nodes;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.Mail.Tests;

public sealed class ModuleTests
{
    // Moves BKCad_DATA and the process-wide module switches; the suite runs serially.
    private sealed class ModuleScope : IDisposable
    {
        private readonly string? _oldEnv;

        public ModuleScope()
        {
            _oldEnv = Environment.GetEnvironmentVariable("BKCad_DATA");
            Dir = Path.Combine(Path.GetTempPath(), "bkcad_module_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
            AppModules.SetKeys(Array.Empty<string>());
            TrayTools.SetKeys(Array.Empty<string>());
            TraySingleClick.SetForTests(TraySingleClickTarget.RecentWindow);
            TrayDoubleClick.SetForTests(null);
            RemoteComponent.SetInstalledForTests(true);
            TranslateAccess.Reset();
            RoamService.Shared.SetSessionForTests("alice", "test-token");
            ScreenTranslator.SetEnabled(true);
        }

        public string Dir { get; }

        public void Dispose()
        {
            AppModules.SetKeys(Array.Empty<string>());
            TrayTools.SetKeys(Array.Empty<string>());
            TraySingleClick.SetForTests(TraySingleClickTarget.RecentWindow);
            TrayDoubleClick.SetForTests(null);
            RemoteComponent.SetInstalledForTests(null);
            TranslateAccess.Reset();
            RoamService.Shared.ClearSessionForTests();
            ScreenTranslator.SetEnabled(true);
            Environment.SetEnvironmentVariable("BKCad_DATA", _oldEnv);
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string ModulesFile(string dir) => Path.Combine(dir, "modules.json");

    [Fact]
    public void SaveWritesNormalizedKeysAndReloadRoundTrips()
    {
        using var scope = new ModuleScope();
        var changed = 0;
        Action handler = () => changed++;
        AppModules.Changed += handler;
        try
        {
            var all = new[]
            {
                AppModule.ThreeD, AppModule.Pdf, AppModule.Pic, AppModule.Mail, AppModule.Erp, AppModule.Remote,
                AppModule.Translate,
            };
            Assert.Equal(all, AppModules.All);
            Assert.All(all, m => Assert.True(AppModules.IsEnabled(m)));

            AppModules.Save(new[] { AppModule.Translate, AppModule.Pdf, AppModule.Pdf });
            Assert.Equal(1, changed);
            Assert.False(AppModules.IsEnabled(AppModule.Pdf));
            Assert.False(AppModules.IsEnabled(AppModule.Translate));
            Assert.True(AppModules.IsEnabled(AppModule.ThreeD));
            Assert.True(AppModules.IsEnabled(AppModule.Pic));
            Assert.True(AppModules.IsEnabled(AppModule.Mail));
            Assert.True(AppModules.IsEnabled(AppModule.Erp));
            Assert.Equal("[\"pdf\",\"translate\"]", File.ReadAllText(ModulesFile(scope.Dir)));

            // Saving the same set again does not notify anyone.
            AppModules.Save(new[] { AppModule.Pdf, AppModule.Translate });
            Assert.Equal(1, changed);

            // A fresh process reads the same switches back from the profile.
            AppModules.SetKeys(Array.Empty<string>());
            Assert.Equal(2, changed);
            Assert.True(AppModules.IsEnabled(AppModule.Pdf));
            AppModules.Load();
            Assert.Equal(3, changed);
            Assert.False(AppModules.IsEnabled(AppModule.Pdf));
            Assert.False(AppModules.IsEnabled(AppModule.Translate));
            Assert.True(AppModules.IsEnabled(AppModule.ThreeD));
            Assert.True(AppModules.IsEnabled(AppModule.Pic));
            Assert.True(AppModules.IsEnabled(AppModule.Mail));
            Assert.True(AppModules.IsEnabled(AppModule.Erp));
        }
        finally
        {
            AppModules.Changed -= handler;
        }
    }

    [Fact]
    public void DamagedOrUnknownKeysLeaveModulesOn()
    {
        using var scope = new ModuleScope();
        File.WriteAllText(ModulesFile(scope.Dir), "[\"pdf\",\"nope\",3,\"PIC\",\"pdf\"]");
        AppModules.Load();
        Assert.False(AppModules.IsEnabled(AppModule.Pdf));
        Assert.False(AppModules.IsEnabled(AppModule.Pic));
        Assert.True(AppModules.IsEnabled(AppModule.Translate));
        Assert.True(AppModules.IsEnabled(AppModule.ThreeD));
        Assert.True(AppModules.IsEnabled(AppModule.Mail));
        Assert.True(AppModules.IsEnabled(AppModule.Erp));
        Assert.Equal(new[] { "pdf", "pic" }, AppModules.Normalize(new[] { "pic", "nope", "PDF", "pdf" }));

        // A missing profile file means every module is on.
        AppModules.Save(Array.Empty<AppModule>());
        Assert.True(AppModules.IsEnabled(AppModule.Pdf));
        File.Delete(ModulesFile(scope.Dir));
        Assert.Empty(AppStore.LoadDisabledModules());
        AppModules.Load();
        Assert.True(AppModules.IsEnabled(AppModule.Pic));

        // Broken JSON is ignored rather than taken as "all off".
        AppModules.Save(new[] { AppModule.Pdf });
        Assert.False(AppModules.IsEnabled(AppModule.Pdf));
        File.WriteAllText(ModulesFile(scope.Dir), "{broken");
        Assert.Empty(AppStore.LoadDisabledModules());
        AppModules.Load();
        Assert.True(AppModules.IsEnabled(AppModule.Pdf));

        // An object instead of an array is ignored too.
        File.WriteAllText(ModulesFile(scope.Dir), "{\"pdf\":true}");
        AppModules.Load();
        Assert.True(AppModules.IsEnabled(AppModule.Pdf));
    }

    [Fact]
    public void ModuleKeysAndLabelsAreStable()
    {
        Assert.Equal("3d", AppModules.Key(AppModule.ThreeD));
        Assert.Equal("pdf", AppModules.Key(AppModule.Pdf));
        Assert.Equal("pic", AppModules.Key(AppModule.Pic));
        Assert.Equal("mail", AppModules.Key(AppModule.Mail));
        Assert.Equal("erp", AppModules.Key(AppModule.Erp));
        Assert.Equal("remote", AppModules.Key(AppModule.Remote));
        Assert.Equal("translate", AppModules.Key(AppModule.Translate));
        Assert.Equal("Screen translate", AppModules.Label(AppModule.Translate));
        Assert.Equal("REMOTE", AppModules.Label(AppModule.Remote));

        Assert.True(AppModules.TryParse("PDF", out var pdf));
        Assert.Equal(AppModule.Pdf, pdf);
        Assert.True(AppModules.TryParse("remote", out var remote));
        Assert.Equal(AppModule.Remote, remote);
        Assert.True(AppModules.TryParse("translate", out var translate));
        Assert.Equal(AppModule.Translate, translate);
        Assert.False(AppModules.TryParse("2d", out _));
        Assert.False(AppModules.TryParse("", out _));
    }

    [Fact]
    public void RoamPayloadCarriesModuleSwitchesBothWays()
    {
        using var scope = new ModuleScope();
        AppModules.Save(new[] { AppModule.Mail, AppModule.Erp });
        var payload = RoamPayload.Build();
        Assert.Equal(1, (int)payload["schema"]!);
        Assert.Equal(new[] { "mail", "erp" }, payload["modules"]!.AsArray().Select(n => (string)n!).ToArray());
        var hash = RoamPayload.Hash(payload);

        var other = Path.Combine(Path.GetTempPath(), "bkcad_module_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", other);
            AppModules.SetKeys(Array.Empty<string>());
            Assert.True(AppModules.IsEnabled(AppModule.Mail));

            var result = RoamPayload.Apply(payload);
            Assert.True(result.Modules);
            Assert.True(result.Any);
            // Apply writes the profile; the shell then reloads the switches from it.
            AppModules.Load();
            Assert.False(AppModules.IsEnabled(AppModule.Mail));
            Assert.False(AppModules.IsEnabled(AppModule.Erp));
            Assert.True(AppModules.IsEnabled(AppModule.Pdf));
            Assert.Equal(hash, RoamPayload.Hash(RoamPayload.Build()));

            // Junk keys from the cloud are dropped and the list is normalized.
            var junk = new JsonObject
            {
                ["schema"] = 1,
                ["modules"] = new JsonArray("nope", "PIC", "pic"),
            };
            var junkResult = RoamPayload.Apply(junk);
            Assert.True(junkResult.Modules);
            Assert.Equal("[\"pic\"]", File.ReadAllText(ModulesFile(other)));

            // A payload without the group leaves the switches alone.
            AppModules.Load();
            var minimal = RoamPayload.Apply(new JsonObject { ["schema"] = 1, ["theme"] = "light" });
            Assert.False(minimal.Modules);
            AppModules.Load();
            Assert.False(AppModules.IsEnabled(AppModule.Pic));
            Assert.True(AppModules.IsEnabled(AppModule.Mail));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", scope.Dir);
            try { Directory.Delete(other, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void TrayToolSwitchesPersistAndIgnoreDamagedFiles()
    {
        using var scope = new ModuleScope();
        Assert.Equal(new[] { TrayTool.Screenshot, TrayTool.OnlineTranslate, TrayTool.Notepad, TrayTool.Calculator }, TrayTools.All);
        Assert.All(TrayTools.All, t => Assert.True(TrayTools.IsEnabled(t)));

        TrayTools.Save(new[] { TrayTool.Calculator, TrayTool.Screenshot, TrayTool.Screenshot });
        Assert.Equal("[\"screenshot\",\"calculator\"]", File.ReadAllText(Path.Combine(scope.Dir, "traytools.json")));
        Assert.False(TrayTools.IsEnabled(TrayTool.Screenshot));
        Assert.False(TrayTools.IsEnabled(TrayTool.Calculator));
        Assert.True(TrayTools.IsEnabled(TrayTool.OnlineTranslate));
        Assert.True(TrayTools.IsEnabled(TrayTool.Notepad));

        TrayTools.SetKeys(Array.Empty<string>());
        Assert.True(TrayTools.IsEnabled(TrayTool.Screenshot));
        TrayTools.Load();
        Assert.False(TrayTools.IsEnabled(TrayTool.Screenshot));
        Assert.False(TrayTools.IsEnabled(TrayTool.Calculator));
        Assert.True(TrayTools.IsEnabled(TrayTool.Notepad));

        Assert.True(TrayTools.TryParse("online-translate", out var online));
        Assert.Equal(TrayTool.OnlineTranslate, online);
        Assert.Equal(new[] { "notepad", "calculator" },
            TrayTools.Normalize(new[] { "notepad", "nope", "CalCulator", "notepad" }));

        var file = Path.Combine(scope.Dir, "traytools.json");
        File.WriteAllText(file, "{broken");
        TrayTools.Load();
        Assert.All(TrayTools.All, t => Assert.True(TrayTools.IsEnabled(t)));
        File.WriteAllText(file, "{\"screenshot\":true}");
        TrayTools.Load();
        Assert.All(TrayTools.All, t => Assert.True(TrayTools.IsEnabled(t)));
    }

    [Fact]
    public void TitleBarModeSwitchKeepsMailNextToErp()
    {
        using var scope = new ModuleScope();
        var method = typeof(TitleBarControl).GetMethod("VisibleModeLabels",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var labels = (List<string>)method.Invoke(null, null)!;
        Assert.Equal(new[] { "ERP", "MAIL", "PDF", "PIC", "2D", "3D", "REMOTE" }, labels);
    }

    [Fact]
    public void TrayDoubleClickTargetPersistsAndRespectsAvailability()
    {
        using var scope = new ModuleScope();
        var all = new[]
        {
            ModuleKind.Erp, ModuleKind.Mail, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.TwoD, ModuleKind.ThreeD,
            ModuleKind.Remote,
        };
        Assert.Equal(all, TrayDoubleClick.All);
        Assert.Equal(new[] { "ERP", "EMAIL", "PDF", "PIC", "2D", "3D", "REMOTE" },
            TrayDoubleClick.All.Select(TrayDoubleClick.Label));
        Assert.Null(TrayDoubleClick.Target);
        Assert.Null(TrayDoubleClick.ResolveTarget());
        Assert.True(TrayDoubleClick.TryParse("2d", out var twoD));
        Assert.Equal(ModuleKind.TwoD, twoD);
        Assert.Equal("3d", TrayDoubleClick.NormalizeKey("3D"));
        Assert.Null(TrayDoubleClick.NormalizeKey("nope"));
        Assert.Null(TrayDoubleClick.NormalizeKey(null));

        var file = Path.Combine(scope.Dir, "tray-double-click.txt");
        TrayDoubleClick.Save(ModuleKind.ThreeD);
        Assert.Equal("3d", File.ReadAllText(file));
        Assert.Equal(ModuleKind.ThreeD, TrayDoubleClick.ResolveTarget());

        // A fresh process reads the target back.
        TrayDoubleClick.SetForTests(null);
        Assert.Null(TrayDoubleClick.Target);
        TrayDoubleClick.Load();
        Assert.Equal(ModuleKind.ThreeD, TrayDoubleClick.Target);

        // A turned-off module (or a missing Remote component) makes double-click fall back.
        AppModules.Save(new[] { AppModule.ThreeD });
        Assert.Null(TrayDoubleClick.ResolveTarget());
        AppModules.Save(Array.Empty<AppModule>());
        Assert.Equal(ModuleKind.ThreeD, TrayDoubleClick.ResolveTarget());

        TrayDoubleClick.Save(ModuleKind.Remote);
        RemoteComponent.SetInstalledForTests(false);
        Assert.Null(TrayDoubleClick.ResolveTarget());
        RemoteComponent.SetInstalledForTests(true);
        Assert.Equal(ModuleKind.Remote, TrayDoubleClick.ResolveTarget());

        // Damaged or blank files mean "no target".
        TrayDoubleClick.Save(ModuleKind.TwoD);
        File.WriteAllText(file, "nope");
        TrayDoubleClick.Load();
        Assert.Null(TrayDoubleClick.Target);
        TrayDoubleClick.Save(ModuleKind.TwoD);
        File.WriteAllText(file, "   ");
        TrayDoubleClick.Load();
        Assert.Null(TrayDoubleClick.Target);

        // Clearing writes an empty file.
        TrayDoubleClick.Save(ModuleKind.Erp);
        TrayDoubleClick.Save(null);
        Assert.Null(TrayDoubleClick.Target);
        Assert.Equal("", File.ReadAllText(file));
        TrayDoubleClick.Load();
        Assert.Null(TrayDoubleClick.Target);
    }

    [Fact]
    public void TraySingleClickTargetPersistsAndRespectsAvailability()
    {
        using var scope = new ModuleScope();
        var all = new[]
        {
            TraySingleClickTarget.RecentWindow, TraySingleClickTarget.MainWindow,
            TraySingleClickTarget.Erp, TraySingleClickTarget.Mail, TraySingleClickTarget.Pdf,
            TraySingleClickTarget.Pic, TraySingleClickTarget.TwoD, TraySingleClickTarget.ThreeD,
            TraySingleClickTarget.Remote,
        };
        Assert.Equal(all, TraySingleClick.All);
        Assert.Equal(new[]
        {
            "Recent window", "Main window", "ERP", "EMAIL", "PDF", "PIC", "2D", "3D", "REMOTE",
        }, TraySingleClick.All.Select(TraySingleClick.Label));
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.Target);
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.ResolveTarget());
        Assert.Null(TraySingleClick.ModuleOf(TraySingleClickTarget.RecentWindow));
        Assert.Null(TraySingleClick.ModuleOf(TraySingleClickTarget.MainWindow));
        Assert.Equal(AppModule.Mail, TraySingleClick.ModuleOf(TraySingleClickTarget.Mail));
        Assert.True(TraySingleClick.TryParse("main", out var main));
        Assert.Equal(TraySingleClickTarget.MainWindow, main);
        Assert.True(TraySingleClick.TryParse("2D", out var twoD));
        Assert.Equal(TraySingleClickTarget.TwoD, twoD);
        Assert.False(TraySingleClick.TryParse("nope", out _));
        Assert.Equal("recent", TraySingleClick.NormalizeKey(null));
        Assert.Equal("recent", TraySingleClick.NormalizeKey("nope"));
        Assert.Equal("main", TraySingleClick.NormalizeKey("MAIN"));
        Assert.Equal("3d", TraySingleClick.NormalizeKey("3D"));

        var file = Path.Combine(scope.Dir, "tray-single-click.txt");
        TraySingleClick.Save(TraySingleClickTarget.MainWindow);
        Assert.Equal("main", File.ReadAllText(file));
        Assert.Equal(TraySingleClickTarget.MainWindow, TraySingleClick.ResolveTarget());

        // A fresh process reads the target back; a missing or damaged file means "recent window".
        TraySingleClick.SetForTests(TraySingleClickTarget.RecentWindow);
        TraySingleClick.Load();
        Assert.Equal(TraySingleClickTarget.MainWindow, TraySingleClick.Target);
        File.WriteAllText(file, "nope");
        TraySingleClick.Load();
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.Target);
        File.WriteAllText(file, "   ");
        TraySingleClick.Load();
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.Target);

        // A turned-off module (or a missing Remote component) falls back to the recent window.
        TraySingleClick.Save(TraySingleClickTarget.ThreeD);
        AppModules.Save(new[] { AppModule.ThreeD });
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.ResolveTarget());
        AppModules.Save(Array.Empty<AppModule>());
        Assert.Equal(TraySingleClickTarget.ThreeD, TraySingleClick.ResolveTarget());

        TraySingleClick.Save(TraySingleClickTarget.Remote);
        RemoteComponent.SetInstalledForTests(false);
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.ResolveTarget());
        RemoteComponent.SetInstalledForTests(true);
        Assert.Equal(TraySingleClickTarget.Remote, TraySingleClick.ResolveTarget());

        // An unknown enum value is saved as the default.
        TraySingleClick.Save((TraySingleClickTarget)99);
        Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.Target);
        Assert.Equal("recent", File.ReadAllText(file));
    }

    [Fact]
    public void TraySingleClickWaitsForDoubleClickOnlyWhenTheActionsDiffer()
    {
        using var scope = new ModuleScope();
        // Default: single opens the recent window, double opens the main window.
        Assert.False(TraySingleClick.NeedsDelay(TraySingleClickTarget.RecentWindow, null, mainDiffersFromRecent: false));
        Assert.True(TraySingleClick.NeedsDelay(TraySingleClickTarget.RecentWindow, null, mainDiffersFromRecent: true));
        Assert.False(TraySingleClick.NeedsDelay(TraySingleClickTarget.MainWindow, null, mainDiffersFromRecent: true));
        Assert.True(TraySingleClick.NeedsDelay(TraySingleClickTarget.ThreeD, null, mainDiffersFromRecent: false));

        // A configured double-click workspace only delays a different single-click target.
        Assert.True(TraySingleClick.NeedsDelay(TraySingleClickTarget.RecentWindow, ModuleKind.ThreeD, mainDiffersFromRecent: false));
        Assert.True(TraySingleClick.NeedsDelay(TraySingleClickTarget.MainWindow, ModuleKind.ThreeD, mainDiffersFromRecent: false));
        Assert.False(TraySingleClick.NeedsDelay(TraySingleClickTarget.ThreeD, ModuleKind.ThreeD, mainDiffersFromRecent: false));
        Assert.True(TraySingleClick.NeedsDelay(TraySingleClickTarget.Pdf, ModuleKind.ThreeD, mainDiffersFromRecent: false));
    }

    [Fact]
    public void TrayMenuShowsOnlySwitchedOnTools()
    {
        using var scope = new ModuleScope();
        static List<string?> Labels() => TrayIcon.AccessoryItems(() => { }, () => { }).Select(i => i.Label).ToList();

        var all = Labels();
        Assert.Equal(new[]
        {
            Loc.T("Screenshot"), Loc.T("Screen translate"), Loc.T("Online translation"), Loc.T("Notepad"), Loc.T("Calculator"),
        }, all);
        Assert.DoesNotContain(Loc.T("Enable screen translate"), all);
        Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);

        TrayTools.Save(new[] { TrayTool.Screenshot, TrayTool.Notepad });
        Assert.Equal(new[] { Loc.T("Screen translate"), Loc.T("Online translation"), Loc.T("Calculator") }, Labels());

        // Turning the translate module off drops both translate entries; other tools stay.
        AppModules.Save(new[] { AppModule.Translate });
        Assert.Equal(new[] { Loc.T("Calculator") }, Labels());
        // The module switch still hides its start-page button; the tray-tool switches do not.
        Assert.Equal(new[] { 4, 6, 7 }, ChooserColumns()[2]);

        AppModules.Save(Array.Empty<AppModule>());
        TrayTools.Save(TrayTools.All);
        Assert.Equal(new[] { Loc.T("Screen translate") }, Labels());
        ScreenTranslator.SetEnabled(false);
        Assert.Empty(Labels());
        Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);

        // "Enable screen translate" off hides only the screen translate entry; the start page keeps its button.
        TrayTools.Save(Array.Empty<TrayTool>());
        Assert.Equal(new[]
        {
            Loc.T("Screenshot"), Loc.T("Online translation"), Loc.T("Notepad"), Loc.T("Calculator"),
        }, Labels());
        Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);
        ScreenTranslator.SetEnabled(true);
        Assert.Contains(Loc.T("Screen translate"), Labels());
    }

    [Fact]
    public void RefusedAccountHidesTranslationEntriesAndTurnsOffScreenTranslate()
    {
        using var scope = new ModuleScope();
        var oldLang = Loc.Current;
        Loc.Set(Lang.En);
        try
        {
            static List<string?> Labels() => TrayIcon.AccessoryItems(() => { }, () => { }).Select(i => i.Label).ToList();
            ScreenTranslator.SetEnabled(true);
            Assert.True(ScreenTranslator.Enabled);
            Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);

            TranslateAccess.NoteException(new TranslateApiException("translate_disabled", "off"));

            Assert.True(TranslateAccess.IsBlocked);
            Assert.False(ScreenTranslator.Enabled);
            Assert.DoesNotContain(Loc.T("Screen translate"), Labels());
            Assert.DoesNotContain(Loc.T("Online translation"), Labels());
            Assert.Equal(new[]
            {
                Loc.T("Screenshot"), Loc.T("Notepad"), Loc.T("Calculator"),
            }, Labels());
            Assert.Equal(new[] { 4, 6, 7 }, ChooserColumns()[2]);

            // Startup/loading while refused persists the feature off and refuses to turn it back on.
            ScreenTranslator.Load();
            Assert.False(AppStore.LoadTranslateEnabled());
            Assert.False(ScreenTranslator.SetEnabled(true));
            Assert.False(AppStore.LoadTranslateEnabled());
            Assert.False(ScreenTranslator.Enabled);

            Assert.True(TrayTools.SetEnabled(TrayTool.OnlineTranslate, false));
            Assert.False(TrayTools.IsEnabled(TrayTool.OnlineTranslate));
            Assert.False(TrayTools.SetEnabled(TrayTool.OnlineTranslate, false));
            TrayTools.SetKeys(Array.Empty<string>());

            // Once the account is checked again it stays off until the user turns it back on.
            TranslateAccess.Reset();
            Assert.True(TranslateAccess.IsAllowed);
            Assert.False(ScreenTranslator.Enabled);
            ScreenTranslator.Load();
            Assert.False(AppStore.LoadTranslateEnabled());
            Assert.Equal(new[]
            {
                Loc.T("Screenshot"), Loc.T("Online translation"), Loc.T("Notepad"), Loc.T("Calculator"),
            }, Labels());
            Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);

            ScreenTranslator.SetEnabled(true);
            Assert.True(ScreenTranslator.Enabled);
            Assert.Contains(Loc.T("Screen translate"), Labels());
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }

    [Fact]
    public void TrayMenuListsWorkspacesInTitleOrderWithoutNewWindow()
    {
        using var scope = new ModuleScope();
        var oldLang = Loc.Current;
        Loc.Set(Lang.En);
        try
        {
            var fired = new List<ModuleKind>();
            var closedTabs = 0;
            var menu = TrayIcon.BuildMenuItems(() => { }, () => closedTabs++, fired.Add, () => { },
                Array.Empty<(string Label, Action Run)>(), TrayIcon.AccessoryItems(() => { }, () => { }), ModuleKind.Pdf);

            Assert.DoesNotContain(menu, i => (i.Label ?? "").Contains("New window", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Show main window", menu[0].Label);
            Assert.NotNull(menu[0].Accent);
            Assert.Equal("Close all tabs", menu[1].Label);
            Assert.Equal("x", menu[1].Icon?.Name);
            menu[1].Action!();
            Assert.Equal(1, closedTabs);
            Assert.Contains(menu, i => i.Header == Loc.T("Workspaces"));
            Assert.DoesNotContain(menu, i => i.Header == Loc.T("Open windows"));

            var modules = menu.Where(i => i.Module != null).ToList();
            Assert.Equal(new ModuleKind?[]
            {
                ModuleKind.Erp, ModuleKind.Mail, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.TwoD, ModuleKind.ThreeD,
                ModuleKind.Remote,
            }, modules.Select(i => i.Module));
            Assert.Equal(new[] { "ERP", "MAIL", "PDF", "PIC", "2D", "3D", "REMOTE" }, modules.Select(i => i.Label));
            Assert.Equal(new[] { "monitor", "mail", "file-text", "image", "pencil", "layers", "app-window" }, modules.Select(i => i.Icon?.Name));
            Assert.Equal(new[] { false, false, true, false, false, false, false }, modules.Select(i => i.Checked));

            foreach (var item in modules) item.Action!();
            Assert.Equal(new[]
            {
                ModuleKind.Erp, ModuleKind.Mail, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.TwoD, ModuleKind.ThreeD,
                ModuleKind.Remote,
            }, fired);

            var exit = Assert.Single(menu, i => i.Label == Loc.T("Exit"));
            Assert.True(exit.Danger);
            Assert.Equal("log-out", exit.Icon?.Name);
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }

    [Fact]
    public void TrayMenuLeavesOutTurnedOffWorkspacesButKeeps2D()
    {
        using var scope = new ModuleScope();
        var oldLang = Loc.Current;
        Loc.Set(Lang.En);
        try
        {
            static List<ModuleKind?> Kinds() => TrayIcon.WorkspaceItems(_ => { }).Select(i => i.Module).ToList();
            Assert.Equal(new ModuleKind?[]
            {
                ModuleKind.Erp, ModuleKind.Mail, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.TwoD, ModuleKind.ThreeD,
                ModuleKind.Remote,
            }, Kinds());

            AppModules.Save(new[] { AppModule.Erp, AppModule.Pdf, AppModule.ThreeD, AppModule.Mail, AppModule.Translate });
            Assert.Equal(new ModuleKind?[] { ModuleKind.Pic, ModuleKind.TwoD, ModuleKind.Remote }, Kinds());

            AppModules.Save(new[] { AppModule.Erp, AppModule.Pdf, AppModule.Pic, AppModule.ThreeD, AppModule.Mail, AppModule.Remote, AppModule.Translate });
            Assert.Equal(new ModuleKind?[] { ModuleKind.TwoD }, Kinds());

            TrayTools.Save(TrayTools.All);
            var menu = TrayIcon.BuildMenuItems(() => { }, () => { }, _ => { }, () => { },
                new[] { ("First", (Action)(() => { })), ("Second", (Action)(() => { })) },
                TrayIcon.AccessoryItems(() => { }, () => { }), ModuleKind.TwoD);
            Assert.Contains(menu, i => i.Header == Loc.T("Open windows"));
            Assert.Equal(new[] { "First", "Second" }, menu.Where(i => i.Label is "First" or "Second").Select(i => i.Label));
            Assert.DoesNotContain(menu, i => i.Header == Loc.T("Tools"));
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }

    [Fact]
    public void TrayToolsAndWorkspaceHeadersAreLocalized()
    {
        using var scope = new ModuleScope();
        var oldLang = Loc.Current;
        try
        {
            Loc.Set(Lang.Zh);
            Assert.Equal("工作区", Loc.T("Workspaces"));
            Assert.Equal("已打开的窗口", Loc.T("Open windows"));
            Assert.Equal("工具", Loc.T("Tools"));
            Assert.Equal("显示主窗口", Loc.T("Show main window"));
            Assert.Equal("关闭所有标签", Loc.T("Close all tabs"));
            Assert.Equal("关闭所有", Loc.T("Close all"));
            Assert.Equal("退出", Loc.T("Exit"));

            var tools = TrayIcon.AccessoryItems(() => { }, () => { });
            Assert.Equal(new[] { "screenshot", "languages", "type", "file-text", "calculator" }, tools.Select(i => i.Icon?.Name));
            Assert.All(tools, i => Assert.NotNull(i.Accent));
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }

    [Fact]
    public void RoamPayloadCarriesTrayToolSwitchesBothWays()
    {
        using var scope = new ModuleScope();
        TrayTools.Save(new[] { TrayTool.Screenshot, TrayTool.OnlineTranslate });
        var payload = RoamPayload.Build();
        Assert.Equal(new[] { "screenshot", "online-translate" },
            payload["trayTools"]!.AsArray().Select(n => (string)n!).ToArray());
        var hash = RoamPayload.Hash(payload);

        var other = Path.Combine(Path.GetTempPath(), "bkcad_module_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", other);
            TrayTools.SetKeys(Array.Empty<string>());
            Assert.True(TrayTools.IsEnabled(TrayTool.Screenshot));

            var result = RoamPayload.Apply(payload);
            Assert.True(result.TrayTools);
            Assert.True(result.Any);
            TrayTools.Load();
            Assert.False(TrayTools.IsEnabled(TrayTool.Screenshot));
            Assert.False(TrayTools.IsEnabled(TrayTool.OnlineTranslate));
            Assert.True(TrayTools.IsEnabled(TrayTool.Notepad));
            Assert.Equal(hash, RoamPayload.Hash(RoamPayload.Build()));

            var junk = new JsonObject
            {
                ["schema"] = 1,
                ["trayTools"] = new JsonArray("nope", "Calculator", "calculator"),
            };
            var junkResult = RoamPayload.Apply(junk);
            Assert.True(junkResult.TrayTools);
            Assert.Equal("[\"calculator\"]", File.ReadAllText(Path.Combine(other, "traytools.json")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", scope.Dir);
            try { Directory.Delete(other, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void RoamPayloadCarriesTraySingleClickBothWays()
    {
        using var scope = new ModuleScope();
        TraySingleClick.Save(TraySingleClickTarget.MainWindow);
        var payload = RoamPayload.Build();
        Assert.Equal("main", (string?)payload["traySingleClick"]);
        var hash = RoamPayload.Hash(payload);

        var other = Path.Combine(Path.GetTempPath(), "bkcad_module_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", other);
            TraySingleClick.SetForTests(TraySingleClickTarget.RecentWindow);

            var result = RoamPayload.Apply(payload);
            Assert.True(result.TraySingleClick);
            Assert.True(result.Any);
            TraySingleClick.Load();
            Assert.Equal(TraySingleClickTarget.MainWindow, TraySingleClick.Target);
            Assert.Equal(hash, RoamPayload.Hash(RoamPayload.Build()));

            var upper = new JsonObject { ["schema"] = 1, ["traySingleClick"] = "PDF" };
            Assert.True(RoamPayload.Apply(upper).TraySingleClick);
            Assert.Equal("pdf", File.ReadAllText(Path.Combine(other, "tray-single-click.txt")));

            var junk = new JsonObject { ["schema"] = 1, ["traySingleClick"] = "nope" };
            Assert.True(RoamPayload.Apply(junk).TraySingleClick);
            TraySingleClick.Load();
            Assert.Equal(TraySingleClickTarget.RecentWindow, TraySingleClick.Target);
            Assert.Equal("recent", File.ReadAllText(Path.Combine(other, "tray-single-click.txt")));

            var minimal = new JsonObject { ["schema"] = 1 };
            Assert.False(RoamPayload.Apply(minimal).TraySingleClick);
            TraySingleClick.SetForTests(TraySingleClickTarget.ThreeD);
            Assert.False(RoamPayload.Apply(minimal).TraySingleClick);
            Assert.Equal(TraySingleClickTarget.ThreeD, TraySingleClick.Target);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", scope.Dir);
            try { Directory.Delete(other, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void RoamPayloadCarriesTrayDoubleClickBothWays()
    {
        using var scope = new ModuleScope();
        TrayDoubleClick.Save(ModuleKind.ThreeD);
        var payload = RoamPayload.Build();
        Assert.Equal("3d", (string?)payload["trayDoubleClick"]);
        var hash = RoamPayload.Hash(payload);

        var other = Path.Combine(Path.GetTempPath(), "bkcad_module_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);
        try
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", other);
            TrayDoubleClick.SetForTests(null);

            var result = RoamPayload.Apply(payload);
            Assert.True(result.TrayDoubleClick);
            Assert.True(result.Any);
            TrayDoubleClick.Load();
            Assert.Equal(ModuleKind.ThreeD, TrayDoubleClick.Target);
            Assert.Equal(hash, RoamPayload.Hash(RoamPayload.Build()));

            var upper = new JsonObject { ["schema"] = 1, ["trayDoubleClick"] = "3D" };
            Assert.True(RoamPayload.Apply(upper).TrayDoubleClick);
            Assert.Equal("3d", File.ReadAllText(Path.Combine(other, "tray-double-click.txt")));

            var junk = new JsonObject { ["schema"] = 1, ["trayDoubleClick"] = "nope" };
            Assert.True(RoamPayload.Apply(junk).TrayDoubleClick);
            TrayDoubleClick.Load();
            Assert.Null(TrayDoubleClick.Target);
            Assert.Equal("", File.ReadAllText(Path.Combine(other, "tray-double-click.txt")));

            var minimal = new JsonObject { ["schema"] = 1 };
            Assert.False(RoamPayload.Apply(minimal).TrayDoubleClick);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", scope.Dir);
            try { Directory.Delete(other, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void LaunchKindsMapToTheirModules()
    {
        Assert.Equal((AppModule?)AppModule.ThreeD, Program.ModuleOf(StartupKind.Open3D));
        Assert.Equal((AppModule?)AppModule.Pdf, Program.ModuleOf(StartupKind.NewPdf));
        Assert.Equal((AppModule?)AppModule.Pdf, Program.ModuleOf(StartupKind.OpenPdf));
        Assert.Equal((AppModule?)AppModule.Pdf, Program.ModuleOf(StartupKind.OpenDimension));
        Assert.Equal((AppModule?)AppModule.Pic, Program.ModuleOf(StartupKind.NewPaint));
        Assert.Equal((AppModule?)AppModule.Pic, Program.ModuleOf(StartupKind.OpenPaint));
        Assert.Equal((AppModule?)AppModule.Mail, Program.ModuleOf(StartupKind.Mail));
        Assert.Equal((AppModule?)AppModule.Erp, Program.ModuleOf(StartupKind.Erp));
        Assert.Equal((AppModule?)AppModule.Remote, Program.ModuleOf(StartupKind.Remote));
        Assert.Null(Program.ModuleOf(StartupKind.New2D));
        Assert.Null(Program.ModuleOf(StartupKind.Open2D));
        Assert.Null(Program.ModuleOf(StartupKind.Minimize));
    }

    [Fact]
    public void StartPageButtonsMapToTheirChoices()
    {
        Assert.Equal(StartupKind.NewPdf, StartupChooserForm.ButtonChoice(0)?.Kind);
        Assert.Equal(StartupKind.New2D, StartupChooserForm.ButtonChoice(1)?.Kind);
        Assert.Equal(StartupKind.NewPaint, StartupChooserForm.ButtonChoice(2)?.Kind);
        Assert.Equal(StartupKind.Mail, StartupChooserForm.ButtonChoice(8)?.Kind);
        Assert.Equal(StartupKind.Erp, StartupChooserForm.ButtonChoice(9)?.Kind);
        Assert.Equal(StartupKind.Remote, StartupChooserForm.ButtonChoice(11)?.Kind);
        Assert.Equal(StartupKind.Minimize, StartupChooserForm.ButtonChoice(12)?.Kind);
        Assert.Null(StartupChooserForm.ButtonChoice(3));
        Assert.Null(StartupChooserForm.ButtonChoice(10));
    }

    private static int[][] ChooserColumns()
    {
        var method = typeof(StartupChooserForm).GetMethod("Columns", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (int[][])method.Invoke(null, null)!;
    }

    private static Dictionary<int, System.Drawing.RectangleF> ChooserLayout(float width)
    {
        var method = typeof(StartupChooserForm).GetMethod("BuildLayout", BindingFlags.NonPublic | BindingFlags.Static)!;
        var slots = (System.Collections.IEnumerable)method.Invoke(null, new object[] { width })!;
        var layout = new Dictionary<int, System.Drawing.RectangleF>();
        foreach (var slot in slots)
        {
            var type = slot.GetType();
            var idx = (int)type.GetProperty("Idx")!.GetValue(slot)!;
            var rect = (System.Drawing.RectangleF)type.GetProperty("Rect")!.GetValue(slot)!;
            layout[idx] = rect;
        }
        return layout;
    }

    private static string ChooserOpenFilter()
    {
        var method = typeof(StartupChooserForm).GetMethod("OpenFilter", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, null)!;
    }

    [Fact]
    public void StartPageHidesButtonsOfTurnedOffModules()
    {
        using var scope = new ModuleScope();
        // Left: Open, Minimize, ERP, EMAIL, REMOTE; middle: New PDF, New DWG, New picture; right: the tools.
        Assert.Equal(new[] { 3, 12, 9, 8, 11 }, ChooserColumns()[0]);
        Assert.Equal(new[] { 0, 1, 2 }, ChooserColumns()[1]);
        Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);

        AppModules.Save(new[] { AppModule.Erp, AppModule.Mail, AppModule.Pdf, AppModule.Pic, AppModule.Translate });
        var cols = ChooserColumns();
        Assert.Equal(new[] { 3, 12, 11 }, cols[0]);
        Assert.Equal(new[] { 1 }, cols[1]);
        Assert.Equal(new[] { 4, 6, 7 }, cols[2]);

        AppModules.Save(new[] { AppModule.ThreeD });
        cols = ChooserColumns();
        Assert.Equal(new[] { 3, 12, 9, 8, 11 }, cols[0]);
        Assert.Equal(new[] { 0, 1, 2 }, cols[1]);
        Assert.Equal(new[] { 4, 5, 6, 7 }, cols[2]);

        // REMOTE needs both the module switch and the remote component.
        RemoteComponent.SetInstalledForTests(false);
        Assert.Equal(new[] { 3, 12, 9, 8 }, ChooserColumns()[0]);
        RemoteComponent.SetInstalledForTests(true);
        AppModules.Save(new[] { AppModule.Remote });
        Assert.Equal(new[] { 3, 12, 9, 8 }, ChooserColumns()[0]);

        // Minimize stays on the start page even when every module is off.
        AppModules.Save(AppModules.All.ToArray());
        Assert.Equal(new[] { 3, 12 }, ChooserColumns()[0]);
        Assert.Equal(new[] { 1 }, ChooserColumns()[1]);
        Assert.Equal(new[] { 4, 6, 7 }, ChooserColumns()[2]);
    }

    [Fact]
    public void StartPageMinimizeSitsUnderOpenAndEverythingFits()
    {
        using var scope = new ModuleScope();
        var layout = ChooserLayout(680f);
        var open = layout[3];
        var minimize = layout[12];
        var remote = layout[11];

        Assert.Equal(open.X, minimize.X, 2);
        Assert.Equal(open.Width, minimize.Width, 2);
        Assert.Equal(open.Bottom + 8f, minimize.Y, 2);
        Assert.Equal(open.Height, minimize.Height, 2);
        Assert.Equal(open.X, remote.X, 2);
        Assert.Equal(open.Width, remote.Width, 2);
        Assert.True(minimize.Bottom < remote.Top);

        foreach (var rect in layout.Values)
        {
            Assert.InRange(rect.Left, 0f, 680f);
            Assert.InRange(rect.Top, 0f, 556f);
            Assert.InRange(rect.Right, 0f, 680f);
            Assert.InRange(rect.Bottom, 0f, 556f);
        }

        // The right columns stay centred on the left stack.
        var leftCenter = (open.Top + remote.Bottom) / 2f;
        var toolCenter = (layout[4].Top + layout[7].Bottom) / 2f;
        var newCenter = (layout[0].Top + layout[2].Bottom) / 2f;
        Assert.Equal(leftCenter, toolCenter, 2);
        Assert.Equal(leftCenter, newCenter, 2);
    }

    [Fact]
    public void StartPageMinimizeButtonIsLocalized()
    {
        var oldLang = Loc.Current;
        try
        {
            Loc.Set(Lang.Zh);
            Assert.Equal("最小化", Loc.T("Minimize"));
            Assert.Equal("REMOTE", Loc.T(AppModules.Label(AppModule.Remote)));
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }

    [Fact]
    public void StartPageOpenFilterLeavesOutTurnedOffTypes()
    {
        using var scope = new ModuleScope();
        var oldLang = Loc.Current;
        Loc.Set(Lang.En);
        try
        {
            var all = ChooserOpenFilter();
            Assert.Contains("PDF documents (*.pdf)|*.pdf", all);
            Assert.Contains("Dimension files (*.bk2d)|*.bk2d", all);
            Assert.Contains("3D parts and models", all);
            Assert.Contains("Pictures (*.png;*.jpg", all);
            Assert.Contains("Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad", all);
            Assert.Contains("All files (*.*)|*.*", all);

            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic });
            var noPdfPic = ChooserOpenFilter();
            Assert.DoesNotContain("*.pdf", noPdfPic);
            Assert.DoesNotContain("PDF documents", noPdfPic);
            Assert.DoesNotContain("*.bk2d", noPdfPic);
            Assert.DoesNotContain("Dimension files", noPdfPic);
            Assert.DoesNotContain("*.png", noPdfPic);
            Assert.DoesNotContain("Pictures", noPdfPic);
            Assert.Contains("3D parts and models", noPdfPic);
            Assert.Contains("*.dwg;*.dxf;*.cad", noPdfPic);
            Assert.Contains("All files (*.*)|*.*", noPdfPic);

            AppModules.Save(new[] { AppModule.ThreeD });
            var no3D = ChooserOpenFilter();
            Assert.DoesNotContain("3D parts", no3D);
            Assert.DoesNotContain("*.step", no3D);
            Assert.Contains("PDF documents", no3D);
            Assert.Contains("Dimension files (*.bk2d)|*.bk2d", no3D);
            Assert.Contains("Pictures", no3D);
            Assert.Contains("All files (*.*)|*.*", no3D);

            // In Chinese the partial filter is composed from the localized pieces.
            Loc.Set(Lang.Zh);
            AppModules.Save(new[] { AppModule.ThreeD });
            var zh = ChooserOpenFilter();
            Assert.Contains("PDF 文档 (*.pdf)|*.pdf", zh);
            Assert.Contains("尺寸文件 (*.bk2d)|*.bk2d", zh);
            Assert.Contains("图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp", zh);
            Assert.Contains("所有文件 (*.*)|*.*", zh);
            AppModules.Save(Array.Empty<AppModule>());
            Assert.Contains("支持的文件 (*.pdf;*.bk2d;*.dwg", Loc.T(ChooserOpenFilter()));
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }

    private static string ChooserText(string method)
    {
        var info = typeof(StartupChooserForm).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)info.Invoke(null, null)!;
    }

    [Fact]
    public void StartPageCopyNamesOnlyTurnedOnKinds()
    {
        using var scope = new ModuleScope();
        var oldLang = Loc.Current;
        const string enModels = "3D models: STEP/STP, IGES/IGS, STL, SLDPRT, X_T, BK3D, JSON.";
        const string zhModels = "3D 模型：STEP/STP、IGES/IGS、STL、SLDPRT、X_T、BK3D、JSON。";
        try
        {
            Loc.Set(Lang.En);
            Assert.Equal("Create PDF, a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: PDF, DWG/DXF/CAD, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));
            Assert.Equal(enModels, ChooserText("ModelFormatsLine"));

            // Save() takes the modules that are turned off.
            AppModules.Save(new[] { AppModule.ThreeD });
            Assert.Equal("Create PDF, a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: PDF, DWG/DXF/CAD, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));
            Assert.Equal("", ChooserText("ModelFormatsLine"));

            AppModules.Save(new[] { AppModule.Pic });
            Assert.Equal("Create PDF or a drawing, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: PDF, DWG/DXF/CAD.", ChooserText("SupportedLine"));
            Assert.Equal(enModels, ChooserText("ModelFormatsLine"));

            AppModules.Save(new[] { AppModule.Pdf });
            Assert.Equal("Create a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));
            Assert.Equal(enModels, ChooserText("ModelFormatsLine"));

            AppModules.Save(new[] { AppModule.Pdf, AppModule.ThreeD });
            Assert.Equal("Create a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));
            Assert.Equal("", ChooserText("ModelFormatsLine"));

            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic });
            Assert.Equal("Create a drawing, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD.", ChooserText("SupportedLine"));
            Assert.Equal(enModels, ChooserText("ModelFormatsLine"));

            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic, AppModule.ThreeD });
            Assert.Equal("Create a drawing, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD.", ChooserText("SupportedLine"));
            Assert.Equal("", ChooserText("ModelFormatsLine"));

            Loc.Set(Lang.Zh);
            AppModules.Save(Array.Empty<AppModule>());
            Assert.Equal("新建 PDF、图形或图片，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：PDF、DWG/DXF/CAD、PNG/JPG/BMP/GIF/WebP。", ChooserText("SupportedLine"));
            Assert.Equal(zhModels, ChooserText("ModelFormatsLine"));
            AppModules.Save(new[] { AppModule.Pic });
            Assert.Equal("新建 PDF 或图形，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：PDF、DWG/DXF/CAD。", ChooserText("SupportedLine"));
            Assert.Equal(zhModels, ChooserText("ModelFormatsLine"));
            AppModules.Save(new[] { AppModule.Pdf });
            Assert.Equal("新建图形或图片，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：DWG/DXF/CAD、PNG/JPG/BMP/GIF/WebP。", ChooserText("SupportedLine"));
            Assert.Equal(zhModels, ChooserText("ModelFormatsLine"));
            AppModules.Save(new[] { AppModule.Pdf, AppModule.ThreeD });
            Assert.Equal("支持：DWG/DXF/CAD、PNG/JPG/BMP/GIF/WebP。", ChooserText("SupportedLine"));
            Assert.Equal("", ChooserText("ModelFormatsLine"));
            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic, AppModule.ThreeD });
            Assert.Equal("新建图形，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：DWG/DXF/CAD。", ChooserText("SupportedLine"));
            Assert.Equal("", ChooserText("ModelFormatsLine"));
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }
}
