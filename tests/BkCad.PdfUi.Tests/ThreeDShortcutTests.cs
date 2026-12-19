using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.ThreeD;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class ThreeDShortcutTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void ShortcutsDialogListsOnlyBindingsTheDesktopInputHandles()
    {
        UiHost.Run(() =>
        {
            var previousLang = Loc.Current;
            try
            {
                Loc.Set(Lang.En);
                var commands = new ThreeDCommandRegistry();
                commands.Register(new ThreeDCommand { Id = "redo", Label = "Redo", Shortcut = "Ctrl+Y" });
                commands.Register(new ThreeDCommand { Id = "redo2", Label = "Redo", Shortcut = "Ctrl+Shift+Z", Hidden = true });
                commands.Register(new ThreeDCommand { Id = "shortcuts", Label = "Keyboard Shortcuts", Shortcut = "Shift+?" });
                commands.Register(new ThreeDCommand { Id = "shortcutsF1", Label = "Keyboard Shortcuts", Shortcut = "F1", Hidden = true });

                Assert.Equal("redo", commands.Match(Keys.Control | Keys.Y)?.Id);
                Assert.Equal("redo2", commands.Match(Keys.Control | Keys.Shift | Keys.Z)?.Id);
                Assert.Equal("shortcuts", commands.Match(Keys.Shift | Keys.OemQuestion)?.Id);
                Assert.Equal("shortcutsF1", commands.Match(Keys.F1)?.Id);

                using var dialog = new ThreeDShortcutsDialog(commands);
                var rows = Rows(dialog);
                var sections = rows.Where(r => r.Section).Select(r => r.Text).ToList();
                Assert.Contains("Mouse", sections);
                Assert.DoesNotContain("Mouse and touch", sections);

                var text = string.Join("\n", rows.Where(r => !r.Section).Select(r => r.Text + " | " + r.Keys));
                Assert.DoesNotContain("touch", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("pinch", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("finger", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("long press", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("F6", text, StringComparison.OrdinalIgnoreCase);

                Assert.Contains(rows, r => !r.Section && r.Text == "Rotate view"
                    && r.Keys == "Middle drag, right drag or left drag on the model");
                Assert.Contains(rows, r => !r.Section && r.Text == "Pan"
                    && r.Keys == "Ctrl + middle drag, Shift + right drag");
                Assert.Contains(rows, r => !r.Section && r.Text == "Zoom at cursor"
                    && r.Keys == "Wheel, Shift + middle drag");
                Assert.Contains(rows, r => !r.Section && r.Text == "Context menu" && r.Keys == "Right click");
                Assert.Contains(rows, r => !r.Section && r.Text == "Redo" && r.Keys == "Ctrl+Y, Ctrl+Shift+Z");
                Assert.Contains(rows, r => !r.Section && r.Text == "Keyboard Shortcuts" && r.Keys == "Shift+?, F1");
                Assert.Contains(rows, r => !r.Section && r.Text == "Close the panel" && r.Keys == "Enter");

                Loc.Set(Lang.Zh);
                foreach (var key in new[]
                         {
                             "Mouse", "Mouse wheel", "Middle drag", "Wheel, Shift + middle drag", "Right click",
                         })
                {
                    Assert.NotEqual(key, Loc.T(key));
                }
            }
            finally
            {
                Loc.Set(previousLang);
            }
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void MiddleButtonDragOrbitsTheView()
    {
        UiHost.Run(() =>
        {
            var session = new ThreeDSession();
            using var viewport = new ThreeDViewport(session);
            viewport.Size = new Size(800, 600);
            viewport.Hide();
            viewport.Show();
            var camera = viewport.Camera;
            var before = camera.Rot;

            SendMouse(viewport, "OnMouseDown", MouseButtons.Middle, 200, 200);
            SendMouse(viewport, "OnMouseMove", MouseButtons.Middle, 260, 220);
            SendMouse(viewport, "OnMouseUp", MouseButtons.Middle, 260, 220);

            Assert.NotEqual(before, camera.Rot);
        }, TimeSpan.FromSeconds(30));
    }

    private static List<(bool Section, string Text, string Keys)> Rows(ThreeDShortcutsDialog dialog)
    {
        var raw = (System.Collections.IEnumerable)typeof(ThreeDShortcutsDialog)
            .GetField("_lines", AnyInstance)!.GetValue(dialog)!;
        var rows = new List<(bool Section, string Text, string Keys)>();
        foreach (var line in raw)
        {
            var t = line!.GetType();
            rows.Add((
                (bool)t.GetField("Section")!.GetValue(line)!,
                (string)t.GetField("Text")!.GetValue(line)!,
                (string)t.GetField("Keys")!.GetValue(line)!));
        }
        return rows;
    }

    private static void SendMouse(ThreeDViewport viewport, string method, MouseButtons button, int x, int y)
    {
        var m = typeof(ThreeDViewport).GetMethod(method, AnyInstance, null,
            new[] { typeof(MouseEventArgs) }, null)!;
        m.Invoke(viewport, new object[] { new MouseEventArgs(button, 1, x, y, 0) });
    }
}
