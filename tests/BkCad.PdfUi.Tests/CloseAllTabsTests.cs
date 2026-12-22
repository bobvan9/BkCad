using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.App.Paint;
using BkCad.Core;
using BkCad.Editor;
using SkiaSharp;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class CloseAllTabsTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void CloseAllTabsClosesDrawingsPdfAndPictureWindows()
    {
        RunMainForm(form =>
        {
            var docs = Docs(form);
            form.NewDoc();
            form.NewDoc();
            Assert.Equal(3, docs.Count);

            form.SetPaintMode(true);
            var paint = Paint(form);
            paint.NewBlank(16, 16, SKColors.White);
            paint.NewBlank(16, 16, SKColors.Red);
            Assert.Equal(2, PaintWindows(paint).Count);

            var pdfs = Pdfs(form);
            var pdfsType = pdfs.GetType();
            var newPdfWindow = pdfsType.GetMethod("NewWindow", BindingFlags.Instance | BindingFlags.Public)!;
            newPdfWindow.Invoke(pdfs, null);
            newPdfWindow.Invoke(pdfs, null);
            Assert.Equal(3, PdfWindows(pdfs).Count);

            var task = form.CloseAllTabsAsync();
            var end = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted && DateTime.UtcNow < end)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            Assert.True(task.IsCompleted, "CloseAllTabsAsync did not finish");
            Assert.True(task.GetAwaiter().GetResult());

            Assert.Empty(docs);
            Assert.False(paint.HasDocument);
            Assert.Single(PaintWindows(paint));
            Assert.Single(PdfWindows(pdfs));
            var activePdf = pdfsType.GetProperty("Active")!.GetValue(pdfs)!;
            Assert.True((bool)activePdf.GetType().GetProperty("IsBlank")!.GetValue(activePdf)!);
        });
    }

    [Fact]
    public void TabBarCloseAllButtonsCloseOnlyTheirModule()
    {
        RunMainForm(form =>
        {
            var docs = Docs(form);
            form.NewDoc();
            form.NewDoc();
            Assert.Equal(3, docs.Count);

            form.SetPaintMode(true);
            var paint = Paint(form);
            paint.NewBlank(16, 16, SKColors.White);
            paint.NewBlank(16, 16, SKColors.Red);

            var pdfs = Pdfs(form);
            var pdfsType = pdfs.GetType();
            var newPdfWindow = pdfsType.GetMethod("NewWindow", BindingFlags.Instance | BindingFlags.Public)!;
            newPdfWindow.Invoke(pdfs, null);
            newPdfWindow.Invoke(pdfs, null);

            var docBar = (DocBarControl)typeof(MainForm).GetField("_docBar", AnyInstance)!.GetValue(form)!;
            var paintTabs = (WindowTabBar)typeof(PaintWorkspace).GetField("_tabs", AnyInstance)!.GetValue(paint)!;
            var pdfTabs = (WindowTabBar)pdfsType.GetField("_tabs", AnyInstance)!.GetValue(pdfs)!;
            docBar.SetBounds(0, 0, 1200, 32);
            paintTabs.SetBounds(0, 0, 1200, 30);
            pdfTabs.SetBounds(0, 0, 1200, 30);

            ClickTabBarCloseAll(docBar);
            Pump();
            Assert.Empty(docs);
            Assert.Equal(2, PaintWindows(paint).Count);
            Assert.Equal(3, PdfWindows(pdfs).Count);

            ClickTabBarCloseAll(paintTabs);
            Pump();
            Assert.False(paint.HasDocument);
            Assert.Single(PaintWindows(paint));
            Assert.Equal(3, PdfWindows(pdfs).Count);

            ClickTabBarCloseAll(pdfTabs);
            Pump();
            Assert.Single(PdfWindows(pdfs));
            var activePdf = pdfsType.GetProperty("Active")!.GetValue(pdfs)!;
            Assert.True((bool)activePdf.GetType().GetProperty("IsBlank")!.GetValue(activePdf)!);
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
            }, TimeSpan.FromSeconds(60));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static ICollection Docs(MainForm form) =>
        (ICollection)typeof(MainForm).GetField("_docs", AnyInstance)!.GetValue(form)!;

    private static PaintWorkspace Paint(MainForm form) =>
        (PaintWorkspace)typeof(MainForm).GetField("_paint", AnyInstance)!.GetValue(form)!;

    private static ICollection PaintWindows(PaintWorkspace paint) =>
        (ICollection)typeof(PaintWorkspace).GetField("_windows", AnyInstance)!.GetValue(paint)!;

    private static object Pdfs(MainForm form) =>
        typeof(MainForm).GetField("_pdfs", AnyInstance)!.GetValue(form)!;

    private static ICollection PdfWindows(object pdfs) =>
        (ICollection)pdfs.GetType().GetField("_windows", AnyInstance)!.GetValue(pdfs)!;

    private static void ClickTabBarCloseAll(Control bar)
    {
        var p = new Point(Math.Max(1, bar.Width - 20), Math.Max(1, bar.Height / 2));
        var method = bar.GetType().GetMethod("OnMouseUp", AnyInstance, null, new[] { typeof(MouseEventArgs) }, null)!;
        method.Invoke(bar, new object[] { new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0) });
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }
}
