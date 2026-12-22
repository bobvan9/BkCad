using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using BkCad.App;
using BkCad.App.ThreeD;
using BkCad.Core;
using BkCad.Editor;
using BkCad.ThreeD.Kernel;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class ThreeDCloseReleaseTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void ClosingTheLastPartReleasesItUnlocksItsFolderAndDropsItsCachedShape()
    {
        RunMainForm(form =>
        {
            var work = NewWorkDir();
            var prevCwd = Environment.CurrentDirectory;
            ThreeDWorkspace? ws = null;
            try
            {
                ws = EnableThreeD(form);
                var step = BoxStep("CloseLast" + Guid.NewGuid().ToString("N"));
                var folder = Path.Combine(work, "last");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "box.step");
                File.WriteAllText(path, step, new UTF8Encoding(false));
                var key = StepKey(step);
                var win = OpenAndWait(ws, path, 1);
                var session = SessionOf(win);
                Assert.NotEmpty(session.Faces);
                Assert.NotNull(session.Mesh);
                Assert.True(StepCacheContains(key), "the opened STEP shape should be in the read cache");

                Environment.CurrentDirectory = folder;
                ClosePart(ws);

                AssertReleased(win, session);
                Assert.Single(Windows(ws));
                Assert.NotSame(win, Active(ws));
                WaitUntil(() => !StepCacheContains(key), "closing the part should drop its cached kernel shape", 5);
                Assert.NotEqual(Path.GetFullPath(folder), Path.GetFullPath(Environment.CurrentDirectory));
                Assert.False(IsSameOrUnder(Environment.CurrentDirectory, folder));
                var moved = folder + "-moved";
                Directory.Move(folder, moved);
                Assert.True(Directory.Exists(moved));
            }
            finally
            {
                try { ws?.CloseAllWindows(); } catch { }
                Environment.CurrentDirectory = prevCwd;
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
    }

    [Fact]
    public void ClosingActiveAndBackgroundPartsReleasesEachWindow()
    {
        RunMainForm(form =>
        {
            var work = NewWorkDir();
            var prevCwd = Environment.CurrentDirectory;
            ThreeDWorkspace? ws = null;
            try
            {
                ws = EnableThreeD(form);
                var stepA = BoxStep("CloseA" + Guid.NewGuid().ToString("N"));
                var stepB = BoxStep("CloseB" + Guid.NewGuid().ToString("N"));
                var stepC = BoxStep("CloseC" + Guid.NewGuid().ToString("N"));
                var folderA = Path.Combine(work, "a");
                var folderB = Path.Combine(work, "b");
                var folderC = Path.Combine(work, "c");
                foreach (var dir in new[] { folderA, folderB, folderC }) Directory.CreateDirectory(dir);
                var pathA = Path.Combine(folderA, "a.step");
                var pathB = Path.Combine(folderB, "b.step");
                var pathC = Path.Combine(folderC, "c.step");
                File.WriteAllText(pathA, stepA, new UTF8Encoding(false));
                File.WriteAllText(pathB, stepB, new UTF8Encoding(false));
                File.WriteAllText(pathC, stepC, new UTF8Encoding(false));
                var keyA = StepKey(stepA);
                var keyB = StepKey(stepB);
                var keyC = StepKey(stepC);

                var winA = OpenAndWait(ws, pathA, 1);
                var sessionA = SessionOf(winA);
                var winB = OpenAndWait(ws, pathB, 2);
                var sessionB = SessionOf(winB);
                Assert.Equal(2, Windows(ws).Count);
                Assert.Same(winB, Active(ws));

                Environment.CurrentDirectory = folderB;
                ClosePart(ws);
                AssertReleased(winB, sessionB);
                Assert.Single(Windows(ws));
                Assert.Same(winA, Active(ws));
                Assert.False(Flag(winA, "Released"));
                Assert.NotEmpty(sessionA.Faces);
                WaitUntil(() => !StepCacheContains(keyB), "closing the background part should drop its cached kernel shape", 5);
                Assert.True(StepCacheContains(keyA));
                Assert.False(IsSameOrUnder(Environment.CurrentDirectory, folderB));
                Directory.Move(folderB, folderB + "-moved");

                var winC = OpenAndWait(ws, pathC, 2);
                var sessionC = SessionOf(winC);
                Assert.Same(winC, Active(ws));
                CloseWindow(ws, winA);
                AssertReleased(winA, sessionA);
                Assert.Same(winC, Active(ws));
                Assert.NotEmpty(sessionC.Faces);
                Assert.False(Flag(winC, "Released"));
                WaitUntil(() => !StepCacheContains(keyA), "closing the inactive part should drop its cached kernel shape", 5);
                Assert.True(StepCacheContains(keyC));
                Directory.Move(folderA, folderA + "-moved");

                Environment.CurrentDirectory = folderC;
                ClosePart(ws);
                AssertReleased(winC, sessionC);
                Assert.Single(Windows(ws));
                Assert.NotSame(winC, Active(ws));
                WaitUntil(() => !StepCacheContains(keyC), "closing the last part should drop its cached kernel shape", 5);
                Assert.False(IsSameOrUnder(Environment.CurrentDirectory, folderC));
                Directory.Move(folderC, folderC + "-moved");
            }
            finally
            {
                try { ws?.CloseAllWindows(); } catch { }
                Environment.CurrentDirectory = prevCwd;
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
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
            }, TimeSpan.FromSeconds(90));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string NewWorkDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "BkCad.CloseRelease", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string BoxStep(string name) =>
        Encoding.UTF8.GetString(Occ.WriteStepShape(
            new BRepPrimAPI_MakeBox(new gp_Pnt(0, 0, 0), 10, 10, 10).Shape(), name));

    private static ThreeDWorkspace EnableThreeD(MainForm form)
    {
        form.SetThreeDMode(true);
        var ws = (ThreeDWorkspace)typeof(MainForm).GetField("_threeD", AnyInstance)!.GetValue(form)!;
        WaitUntil(() => ws.Ready && Windows(ws).Count == 1, "3D workspace did not start", 15);
        return ws;
    }

    private static object OpenAndWait(ThreeDWorkspace ws, string path, int expectedWindows)
    {
        var task = ws.OpenFileAsync(path);
        WaitUntil(() => task.IsCompleted, "opening the part did not finish", 20);
        task.GetAwaiter().GetResult();
        WaitUntil(() => Windows(ws).Count == expectedWindows, "the part window did not open", 10);
        var win = Active(ws);
        var session = SessionOf(win);
        WaitUntil(() => session.Faces.Count > 0 && session.Mesh != null && !Flag(win, "Stale") && !Busy(ws),
            "the part did not finish building", 30);
        return win;
    }

    private static void ClosePart(ThreeDWorkspace ws) =>
        typeof(ThreeDWorkspace).GetMethod("ClosePart", AnyInstance)!.Invoke(ws, null);

    private static void CloseWindow(ThreeDWorkspace ws, object win) =>
        typeof(ThreeDWorkspace).GetMethod("CloseWindow", AnyInstance)!.Invoke(ws, new[] { win });

    private static IList Windows(ThreeDWorkspace ws) =>
        (IList)typeof(ThreeDWorkspace).GetField("_windows", AnyInstance)!.GetValue(ws)!;

    private static object Active(ThreeDWorkspace ws) =>
        typeof(ThreeDWorkspace).GetField("_active", AnyInstance)!.GetValue(ws)!;

    private static ThreeDSession SessionOf(object win) =>
        (ThreeDSession)win.GetType().GetField("Session", AnyInstance)!.GetValue(win)!;

    private static bool Flag(object win, string name) =>
        (bool)win.GetType().GetField(name, AnyInstance)!.GetValue(win)!;

    private static bool Busy(ThreeDWorkspace ws) =>
        (bool)typeof(ThreeDWorkspace).GetField("_rebuildBusy", AnyInstance)!.GetValue(ws)!;

    private static void AssertReleased(object win, ThreeDSession session)
    {
        Assert.True(Flag(win, "Released"));
        Assert.Empty(session.Faces);
        Assert.Empty(session.Edges);
        Assert.Null(session.Mesh);
        Assert.Null(session.Bbox);
        Assert.Null(session.Assembly);
        Assert.Empty(session.Store.Doc.Features);
        Assert.Empty(session.Store.Doc.Blobs);
        Assert.Null(session.Builder.Current.Body);
        Assert.Empty(session.Builder.Current.Faces);
    }

    private static string StepKey(string step)
    {
        var method = typeof(ModelBuilder).GetMethod("StepCacheKey", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (string)method.Invoke(null, new object?[] { step, null })!;
    }

    private static bool StepCacheContains(string key)
    {
        var cache = (IDictionary)typeof(ModelBuilder).GetField("StepCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        return cache.Contains(key);
    }

    private static bool IsSameOrUnder(string path, string root)
    {
        var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(p, r, StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void WaitUntil(Func<bool> condition, string message, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow >= end) throw new TimeoutException(message);
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }
}
