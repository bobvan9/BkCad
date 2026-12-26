using System.Text;
using BkCad.App.Pdf;

namespace BkCad.PdfUi.Tests;

public sealed class PdfSaveHostTests
{
    [Fact]
    public async Task DirectSaveWritesChunksAndReplacesExistingFile()
    {
        var root = TempRoot();
        try
        {
            var target = Path.Combine(root, "drawing_尺寸编号.pdf");
            File.WriteAllText(target, "old content");
            var tracked = new List<string>();
            using var host = new PdfSaveHost(() => null, tracked.Add);
            var begun = Assert.IsType<Dictionary<string, object>>(
                host.Begin("drawing_尺寸编号.pdf", target, "", ask: false, track: true));
            var token = Assert.IsType<string>(begun["token"]);
            Assert.Equal(target, begun["path"]);
            Assert.Equal("drawing_尺寸编号.pdf", begun["name"]);
            Assert.Equal(root, host.LastDir);

            var payload = Encoding.UTF8.GetBytes(new string('x', 80_000));
            await host.WriteChunkAsync(token, Convert.ToBase64String(payload, 0, 30_000));
            await host.WriteChunkAsync(token, Convert.ToBase64String(payload, 30_000, payload.Length - 30_000));
            var ended = Assert.IsType<Dictionary<string, object>>(host.End(token));

            Assert.Equal(target, ended["path"]);
            Assert.Equal("drawing_尺寸编号.pdf", ended["name"]);
            Assert.Equal(payload, File.ReadAllBytes(target));
            Assert.Equal([target], tracked);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
            Assert.Throws<InvalidOperationException>(() => host.End(token));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task UntrackedSaveLeavesCallbackAlone()
    {
        var root = TempRoot();
        try
        {
            var target = Path.Combine(root, "drawing.json");
            var tracked = new List<string>();
            using var host = new PdfSaveHost(() => null, tracked.Add);
            var begun = Assert.IsType<Dictionary<string, object>>(
                host.Begin("drawing.json", target, "", ask: false, track: false));
            var token = Assert.IsType<string>(begun["token"]);
            await host.WriteChunkAsync(token, Convert.ToBase64String(Encoding.UTF8.GetBytes("{}")));
            host.End(token);

            Assert.Equal("{}", File.ReadAllText(target));
            Assert.Empty(tracked);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task AbortAndDisposeRemoveTemporaryFiles()
    {
        var root = TempRoot();
        try
        {
            var tracked = new List<string>();
            var host = new PdfSaveHost(() => null, tracked.Add);
            var first = Path.Combine(root, "aborted.pdf");
            var begun = Assert.IsType<Dictionary<string, object>>(
                host.Begin("aborted.pdf", first, "", ask: false, track: true));
            var token = Assert.IsType<string>(begun["token"]);
            await host.WriteChunkAsync(token, Convert.ToBase64String([1, 2, 3]));
            Assert.Single(Directory.GetFiles(root, "*.tmp"));

            host.Abort(token);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
            Assert.False(File.Exists(first));
            Assert.Throws<InvalidOperationException>(() => host.End(token));

            var second = Path.Combine(root, "disposed.pdf");
            var pending = Assert.IsType<Dictionary<string, object>>(
                host.Begin("disposed.pdf", second, "", ask: false, track: true));
            await host.WriteChunkAsync((string)pending["token"]!, Convert.ToBase64String([4, 5, 6]));
            host.Dispose();

            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
            Assert.False(File.Exists(second));
            Assert.Empty(tracked);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.PdfUi.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
