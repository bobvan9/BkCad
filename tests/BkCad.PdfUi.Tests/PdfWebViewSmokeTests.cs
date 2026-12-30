using System.Drawing;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BkCad.App;
using BkCad.App.Pdf;
using BkCad.Core;
using BkCad.Editor;
using Microsoft.Web.WebView2.Core;

namespace BkCad.PdfUi.Tests;

[Collection("MainForm")]
public sealed class PdfWebViewSmokeTests
{
    [Fact]
    public async Task OpensPdf_AddsChineseText_SavesAndRenamesThroughHostBridge()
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
        var workDir = Path.Combine(root, "files");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(workDir);
        var samplePath = WriteSamplePdf(workDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        try
        {
            await RunFormScenarioAsync(
                () => new MainForm(new Drawing(), "Drawing1")
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(20, 20),
                    Size = new Size(1280, 800),
                },
                (form, pdf, webView) => RunPdfScenarioAsync(form, pdf, webView, workDir, samplePath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Task RunFormScenarioAsync(
        Func<MainForm> createForm,
        Func<MainForm, Control, PdfWebView, Task> scenario)
    {
        return UiHost.RunAsync(async () =>
        {
            var form = createForm();
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            form.Shown += async (_, _) =>
            {
                var pdfs = typeof(MainForm)
                    .GetField("_pdfs", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(form)!;
                var pdf = (Control)pdfs.GetType()
                    .GetProperty("Active", BindingFlags.Instance | BindingFlags.Public)!
                    .GetValue(pdfs)!;
                var webView = (PdfWebView)pdf.GetType()
                    .GetField("_webView", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(pdf)!;
                try
                {
                    await scenario(form, pdf, webView);
                    tcs.TrySetResult(null);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    CloseWithoutPrompt(form, pdf);
                }
            };
            form.Show();
            await tcs.Task;
        }, TimeSpan.FromSeconds(180));
    }

    private static void CloseWithoutPrompt(MainForm form, Control pdf)
    {
        try
        {
            var dirty = pdf.GetType().GetField("<Dirty>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
            dirty?.SetValue(pdf, false);
        }
        catch
        {
            // Best effort: only exists so a failed assertion cannot be hidden by a modal prompt.
        }
        try
        {
            if (!form.IsDisposed) form.Close();
        }
        catch
        {
            try { form.Dispose(); } catch { }
        }
    }

    private static async Task RunPdfScenarioAsync(
        MainForm form,
        Control pdf,
        PdfWebView webView,
        string workDir,
        string samplePath)
    {
        form.SetLanguage(Lang.Zh);
        form.SetPdfMode(true);
        CoreWebView2? core = null;
        for (var i = 0; i < 80 && core == null; i++)
        {
            await Task.Delay(250);
            core = webView.CoreWebView2;
        }
        Assert.NotNull(core);
        var web = core!;
        Assert.True(pdf.Visible, "The active PDF workspace must be visible");

        var external = new List<string>();
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += (_, e) =>
        {
            var uri = e.Request.Uri;
            if (!uri.StartsWith("https://pdf.bkcad.local/", StringComparison.OrdinalIgnoreCase) &&
                !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                !uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            {
                lock (external) external.Add(uri);
            }
        };

        var ready = pdf.GetType().GetField("_ready", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (var i = 0; i < 80 && ready.GetValue(pdf) is not true; i++) await Task.Delay(250);
        Assert.True(ready.GetValue(pdf) is true, "PDF workspace did not become ready in time");

        var initialBody = await WaitForBodyAsync(web, "编辑 PDF");
        Assert.Contains("编辑 PDF", initialBody);
        var initialTitle = await EvalTextAsync(web, "document.title");
        Assert.Contains("PDF 编辑", initialTitle);
        Assert.True((await ReadFontNoticeAsync(web)).Hidden);

        pdf.GetType().GetMethod("OpenPath")!.Invoke(pdf, [samplePath]);
        for (var i = 0; i < 80 && !form.Text.Contains("sample.pdf"); i++) await Task.Delay(250);
        Assert.Contains("sample.pdf", form.Text);

        var openedBody = await WaitForBodyAsync(web, "第 1 页");
        Assert.Contains("Bridge Test", openedBody);
        Assert.Contains("第 1 页", openedBody);

        // A PDF opened from disk starts as the pure viewing page: no ribbon, sidebar or tool
        // options, only the pages, the page controls and the Edit button.
        var viewingProp = pdf.GetType().GetProperty("Viewing")!;
        for (var i = 0; i < 40 && viewingProp.GetValue(pdf) is not true; i++) await Task.Delay(100);
        Assert.True((bool)viewingProp.GetValue(pdf)!, "The host title bar did not enter viewing mode");

        var viewerRaw = await EvalTextAsync(web, """
            JSON.stringify((() => {
              const visible = (el) => {
                if (!el) return false;
                const b = el.getBoundingClientRect();
                return b.width > 0 && b.height > 0 && getComputedStyle(el).display !== 'none';
              };
              const editor = document.querySelector('.editor');
              const edit = document.querySelector('.viewer-edit');
              const rotateCcw = document.querySelector('.viewer-rotate-ccw');
              const rotateCw = document.querySelector('.viewer-rotate-cw');
              return {
                readOnly: !!editor && editor.classList.contains('read-mode'),
                headerVisible: visible(document.querySelector('.editor-header')),
                sidebarVisible: visible(document.querySelector('.page-sidebar')),
                contextVisible: visible(document.querySelector('.contextbar')),
                editVisible: visible(edit),
                editText: edit ? edit.innerText.trim() : '',
                rotateCcwVisible: visible(rotateCcw),
                rotateCwVisible: visible(rotateCw),
                pageControlsVisible: visible(document.querySelector('.page-controls')),
              };
            })())
            """);
        using (var viewerDoc = JsonDocument.Parse(viewerRaw))
        {
            var v = viewerDoc.RootElement;
            Assert.True(v.GetProperty("readOnly").GetBoolean(), viewerRaw);
            Assert.False(v.GetProperty("headerVisible").GetBoolean(), viewerRaw);
            Assert.False(v.GetProperty("sidebarVisible").GetBoolean(), viewerRaw);
            Assert.False(v.GetProperty("contextVisible").GetBoolean(), viewerRaw);
            Assert.True(v.GetProperty("editVisible").GetBoolean(), viewerRaw);
            Assert.Equal("编辑", v.GetProperty("editText").GetString());
            Assert.True(v.GetProperty("rotateCcwVisible").GetBoolean(), viewerRaw);
            Assert.True(v.GetProperty("rotateCwVisible").GetBoolean(), viewerRaw);
            Assert.True(v.GetProperty("pageControlsVisible").GetBoolean(), viewerRaw);
        }

        // The viewing page has its own right-click menu, and rotating turns the page, its
        // slot and the fitted view while leaving the file unchanged.
        var readerMenuRaw = await EvalTextAsync(web, """
            JSON.stringify((() => {
              const target = document.querySelector('.workspace .paper canvas')
                || document.querySelector('.workspace .paper')
                || document.querySelector('.workspace');
              const r = target.getBoundingClientRect();
              const event = new MouseEvent('contextmenu', {
                bubbles: true,
                cancelable: true,
                clientX: r.left + r.width / 2,
                clientY: r.top + r.height / 2,
                button: 2,
              });
              target.dispatchEvent(event);
              const menu = document.querySelector('.menu');
              const rect = menu ? menu.getBoundingClientRect() : null;
              return {
                prevented: event.defaultPrevented,
                visible: !!rect && rect.width > 0 && rect.height > 0
                  && getComputedStyle(menu).display !== 'none',
                items: menu
                  ? Array.from(menu.querySelectorAll('.menu-item')).map((item) => ({
                      label: item.querySelector('.menu-label')?.innerText.trim() ?? '',
                      disabled: item.disabled,
                    }))
                  : [],
              };
            })())
            """);
        using (var menuDoc = JsonDocument.Parse(readerMenuRaw))
        {
            var m = menuDoc.RootElement;
            Assert.True(m.GetProperty("prevented").GetBoolean(), readerMenuRaw);
            Assert.True(m.GetProperty("visible").GetBoolean(), readerMenuRaw);
            var items = m.GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(
                new[] { "另存为…", "打印…", "编辑", "顺时针旋转", "逆时针旋转" },
                items.Select(item => item.GetProperty("label").GetString()));
            Assert.All(items, item => Assert.False(item.GetProperty("disabled").GetBoolean(), readerMenuRaw));
        }

        var menuRotateClicked = await EvalTextAsync(web, """
            (() => {
              const item = Array.from(document.querySelectorAll('.menu .menu-item'))
                .find((b) => b.querySelector('.menu-label')?.innerText.trim() === '顺时针旋转');
              if (!item || item.disabled) return 'missing';
              item.click();
              return 'clicked';
            })()
            """);
        Assert.Equal("clicked", menuRotateClicked);

        async Task<bool> WaitForOrientationAsync(bool portrait)
        {
            var raw = "";
            for (var i = 0; i < 60; i++)
            {
                await Task.Delay(100);
                raw = await EvalTextAsync(web, """
                    JSON.stringify((() => {
                      const paper = document.querySelector('.paper');
                      if (!paper) return { width: 0, height: 0, slotWidth: 0, slotHeight: 0 };
                      const p = paper.getBoundingClientRect();
                      const slot = paper.closest('.page-slot');
                      const s = slot ? slot.getBoundingClientRect() : null;
                      return {
                        width: p.width,
                        height: p.height,
                        slotWidth: s ? s.width : 0,
                        slotHeight: s ? s.height : 0,
                      };
                    })())
                    """);
                using var doc = JsonDocument.Parse(raw);
                var r = doc.RootElement;
                var w = r.GetProperty("width").GetDouble();
                var h = r.GetProperty("height").GetDouble();
                var sw = r.GetProperty("slotWidth").GetDouble();
                var sh = r.GetProperty("slotHeight").GetDouble();
                if (portrait
                    ? h > w && w > 0 && sh > sw && sw > 0
                    : w > h && h > 0 && sw > sh && sh > 0)
                    return true;
            }
            return false;
        }

        Assert.True(await WaitForOrientationAsync(true), "Rotating from the reading right-click menu did not turn the page");
        Assert.Equal("clicked", await EvalTextAsync(web, """
            (() => {
              const btn = document.querySelector('.viewer-rotate-ccw');
              if (!btn || btn.disabled) return 'missing';
              btn.click();
              return 'clicked';
            })()
            """));
        Assert.True(await WaitForOrientationAsync(false), "The counterclockwise reading button did not turn the page back");
        Assert.Equal("clicked", await EvalTextAsync(web, """
            (() => {
              const btn = document.querySelector('.viewer-rotate-cw');
              if (!btn || btn.disabled) return 'missing';
              btn.click();
              return 'clicked';
            })()
            """));
        Assert.True(await WaitForOrientationAsync(true), "The clockwise reading button did not turn the page");

        // Helvetica is a standard 14 font every reader substitutes itself, so the notice skips it;
        // the non-standard unembedded face still brings the notice up.
        var notice = await ReadFontNoticeAsync(web);
        for (var i = 0; i < 40 && (notice.Hidden || !notice.Text.Contains("BkCadDemoSans", StringComparison.Ordinal)); i++)
        {
            await Task.Delay(150);
            notice = await ReadFontNoticeAsync(web);
        }
        Assert.False(notice.Hidden, "The unembedded-font notice did not appear");
        Assert.Contains("BkCadDemoSans", notice.Text);
        Assert.DoesNotContain("Helvetica", notice.Text);
        Assert.Contains("未嵌入的字体", notice.Text);
        var dismissed = await EvalTextAsync(web, """
            (() => {
              const bar = document.querySelector('.missing-fonts-bar');
              const btn = bar && bar.querySelector('button');
              if (!btn) return 'missing';
              btn.click();
              return bar.hidden ? 'closed' : 'still-open';
            })()
            """);
        Assert.Equal("closed", dismissed);

        // Choosing Edit brings the ribbon and tools back, and the host title bar with them.
        var editClicked = await EvalTextAsync(web, """
            (() => {
              const btn = document.querySelector('.viewer-edit');
              if (!btn) return 'missing';
              btn.click();
              return 'clicked';
            })()
            """);
        Assert.Equal("clicked", editClicked);
        var editing = false;
        var editRaw = "";
        for (var i = 0; i < 60 && !editing; i++)
        {
            await Task.Delay(150);
            editRaw = await EvalTextAsync(web, """
                JSON.stringify((() => {
                  const visible = (el) => {
                    if (!el) return false;
                    const b = el.getBoundingClientRect();
                    return b.width > 0 && b.height > 0 && getComputedStyle(el).display !== 'none';
                  };
                  const editor = document.querySelector('.editor');
                  const edit = document.querySelector('.viewer-edit');
                  const paper = document.querySelector('.paper');
                  const box = paper ? paper.getBoundingClientRect() : null;
                  return {
                    readOnly: !!editor && editor.classList.contains('read-mode'),
                    headerVisible: visible(document.querySelector('.editor-header')),
                    toolsVisible: visible(document.querySelector('button[data-tool="text"]')),
                    sidebarVisible: visible(document.querySelector('.page-sidebar')),
                    editVisible: visible(edit),
                    landscape: !!box && box.width > box.height && box.height > 0,
                  };
                })())
                """);
            using var editDoc = JsonDocument.Parse(editRaw);
            var e = editDoc.RootElement;
            editing = !e.GetProperty("readOnly").GetBoolean()
                && e.GetProperty("headerVisible").GetBoolean()
                && e.GetProperty("toolsVisible").GetBoolean()
                && e.GetProperty("sidebarVisible").GetBoolean()
                && !e.GetProperty("editVisible").GetBoolean()
                && e.GetProperty("landscape").GetBoolean();
        }
        Assert.True(editing, "Choosing Edit did not restore the PDF tools: " + editRaw);
        for (var i = 0; i < 40 && viewingProp.GetValue(pdf) is true; i++) await Task.Delay(100);
        Assert.False((bool)viewingProp.GetValue(pdf)!, "The host title bar stayed in viewing mode after Edit");

        var addText = await RunFlaggedScriptAsync(web, AddTextScript, "__addTextTest");
        Assert.StartsWith("{", addText);
        using (var doc = JsonDocument.Parse(addText))
        {
            var r = doc.RootElement;
            Assert.True(r.GetProperty("button").GetBoolean());
            Assert.True(r.GetProperty("input").GetBoolean());
            Assert.Equal("text", r.GetProperty("tool").GetString());
            Assert.Equal("", r.GetProperty("toast").GetString());
            Assert.True(r.GetProperty("hasText").GetBoolean(), addText);
            Assert.True(r.GetProperty("inputGone").GetBoolean(), addText);
            var title = r.GetProperty("title").GetString() ?? "";
            Assert.StartsWith("* ", title);
            Assert.Contains("sample.pdf", title);
            Assert.Contains("未保存的更改", r.GetProperty("text").GetString() ?? "");
        }

        await SaveThroughUiAsync(form, web, pdf, samplePath);

        var bridgeTarget = Path.Combine(workDir, "bridge-test.pdf");
        var bridgeRenamed = Path.Combine(workDir, "bridge-renamed.pdf");
        var bridge = await RunFlaggedScriptAsync(web, HostTestJs(bridgeTarget, bridgeRenamed), "__hostTest");
        using (var doc = JsonDocument.Parse(bridge))
        {
            var r = doc.RootElement;
            Assert.True(r.GetProperty("begin").GetProperty("ok").GetBoolean(), bridge);
            var begin = r.GetProperty("begin").GetProperty("result");
            Assert.Equal("bridge-test.pdf", begin.GetProperty("name").GetString());
            Assert.Equal(bridgeTarget, begin.GetProperty("path").GetString());
            Assert.True(r.GetProperty("chunk").GetProperty("ok").GetBoolean());
            Assert.True(r.GetProperty("end").GetProperty("ok").GetBoolean());
            Assert.Equal(Encoding.UTF8.GetByteCount("%PDF-1.4\n% bridge test\n"), r.GetProperty("readBytes").GetInt32());

            var rename = r.GetProperty("rename");
            Assert.True(rename.GetProperty("ok").GetBoolean());
            Assert.Equal("bridge-renamed.pdf", rename.GetProperty("result").GetProperty("name").GetString());
            Assert.False(File.Exists(bridgeTarget));
            Assert.True(File.Exists(bridgeRenamed));
            Assert.Equal("%PDF-1.4\n% bridge test\n", File.ReadAllText(bridgeRenamed));

            var badRename = r.GetProperty("badRename");
            Assert.False(badRename.GetProperty("ok").GetBoolean());
            Assert.Equal("文件名无效。", badRename.GetProperty("error").GetString());

            var missing = r.GetProperty("missing");
            Assert.False(missing.GetProperty("ok").GetBoolean());
            Assert.Equal($"找不到文件 {bridgeTarget}。", missing.GetProperty("error").GetString());
        }

        lock (external) Assert.Empty(external);
    }

    private static async Task SaveThroughUiAsync(MainForm form, CoreWebView2 web, Control pdf, string path)
    {
        var sizeBefore = new FileInfo(path).Length;
        var clicked = await EvalTextAsync(web, """
            (() => {
              const btn = Array.from(document.querySelectorAll('button'))
                .find((b) => b.getAttribute('aria-label') === '保存');
              if (!btn) return 'missing';
              btn.click();
              return 'clicked';
            })()
            """);
        Assert.Equal("clicked", clicked);

        var saved = false;
        var finalTitle = "";
        var finalBody = "";
        var finalToast = "";
        for (var i = 0; i < 100; i++)
        {
            await Task.Delay(250);
            var state = await EvalTextAsync(web, """
                JSON.stringify({
                  title: document.title,
                  body: document.body ? document.body.innerText : '',
                  toast: document.querySelector('#toast')?.innerText || '',
                })
                """);
            using var doc = JsonDocument.Parse(state);
            finalTitle = doc.RootElement.GetProperty("title").GetString() ?? "";
            finalBody = doc.RootElement.GetProperty("body").GetString() ?? "";
            finalToast = doc.RootElement.GetProperty("toast").GetString() ?? "";
            var sizeNow = new FileInfo(path).Length;
            if (!finalTitle.StartsWith("*") && sizeNow > sizeBefore &&
                finalBody.Contains("已保存") && !finalBody.Contains("未保存的更改") &&
                (finalToast.Length == 0 || finalToast.Contains("已保存")))
            {
                saved = true;
                break;
            }
        }
        Assert.True(saved, $"Save did not finish: title={finalTitle}, toast={finalToast}, size={new FileInfo(path).Length} (was {sizeBefore})");
        Assert.Contains("sample.pdf", finalTitle);
        Assert.Contains("已保存", finalBody);
        Assert.True(finalToast.Length == 0 || finalToast.Contains("已保存"), finalToast);
        var dirty = pdf.GetType().GetProperty("Dirty")!.GetValue(pdf);
        Assert.Equal(false, dirty);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > sizeBefore);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, ".*.tmp"));
    }

    private static async Task<string> WaitForBodyAsync(CoreWebView2 web, string contains, int attempts = 80)
    {
        var text = "";
        for (var i = 0; i < attempts; i++)
        {
            text = await EvalTextAsync(web, "document.body ? document.body.innerText : ''");
            if (text.Contains(contains, StringComparison.Ordinal)) return text;
            await Task.Delay(250);
        }
        return text;
    }

    private static async Task<(bool Hidden, string Text)> ReadFontNoticeAsync(CoreWebView2 web)
    {
        var raw = await EvalTextAsync(web, """
            JSON.stringify((() => {
              const bar = document.querySelector('.missing-fonts-bar');
              return { hidden: !bar || bar.hidden, text: bar ? bar.innerText : '' };
            })())
            """);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        return (root.GetProperty("hidden").GetBoolean(), root.GetProperty("text").GetString() ?? "");
    }

    private static async Task<string> RunFlaggedScriptAsync(
        CoreWebView2 web,
        string script,
        string flag,
        int timeoutMs = 30000)
    {
        await web.ExecuteScriptAsync(script);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var value = "pending";
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            value = await EvalTextAsync(web, $"String(window.{flag})");
            if (value != "pending") return value;
        }
        return value;
    }

    private static async Task<string> EvalTextAsync(CoreWebView2 web, string expression)
    {
        var raw = await web.ExecuteScriptAsync(expression);
        return JsonSerializer.Deserialize<string>(raw) ?? "";
    }

    private static string WriteSamplePdf(string dir)
    {
        var path = Path.Combine(dir, "sample.pdf");
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            "<< /Length 44 >>\nstream\nBT /F1 18 Tf 30 110 Td (Bridge Test) Tj ET\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /BkCadDemoSans >>",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append('\n');
        sb.Append("0000000000 65535 f \n");
        foreach (var offset in offsets) sb.Append(offset.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xref).Append("\n%%EOF\n");
        File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        return path;
    }

    private static string HostTestJs(string target, string renamed)
    {
        var t = JsonSerializer.Serialize(target);
        var r = JsonSerializer.Serialize(renamed);
        return $$"""
        (() => {
          window.__hostTest = 'pending';
          const wv = window.chrome && window.chrome.webview;
          if (!wv) { window.__hostTest = 'no-webview'; return 'no-webview'; }
          let id = 9000;
          const pending = new Map();
          wv.addEventListener('message', (e) => {
            const m = e.data;
            if (m && m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
          });
          const req = (type, payload = {}) => new Promise((res) => {
            const myId = id++;
            pending.set(myId, res);
            wv.postMessage({ id: myId, type, ...payload });
          });
          (async () => {
            try {
              const out = {};
              const saved = await req('save-begin', { name: 'bridge-test.pdf', path: {{t}}, ask: false });
              out.begin = saved;
              if (!saved || !saved.ok) { window.__hostTest = JSON.stringify({ stage: 'begin', saved }); return; }
              const text = '%PDF-1.4\n% bridge test\n';
              const bytes = new TextEncoder().encode(text);
              let bin = '';
              for (const b of bytes) bin += String.fromCharCode(b);
              out.chunk = await req('save-chunk', { token: saved.result.token, data: btoa(bin) });
              out.end = await req('save-end', { token: saved.result.token });
              const read = await req('read-chunk', { path: {{t}}, offset: 0, length: 524288 });
              out.readBytes = read && read.ok ? atob(read.result).length : -1;
              out.rename = await req('rename-file', { path: {{t}}, name: 'bridge-renamed.pdf' });
              out.badRename = await req('rename-file', { path: {{r}}, name: '../evil.pdf' });
              out.missing = await req('read-chunk', { path: {{t}}, offset: 0, length: 100 });
              window.__hostTest = JSON.stringify(out);
            } catch (e) {
              window.__hostTest = 'error:' + (e && e.message || e);
            }
          })();
          return 'started';
        })()
        """;
    }

    private const string AddTextScript = """
        (() => {
          window.__addTextTest = 'pending';
          (async () => {
            const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
            const out = {};
            try {
              const btn = document.querySelector('button[data-tool="text"]');
              out.button = !!btn;
              if (!btn) { window.__addTextTest = JSON.stringify(out); return; }
              btn.click();
              await wait(400);
              out.tool = document.querySelector('.editor')?.dataset.tool;
              const overlay = document.querySelector('canvas.drawing-overlay');
              const r = overlay.getBoundingClientRect();
              const x = r.left + r.width * 0.5, y = r.top + r.height * 0.5;
              overlay.dispatchEvent(new PointerEvent('pointerdown', {
                bubbles: true, cancelable: true, clientX: x, clientY: y,
                button: 0, buttons: 1, isPrimary: true, pointerId: 1, pointerType: 'mouse',
              }));
              await wait(500);
              const input = document.querySelector('textarea.page-text-input');
              out.input = !!input;
              if (!input) { out.body = document.body.innerText.slice(0, 300); window.__addTextTest = JSON.stringify(out); return; }
              input.focus();
              input.value = '测试添加文本';
              input.dispatchEvent(new Event('input', { bubbles: true }));
              await wait(300);
              const selectBtn = document.querySelector('button[data-tool="select"]');
              out.selectButton = !!selectBtn;
              if (!selectBtn) { window.__addTextTest = JSON.stringify(out); return; }
              selectBtn.click();
              await wait(3000);
              out.toast = document.querySelector('#toast')?.innerText || '';
              out.title = document.title;
              out.hasText = document.body.innerText.includes('测试添加文本');
              out.inputGone = !document.querySelector('textarea.page-text-input');
              out.text = document.body.innerText.slice(0, 500);
            } catch (e) { out.error = String(e && e.stack || e); }
            window.__addTextTest = JSON.stringify(out);
          })();
          return 'started';
        })()
        """;
}
