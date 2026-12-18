using System.Reflection;
using System.Text.Json.Nodes;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Roam;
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
            RoamService.Shared.NotifyLocalChanged();
        }

        public string Dir { get; }

        public void Dispose()
        {
            AppModules.SetKeys(Array.Empty<string>());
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
                AppModule.ThreeD, AppModule.Pdf, AppModule.Pic, AppModule.Mail, AppModule.Erp, AppModule.Translate,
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
        Assert.Equal("translate", AppModules.Key(AppModule.Translate));
        Assert.Equal("Screen translate", AppModules.Label(AppModule.Translate));

        Assert.True(AppModules.TryParse("PDF", out var pdf));
        Assert.Equal(AppModule.Pdf, pdf);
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
    public void TrayMenuDropsTranslateEntriesWhenModuleIsOff()
    {
        using var scope = new ModuleScope();
        var on = TrayIcon.AccessoryItems(() => { }, () => { }, () => { });
        var onLabels = on.Select(i => i.Label).ToList();
        Assert.Equal(6, onLabels.Count);
        Assert.Contains(Loc.T("Screenshot"), onLabels);
        Assert.Contains(Loc.T("Screen translate"), onLabels);
        Assert.Contains(Loc.T("Enable screen translate"), onLabels);
        Assert.Contains(Loc.T("Online translation"), onLabels);
        Assert.Contains(Loc.T("Notepad"), onLabels);
        Assert.Contains(Loc.T("Calculator"), onLabels);

        AppModules.Save(new[] { AppModule.Translate });
        var off = TrayIcon.AccessoryItems(() => { }, () => { }, () => { });
        var offLabels = off.Select(i => i.Label).ToList();
        Assert.Equal(3, offLabels.Count);
        Assert.Contains(Loc.T("Screenshot"), offLabels);
        Assert.Contains(Loc.T("Notepad"), offLabels);
        Assert.Contains(Loc.T("Calculator"), offLabels);
        Assert.DoesNotContain(Loc.T("Screen translate"), offLabels);
        Assert.DoesNotContain(Loc.T("Enable screen translate"), offLabels);
        Assert.DoesNotContain(Loc.T("Online translation"), offLabels);

        // Other modules do not touch the tray menu.
        AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic, AppModule.Erp, AppModule.Mail, AppModule.ThreeD });
        var others = TrayIcon.AccessoryItems(() => { }, () => { }, () => { });
        Assert.Equal(6, others.Count);
    }

    [Fact]
    public void LaunchKindsMapToTheirModules()
    {
        Assert.Equal((AppModule?)AppModule.ThreeD, Program.ModuleOf(StartupKind.Open3D));
        Assert.Equal((AppModule?)AppModule.Pdf, Program.ModuleOf(StartupKind.NewPdf));
        Assert.Equal((AppModule?)AppModule.Pdf, Program.ModuleOf(StartupKind.OpenPdf));
        Assert.Equal((AppModule?)AppModule.Pic, Program.ModuleOf(StartupKind.NewPaint));
        Assert.Equal((AppModule?)AppModule.Pic, Program.ModuleOf(StartupKind.OpenPaint));
        Assert.Equal((AppModule?)AppModule.Mail, Program.ModuleOf(StartupKind.Mail));
        Assert.Equal((AppModule?)AppModule.Erp, Program.ModuleOf(StartupKind.Erp));
        Assert.Null(Program.ModuleOf(StartupKind.New2D));
        Assert.Null(Program.ModuleOf(StartupKind.Open2D));
    }

    private static int[][] ChooserColumns()
    {
        var method = typeof(StartupChooserForm).GetMethod("Columns", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (int[][])method.Invoke(null, null)!;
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
        // Left: Open, ERP, EMAIL; middle: New PDF, New DWG, New picture; right: the tools.
        Assert.Equal(new[] { 3, 9, 8 }, ChooserColumns()[0]);
        Assert.Equal(new[] { 0, 1, 2 }, ChooserColumns()[1]);
        Assert.Equal(new[] { 4, 5, 6, 7 }, ChooserColumns()[2]);

        AppModules.Save(new[] { AppModule.Erp, AppModule.Mail, AppModule.Pdf, AppModule.Pic, AppModule.Translate });
        var cols = ChooserColumns();
        Assert.Equal(new[] { 3 }, cols[0]);
        Assert.Equal(new[] { 1 }, cols[1]);
        Assert.Equal(new[] { 4, 6, 7 }, cols[2]);

        AppModules.Save(new[] { AppModule.ThreeD });
        cols = ChooserColumns();
        Assert.Equal(new[] { 3, 9, 8 }, cols[0]);
        Assert.Equal(new[] { 0, 1, 2 }, cols[1]);
        Assert.Equal(new[] { 4, 5, 6, 7 }, cols[2]);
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
            Assert.Contains("3D parts and models", all);
            Assert.Contains("Pictures (*.png;*.jpg", all);
            Assert.Contains("Drawings (*.dwg;*.dxf;*.cad)|*.dwg;*.dxf;*.cad", all);
            Assert.Contains("All files (*.*)|*.*", all);

            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic });
            var noPdfPic = ChooserOpenFilter();
            Assert.DoesNotContain("*.pdf", noPdfPic);
            Assert.DoesNotContain("PDF documents", noPdfPic);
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
            Assert.Contains("Pictures", no3D);
            Assert.Contains("All files (*.*)|*.*", no3D);

            // In Chinese the partial filter is composed from the localized pieces.
            Loc.Set(Lang.Zh);
            AppModules.Save(new[] { AppModule.ThreeD });
            var zh = ChooserOpenFilter();
            Assert.Contains("PDF 文档 (*.pdf)|*.pdf", zh);
            Assert.Contains("图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp", zh);
            Assert.Contains("所有文件 (*.*)|*.*", zh);
            AppModules.Save(Array.Empty<AppModule>());
            Assert.Contains("支持的文件 (*.pdf;*.dwg", Loc.T(ChooserOpenFilter()));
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
        try
        {
            Loc.Set(Lang.En);
            Assert.Equal("Create PDF, a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: PDF, DWG/DXF/CAD, 3D formats, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));

            // Save() takes the modules that are turned off.
            AppModules.Save(new[] { AppModule.ThreeD });
            Assert.Equal("Create PDF, a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: PDF, DWG/DXF/CAD, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));

            AppModules.Save(new[] { AppModule.Pic });
            Assert.Equal("Create PDF or a drawing, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: PDF, DWG/DXF/CAD, 3D formats.", ChooserText("SupportedLine"));

            AppModules.Save(new[] { AppModule.Pdf });
            Assert.Equal("Create a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD, 3D formats, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));

            AppModules.Save(new[] { AppModule.Pdf, AppModule.ThreeD });
            Assert.Equal("Create a drawing or a picture, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD, PNG/JPG/BMP/GIF/WebP.", ChooserText("SupportedLine"));

            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic });
            Assert.Equal("Create a drawing, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD, 3D formats.", ChooserText("SupportedLine"));

            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic, AppModule.ThreeD });
            Assert.Equal("Create a drawing, or open an existing file.", ChooserText("SubtitleLine"));
            Assert.Equal("Supported: DWG/DXF/CAD.", ChooserText("SupportedLine"));

            Loc.Set(Lang.Zh);
            AppModules.Save(Array.Empty<AppModule>());
            Assert.Equal("新建 PDF、图形或图片，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：PDF、DWG/DXF/CAD、3D 模型、PNG/JPG/BMP/GIF/WebP。", ChooserText("SupportedLine"));
            AppModules.Save(new[] { AppModule.Pic });
            Assert.Equal("新建 PDF 或图形，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：PDF、DWG/DXF/CAD、3D 模型。", ChooserText("SupportedLine"));
            AppModules.Save(new[] { AppModule.Pdf });
            Assert.Equal("新建图形或图片，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：DWG/DXF/CAD、3D 模型、PNG/JPG/BMP/GIF/WebP。", ChooserText("SupportedLine"));
            AppModules.Save(new[] { AppModule.Pdf, AppModule.Pic, AppModule.ThreeD });
            Assert.Equal("新建图形，或打开已有文件。", ChooserText("SubtitleLine"));
            Assert.Equal("支持：DWG/DXF/CAD。", ChooserText("SupportedLine"));
        }
        finally
        {
            Loc.Set(oldLang);
        }
    }
}
