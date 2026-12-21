using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailAttachmentDownloadsTests
{
    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (Exception) { }
        }
    }

    [Fact]
    public void EmptyFolderKeepsTheBrowserDefault()
    {
        Assert.False(MailAttachmentDownloads.TryResolve("", @"C:\Users\a\Downloads\report.pdf", out var target));
        Assert.Equal("", target);
        Assert.False(MailAttachmentDownloads.TryResolve("   ", @"C:\Users\a\Downloads\report.pdf", out target));
    }

    [Fact]
    public void PlaceIntoConfiguredFolderAndAddSuffixOnCollision()
    {
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "Attachments");
        var exists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.True(MailAttachmentDownloads.TryResolve(dir, @"C:\Users\a\Downloads\Q3 report.pdf", out var first, exists.Contains));
        Assert.Equal(Path.Combine(dir, "Q3 report.pdf"), first);
        Assert.True(Directory.Exists(dir));
        exists.Add(first);

        Assert.True(MailAttachmentDownloads.TryResolve(dir, @"C:\Users\a\Downloads\Q3 report.pdf", out var second, exists.Contains));
        Assert.Equal(Path.Combine(dir, "Q3 report (1).pdf"), second);
        exists.Add(second);

        Assert.True(MailAttachmentDownloads.TryResolve(dir, "Q3 report.pdf", out var third, exists.Contains));
        Assert.Equal(Path.Combine(dir, "Q3 report (2).pdf"), third);
    }

    [Fact]
    public void ExpandsEnvironmentVariablesInFolder()
    {
        using var tmp = new TempDir();
        var variable = "BKCAD_ATTACH_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, tmp.Path);
        try
        {
            Assert.True(MailAttachmentDownloads.TryResolve($"%{variable}%", "note.txt", out var target));
            Assert.Equal(Path.Combine(tmp.Path, "note.txt"), target);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void UnusableFolderFallsBackToDefault()
    {
        using var tmp = new TempDir();
        var file = Path.Combine(tmp.Path, "not-a-folder.txt");
        File.WriteAllText(file, "x");

        Assert.False(MailAttachmentDownloads.TryResolve(file, "a.pdf", out var target));
        Assert.Equal("", target);
    }

    [Fact]
    public void SaveDialogFilterPutsTheAttachmentExtensionFirst()
    {
        const string all = "All files (*.*)|*.*";
        Assert.Equal("PDF (*.pdf)|*.pdf|All files (*.*)|*.*", MailAttachmentDownloads.DialogFilter("Q3 report.pdf", all));
        Assert.Equal("CSV (*.csv)|*.csv|All files (*.*)|*.*", MailAttachmentDownloads.DialogFilter("Q3-USAGE.CSV", all));
        Assert.Equal(all, MailAttachmentDownloads.DialogFilter("README", all));
        Assert.Equal(all, MailAttachmentDownloads.DialogFilter("", all));
        Assert.Equal(all, MailAttachmentDownloads.DialogFilter(null, all));
        Assert.Equal(all, MailAttachmentDownloads.DialogFilter("notes.p d f", all));
        Assert.Equal(all, MailAttachmentDownloads.DialogFilter("a." + new string('x', 17), all));
    }

    [Fact]
    public void SanitizesDangerousNamesAndReservedDeviceNames()
    {
        Assert.Equal("attachment", MailAttachmentDownloads.SanitizeFileName(""));
        Assert.Equal("attachment", MailAttachmentDownloads.SanitizeFileName(" ... "));
        Assert.Equal("attachment", MailAttachmentDownloads.SanitizeFileName("..\\..\\"));
        Assert.Equal("report_Q3_.pdf", MailAttachmentDownloads.SanitizeFileName("report:Q3*.pdf"));
        Assert.Equal("_CON.txt", MailAttachmentDownloads.SanitizeFileName("CON.txt"));
        Assert.Equal("_nul", MailAttachmentDownloads.SanitizeFileName("nul"));
        Assert.Equal("_LPT1.log", MailAttachmentDownloads.SanitizeFileName("LPT1.log"));
        Assert.Equal(".hidden", MailAttachmentDownloads.SanitizeFileName(".hidden"));

        var longName = new string('a', 300) + ".pdf";
        var clean = MailAttachmentDownloads.SanitizeFileName(longName);
        Assert.True(clean.Length <= 180);
        Assert.EndsWith(".pdf", clean);

        using var tmp = new TempDir();
        Assert.True(MailAttachmentDownloads.TryResolve(tmp.Path, @"C:\x\..\..\secret.txt", out var target));
        Assert.Equal(tmp.Path, Path.GetDirectoryName(target));
        Assert.Equal("secret.txt", Path.GetFileName(target));
    }
}
