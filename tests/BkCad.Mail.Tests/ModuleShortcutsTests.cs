using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Roam;
using BkCad.App.Translate;

namespace BkCad.Mail.Tests;

public sealed class ModuleShortcutsTests
{
    private sealed class DataDirScope : IDisposable
    {
        private readonly string? _old;

        public DataDirScope()
        {
            _old = Environment.GetEnvironmentVariable("BKCad_DATA");
            Dir = Path.Combine(Path.GetTempPath(), "bkcad_shortcut_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
        }

        public string Dir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static HotkeyGesture Parse(string text)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture), $"Could not parse {text}");
        return gesture;
    }

    private static string Format(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> map,
        ModuleKind module,
        ModuleShortcutAction action) => map[module][action].Format();

    private static void AssertDefaults(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> map)
    {
        foreach (var module in ModuleShortcuts.ConfigurableModules)
        {
            var expectedActions = module is ModuleKind.Mail or ModuleKind.Erp
                ? new[] { ModuleShortcutAction.Undo, ModuleShortcutAction.Redo, ModuleShortcutAction.Save }
                : new[]
                {
                    ModuleShortcutAction.Undo, ModuleShortcutAction.Redo,
                    ModuleShortcutAction.Save, ModuleShortcutAction.SaveAs,
                };
            Assert.Equal(expectedActions, ModuleShortcuts.ActionsFor(module));
            Assert.Equal(expectedActions, map[module].Keys);
            Assert.Equal("Ctrl+Z", Format(map, module, ModuleShortcutAction.Undo));
            Assert.Equal("Ctrl+Y", Format(map, module, ModuleShortcutAction.Redo));
            Assert.Equal("Ctrl+S", Format(map, module, ModuleShortcutAction.Save));
            if (expectedActions.Length == 4)
                Assert.Equal("Ctrl+Shift+S", Format(map, module, ModuleShortcutAction.SaveAs));
            var values = map[module].Values.ToList();
            Assert.All(values, g => Assert.True(g.IsValid));
            Assert.Equal(values.Count, values.Distinct().Count());
        }
    }

    [Fact]
    public void DefaultsAreValidUniqueAndCompleteForEveryConfigurableModule()
    {
        Assert.Equal(
            new[] { ModuleKind.TwoD, ModuleKind.ThreeD, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.Mail, ModuleKind.Erp },
            ModuleShortcuts.ConfigurableModules);
        Assert.Equal(
            new[] { "2d", "3d", "pdf", "pic", "mail", "erp" },
            ModuleShortcuts.ConfigurableModules.Select(ModuleShortcuts.ModuleKey));
        Assert.Equal(ModuleShortcuts.ConfigurableModules,
            ModuleShortcuts.CreateDefaults().Keys);

        AssertDefaults(ModuleShortcuts.CreateDefaults());

        var pic = ModuleShortcuts.ToPayload(ModuleShortcuts.CreateDefaults()[ModuleKind.Pic]);
        Assert.Equal(new[] { "redo", "save", "saveAs", "undo" }, pic.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("Ctrl+Shift+S", pic["saveAs"]);
        var mail = ModuleShortcuts.ToPayload(ModuleShortcuts.CreateDefaults()[ModuleKind.Mail]);
        Assert.Equal(new[] { "redo", "save", "undo" }, mail.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.False(mail.ContainsKey("saveAs"));
    }

    [Fact]
    public void KeyMatchingRequiresAnExactModifierGesture()
    {
        var defaults = ModuleShortcuts.CreateDefaults()[ModuleKind.Pic];
        Assert.True(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.Undo, Keys.Control | Keys.Z));
        Assert.True(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.Redo, Keys.Control | Keys.Y));
        Assert.True(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.Save, Keys.Control | Keys.S));
        Assert.True(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.SaveAs, Keys.Control | Keys.Shift | Keys.S));
        Assert.False(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.SaveAs, Keys.Control | Keys.S));
        Assert.False(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.Save, Keys.Control | Keys.Shift | Keys.S));
        Assert.False(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.Undo, Keys.Z));
        Assert.False(ModuleShortcuts.Matches(defaults, ModuleShortcutAction.Undo, Keys.Control | Keys.Alt | Keys.Z));

        Assert.True(ModuleShortcuts.TryGetGesture(Keys.Control | Keys.U, out var gesture));
        Assert.Equal("Ctrl+U", gesture.Format());
        Assert.False(ModuleShortcuts.TryGetGesture(Keys.U, out _));
        Assert.False(ModuleShortcuts.TryGetGesture(Keys.Shift | Keys.U, out _));
        Assert.False(ModuleShortcuts.TryGetGesture(Keys.ControlKey, out _));
    }

    [Fact]
    public void NormalizeRepairsInvalidAndDuplicateGestures()
    {
        var saved = new Dictionary<ModuleShortcutAction, HotkeyGesture>
        {
            [ModuleShortcutAction.Undo] = Parse("Ctrl+U"),
            [ModuleShortcutAction.Redo] = Parse("Ctrl+U"),
            [ModuleShortcutAction.Save] = new HotkeyGesture(HotkeyGesture.ModShift, 0x41),
            [ModuleShortcutAction.SaveAs] = Parse("Ctrl+Alt+W"),
        };

        var normalized = ModuleShortcuts.Normalize(ModuleKind.Pic, saved);

        Assert.Equal("Ctrl+U", normalized[ModuleShortcutAction.Undo].Format());
        Assert.Equal("Ctrl+Y", normalized[ModuleShortcutAction.Redo].Format());
        Assert.Equal("Ctrl+S", normalized[ModuleShortcutAction.Save].Format());
        Assert.Equal("Ctrl+Alt+W", normalized[ModuleShortcutAction.SaveAs].Format());
        Assert.Equal(4, normalized.Values.Distinct().Count());

        // Both actions hold the default for another action: the second falls back to a free default.
        var shifted = new Dictionary<ModuleShortcutAction, HotkeyGesture>
        {
            [ModuleShortcutAction.Undo] = Parse("Ctrl+Y"),
            [ModuleShortcutAction.Redo] = Parse("Ctrl+Y"),
        };
        var repaired = ModuleShortcuts.Normalize(ModuleKind.TwoD, shifted);
        Assert.Equal("Ctrl+Y", repaired[ModuleShortcutAction.Undo].Format());
        Assert.Equal("Ctrl+Z", repaired[ModuleShortcutAction.Redo].Format());
        Assert.Equal("Ctrl+S", repaired[ModuleShortcutAction.Save].Format());
        Assert.Equal("Ctrl+Shift+S", repaired[ModuleShortcutAction.SaveAs].Format());
        Assert.Equal(4, repaired.Values.Distinct().Count());

        // Invalid keys without Ctrl, Alt or Win are rejected.
        Assert.False(new HotkeyGesture(HotkeyGesture.ModShift, 0x41).IsValid);
        Assert.False(new HotkeyGesture(HotkeyGesture.ModControl, 0x11).IsValid);
        Assert.False(new HotkeyGesture(HotkeyGesture.ModControl, 0xE0).IsValid);
        Assert.True(new HotkeyGesture(HotkeyGesture.ModWin, 0x41).IsValid);
    }

    [Fact]
    public void ParsePayloadFallsBackPerFieldAndModule()
    {
        var payload = new JsonObject
        {
            ["pic"] = new JsonObject
            {
                ["undo"] = "ctrl+u",
                ["redo"] = "Control+Shift+Z",
                ["saveAs"] = "not-a-key",
                ["bogus"] = "Ctrl+B",
            },
            ["mail"] = new JsonObject
            {
                ["save"] = "Ctrl+Alt+S",
                ["saveAs"] = "Ctrl+Alt+P",
            },
            ["erp"] = "damaged",
        };

        var parsed = ModuleShortcuts.ParsePayload(payload);

        Assert.Equal("Ctrl+U", Format(parsed, ModuleKind.Pic, ModuleShortcutAction.Undo));
        Assert.Equal("Ctrl+Shift+Z", Format(parsed, ModuleKind.Pic, ModuleShortcutAction.Redo));
        Assert.Equal("Ctrl+S", Format(parsed, ModuleKind.Pic, ModuleShortcutAction.Save));
        Assert.Equal("Ctrl+Shift+S", Format(parsed, ModuleKind.Pic, ModuleShortcutAction.SaveAs));
        Assert.Equal("Ctrl+Alt+S", Format(parsed, ModuleKind.Mail, ModuleShortcutAction.Save));
        Assert.Equal(
            new[] { ModuleShortcutAction.Undo, ModuleShortcutAction.Redo, ModuleShortcutAction.Save },
            parsed[ModuleKind.Mail].Keys);
        AssertDefaults(new Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>
        {
            [ModuleKind.TwoD] = parsed[ModuleKind.TwoD],
            [ModuleKind.ThreeD] = parsed[ModuleKind.ThreeD],
            [ModuleKind.Pdf] = parsed[ModuleKind.Pdf],
            [ModuleKind.Pic] = ModuleShortcuts.CreateDefaults()[ModuleKind.Pic],
            [ModuleKind.Mail] = ModuleShortcuts.CreateDefaults()[ModuleKind.Mail],
            [ModuleKind.Erp] = parsed[ModuleKind.Erp],
        });

        var empty = ModuleShortcuts.ParsePayload(new JsonObject());
        Assert.Equal("Ctrl+Z", Format(empty, ModuleKind.Pic, ModuleShortcutAction.Undo));
        Assert.Equal("Ctrl+Shift+S", Format(empty, ModuleKind.Pdf, ModuleShortcutAction.SaveAs));
    }

    [Fact]
    public void AppStorePersistsNormalizedShortcutsAndRecoversFromDamage()
    {
        using var scope = new DataDirScope();
        AssertDefaults(AppStore.LoadModuleShortcuts());

        var custom = ModuleShortcuts.CreateDefaults();
        custom[ModuleKind.TwoD][ModuleShortcutAction.SaveAs] = Parse("Ctrl+Alt+Shift+S");
        custom[ModuleKind.Pic][ModuleShortcutAction.Undo] = Parse("Ctrl+U");
        custom[ModuleKind.Pic][ModuleShortcutAction.Redo] = Parse("Ctrl+Shift+Y");
        custom[ModuleKind.Mail][ModuleShortcutAction.Save] = Parse("Ctrl+Alt+S");
        custom[ModuleKind.Erp][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+U");
        Assert.True(AppStore.SaveModuleShortcuts(custom));

        var savedPath = Path.Combine(scope.Dir, "shortcuts.json");
        var saved = JsonNode.Parse(File.ReadAllText(savedPath))!.AsObject();
        Assert.Equal("Ctrl+Alt+Shift+S", (string?)saved["2d"]!["saveAs"]);
        Assert.Equal("Ctrl+U", (string?)saved["pic"]!["undo"]);
        Assert.Equal("Ctrl+Shift+Y", (string?)saved["pic"]!["redo"]);
        Assert.Equal("Ctrl+Alt+S", (string?)saved["mail"]!["save"]);
        Assert.Equal("Ctrl+Alt+U", (string?)saved["erp"]!["undo"]);
        Assert.Null(saved["mail"]!["saveAs"]);
        Assert.Null(saved["erp"]!["saveAs"]);
        Assert.NotNull(saved["3d"]);
        Assert.NotNull(saved["pdf"]);

        var loaded = AppStore.LoadModuleShortcuts();
        Assert.Equal("Ctrl+Alt+Shift+S", Format(loaded, ModuleKind.TwoD, ModuleShortcutAction.SaveAs));
        Assert.Equal("Ctrl+U", Format(loaded, ModuleKind.Pic, ModuleShortcutAction.Undo));
        Assert.Equal("Ctrl+Shift+Y", Format(loaded, ModuleKind.Pic, ModuleShortcutAction.Redo));
        Assert.Equal("Ctrl+Alt+S", Format(loaded, ModuleKind.Mail, ModuleShortcutAction.Save));
        Assert.Equal("Ctrl+Alt+U", Format(loaded, ModuleKind.Erp, ModuleShortcutAction.Undo));
        Assert.Equal("Ctrl+S", Format(loaded, ModuleKind.ThreeD, ModuleShortcutAction.Save));
        Assert.Equal("Ctrl+Z", Format(loaded, ModuleKind.Pdf, ModuleShortcutAction.Undo));

        // Saving invalid or colliding values stores the repaired defaults.
        var damaged = ModuleShortcuts.CreateDefaults();
        damaged[ModuleKind.Pic][ModuleShortcutAction.Redo] = Parse("Ctrl+Z");
        damaged[ModuleKind.Pic][ModuleShortcutAction.Save] = default;
        Assert.True(AppStore.SaveModuleShortcuts(damaged));
        var repaired = AppStore.LoadModuleShortcuts()[ModuleKind.Pic];
        Assert.Equal("Ctrl+Z", repaired[ModuleShortcutAction.Undo].Format());
        Assert.Equal("Ctrl+Y", repaired[ModuleShortcutAction.Redo].Format());
        Assert.Equal("Ctrl+S", repaired[ModuleShortcutAction.Save].Format());
        Assert.Equal("Ctrl+Shift+S", repaired[ModuleShortcutAction.SaveAs].Format());

        // A damaged file falls back to defaults; partial files keep their valid entries.
        File.WriteAllText(savedPath, "{ broken");
        AssertDefaults(AppStore.LoadModuleShortcuts());

        File.WriteAllText(savedPath, """{"pic":{"undo":"Ctrl+U"}}""");
        var partial = AppStore.LoadModuleShortcuts();
        Assert.Equal("Ctrl+U", Format(partial, ModuleKind.Pic, ModuleShortcutAction.Undo));
        Assert.Equal("Ctrl+Y", Format(partial, ModuleKind.Pic, ModuleShortcutAction.Redo));
        Assert.Equal("Ctrl+Shift+S", Format(partial, ModuleKind.Pic, ModuleShortcutAction.SaveAs));
        Assert.Equal("Ctrl+Z", Format(partial, ModuleKind.Mail, ModuleShortcutAction.Undo));
    }

    [Fact]
    public void RoamCarriesShortcutsToAndFromTheCloud()
    {
        using var scope = new DataDirScope();
        var custom = ModuleShortcuts.CreateDefaults();
        custom[ModuleKind.TwoD][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+Z");
        custom[ModuleKind.TwoD][ModuleShortcutAction.Save] = Parse("Ctrl+Alt+S");
        custom[ModuleKind.Pic][ModuleShortcutAction.Redo] = Parse("Ctrl+Shift+Y");
        custom[ModuleKind.Mail][ModuleShortcutAction.Save] = Parse("Ctrl+Alt+S");
        custom[ModuleKind.Erp][ModuleShortcutAction.Undo] = Parse("Ctrl+Alt+U");
        Assert.True(AppStore.SaveModuleShortcuts(custom));

        var payload = RoamPayload.Build();
        var shortcuts = payload["shortcuts"]!.AsObject();
        Assert.Equal("Ctrl+Alt+Z", (string?)shortcuts["2d"]!["undo"]);
        Assert.Equal("Ctrl+Alt+S", (string?)shortcuts["2d"]!["save"]);
        Assert.Equal("Ctrl+Shift+Y", (string?)shortcuts["pic"]!["redo"]);
        Assert.Equal("Ctrl+Alt+S", (string?)shortcuts["mail"]!["save"]);
        Assert.Equal("Ctrl+Alt+U", (string?)shortcuts["erp"]!["undo"]);
        Assert.Null(shortcuts["mail"]!["saveAs"]);
        Assert.Null(shortcuts["erp"]!["saveAs"]);
        Assert.NotNull(shortcuts["3d"]);
        Assert.NotNull(shortcuts["pdf"]);

        var hash = RoamPayload.Hash(payload);
        Assert.Equal(hash, RoamPayload.Hash(RoamPayload.Build()));

        using (new DataDirScope())
        {
            AssertDefaults(AppStore.LoadModuleShortcuts());

            var result = RoamPayload.Apply(payload);
            Assert.True(result.ModuleShortcuts);
            Assert.True(result.Any);
            Assert.False(result.Failed);

            var restored = AppStore.LoadModuleShortcuts();
            Assert.Equal("Ctrl+Alt+Z", Format(restored, ModuleKind.TwoD, ModuleShortcutAction.Undo));
            Assert.Equal("Ctrl+Alt+S", Format(restored, ModuleKind.TwoD, ModuleShortcutAction.Save));
            Assert.Equal("Ctrl+Shift+Y", Format(restored, ModuleKind.Pic, ModuleShortcutAction.Redo));
            Assert.Equal("Ctrl+Alt+S", Format(restored, ModuleKind.Mail, ModuleShortcutAction.Save));
            Assert.Equal("Ctrl+Alt+U", Format(restored, ModuleKind.Erp, ModuleShortcutAction.Undo));
            Assert.Equal("Ctrl+Y", Format(restored, ModuleKind.Erp, ModuleShortcutAction.Redo));
            Assert.Equal(hash, RoamPayload.Hash(RoamPayload.Build()));
        }

        // Payloads without shortcuts leave the local settings alone.
        AppStore.SaveModuleShortcuts(custom);
        var untouched = RoamPayload.Apply(new JsonObject { ["schema"] = 1 });
        Assert.False(untouched.ModuleShortcuts);
        Assert.False(untouched.Any);
        Assert.Equal("Ctrl+Alt+Z", Format(AppStore.LoadModuleShortcuts(), ModuleKind.TwoD, ModuleShortcutAction.Undo));

        // A damaged shortcut group is normalized while the rest of the profile still applies.
        var malformed = new JsonObject
        {
            ["schema"] = 1,
            ["shortcuts"] = new JsonObject
            {
                ["pic"] = new JsonObject
                {
                    ["undo"] = "bogus",
                    ["redo"] = "Ctrl+Z",
                },
            },
        };
        var repaired = RoamPayload.Apply(malformed);
        Assert.True(repaired.ModuleShortcuts);
        Assert.False(repaired.Failed);
        var normalized = AppStore.LoadModuleShortcuts()[ModuleKind.Pic];
        Assert.Equal("Ctrl+Z", normalized[ModuleShortcutAction.Undo].Format());
        Assert.Equal("Ctrl+Y", normalized[ModuleShortcutAction.Redo].Format());
        Assert.Equal("Ctrl+S", normalized[ModuleShortcutAction.Save].Format());
        Assert.Equal("Ctrl+Shift+S", normalized[ModuleShortcutAction.SaveAs].Format());
    }
}
