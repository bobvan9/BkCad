using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Remote;
using BkCad.App.Roam;
using BkCad.Core;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class ModuleWorkspaceRestoreTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void DetachedWindowOpensErpWorkspace() => AssertDetachedWindowOpens(ModuleKind.Erp);

    [Fact]
    public void DetachedWindowOpensMailWorkspace() => AssertDetachedWindowOpens(ModuleKind.Mail);

    private static void AssertDetachedWindowOpens(ModuleKind kind)
    {
        var disabledField = typeof(AppModules).GetField("_disabled", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousDisabled = ((IEnumerable<AppModule>)disabledField.GetValue(null)!).Select(AppModules.Key).ToArray();
        var previousSession = RoamService.Shared.HostSession();
        AppModules.SetKeys(Array.Empty<string>());
        RoamService.Shared.ClearSessionForTests();
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            UiHost.Run(() =>
            {
                Exception? error = null;
                using var form = new MainForm(detached: true, kind)
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1280, 800),
                };
                form.Shown += (_, _) =>
                {
                    try
                    {
                        Assert.Equal(kind, form.ActiveModule);
                        var expected = Part(form, kind == ModuleKind.Erp ? "_erp" : "_mail");
                        Assert.True(expected.Visible);
                        Assert.False(Part(form, "_paint").Visible);
                        Assert.Equal(kind == ModuleKind.Erp ? "ERP - BkCad" : $"{MailTitle(form)} - MAIL", form.Text);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        try { if (!form.IsDisposed) form.Close(); } catch { }
                    }
                };
                Application.Run(form);
                if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            }, TimeSpan.FromSeconds(60));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            AppModules.SetKeys(previousDisabled);
            if (previousSession is { } s)
                RoamService.Shared.SetSessionForTests(s.Username, s.AccessToken, s.Remember, s.ProfileJson);
            else
                RoamService.Shared.ClearSessionForTests();
        }
    }

    private static string MailTitle(MainForm form)
    {
        var mail = typeof(MainForm).GetField("_mail", AnyInstance)!.GetValue(form)!;
        return (string)mail.GetType().GetProperty("Title")!.GetValue(mail)!;
    }

    [Fact]
    public void LeavingTheActiveModuleRestoresTheTwoDWorkspace()
    {
        var disabledField = typeof(AppModules).GetField("_disabled", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousDisabled = ((IEnumerable<AppModule>)disabledField.GetValue(null)!).Select(AppModules.Key).ToArray();
        var previousSession = RoamService.Shared.HostSession();
        AppModules.SetKeys(Array.Empty<string>());
        RemoteComponent.SetInstalledForTests(true);
        RoamService.Shared.ClearSessionForTests();
        try
        {
            RunMainForm(form =>
            {
                var title = Part(form, "_title");
                var ribbon = Part(form, "_ribbon");
                var docBar = Part(form, "_docBar");
                var status = Part(form, "_status");
                var workspace = Part(form, "_workspace");
                var remote = Part(form, "_remote");

                form.EnterWorkspace(ModuleKind.Remote);
                Pump();
                Assert.Equal(ModuleKind.Remote, form.ActiveModule);
                Assert.True(remote.Visible);
                Assert.True(title.Visible);
                Assert.False(ribbon.Visible);
                Assert.False(docBar.Visible);
                Assert.False(status.Visible);
                Assert.False(workspace.Visible);
                Assert.Equal("REMOTE - BkCad", form.Text);

                // The same fallback OpenModuleInNewWindow runs after a module is dragged out
                // while it is the workspace this window shows.
                form.EnterWorkspace(ModuleKind.TwoD);
                Pump();
                Assert.Equal(ModuleKind.TwoD, form.ActiveModule);
                Assert.False(remote.Visible);
                Assert.True(title.Visible);
                Assert.True(ribbon.Visible);
                Assert.True(docBar.Visible);
                Assert.True(status.Visible);
                Assert.True(workspace.Visible);
                Assert.Equal("Drawing1 - BkCad", form.Text);
            });
        }
        finally
        {
            RemoteComponent.SetInstalledForTests(null);
            AppModules.SetKeys(previousDisabled);
            if (previousSession is { } s)
                RoamService.Shared.SetSessionForTests(s.Username, s.AccessToken, s.Remember, s.ProfileJson);
            else
                RoamService.Shared.ClearSessionForTests();
        }
    }

        private static void RunMainForm(Action<MainForm> scenario)
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            UiHost.Run(() =>
            {
                Exception? error = null;
                using var form = new MainForm(new Drawing(), "Drawing1")
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1280, 800),
                };
                form.Shown += (_, _) =>
                {
                    try
                    {
                        scenario(form);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        try { if (!form.IsDisposed) form.Close(); } catch { }
                    }
                };
                Application.Run(form);
                if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            }, TimeSpan.FromSeconds(60));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Control Part(MainForm form, string field) =>
        (Control)typeof(MainForm).GetField(field, AnyInstance)!.GetValue(form)!;

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }
}
