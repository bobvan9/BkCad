using System.Text;
using BkCad.App.Mail;
using MimeKit;

namespace BkCad.Mail.Tests;

internal static class SlimMailFixture
{
    public const string Subject = "Slim view test";
    public const string MessageId = "<slim@x>";
    public const string BigCid = "big@x";
    public const string SmallCid = "small@x";
    public const string InnerSubject = "Inner message";

    public static readonly byte[] SmallPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");
    public static readonly byte[] BigPng = MakeBigPng(800_000);
    public static readonly byte[] ReportPdf = Encoding.ASCII.GetBytes("%PDF-1.4 report payload\r\n%tail\r\n");
    public static readonly byte[] InviteIcs = Encoding.UTF8.GetBytes(
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:invite-1\r\nSUMMARY:Standup\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
    public static readonly byte[] InnerRaw = Encoding.ASCII.GetBytes(
        "From: inner@x.com\r\n" +
        "To: u@x.com\r\n" +
        "Subject: " + InnerSubject + "\r\n" +
        "Message-ID: <inner@x>\r\n" +
        "MIME-Version: 1.0\r\n" +
        "Content-Type: text/plain; charset=utf-8\r\n\r\n" +
        "inner message body\r\n");

    public static readonly byte[] Raw = BuildMixed();

    private static byte[] MakeBigPng(int length)
    {
        var bytes = new byte[length];
        new Random(4242).NextBytes(bytes);
        byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Array.Copy(signature, bytes, signature.Length);
        return bytes;
    }

    private static string Fold(string base64)
    {
        var sb = new StringBuilder(base64.Length + base64.Length / 38);
        for (var i = 0; i < base64.Length; i += 76)
        {
            if (i > 0) sb.Append("\r\n");
            sb.Append(base64, i, Math.Min(76, base64.Length - i));
        }
        return sb.ToString();
    }

    private static void Line(StringBuilder sb, string text = "")
    {
        sb.Append(text);
        sb.Append("\r\n");
    }

    private static byte[] BuildMixed()
    {
        const string mixed = "mix-boundary";
        const string rel = "rel-boundary";
        var sb = new StringBuilder(2_000_000);
        Line(sb, "From: Sender <sender@x.com>");
        Line(sb, "To: u@x.com");
        Line(sb, "Subject: " + Subject);
        Line(sb, "Date: Tue, 22 Dec 2026 08:51:00 +0800");
        Line(sb, "Message-ID: " + MessageId);
        Line(sb, "MIME-Version: 1.0");
        Line(sb, $"Content-Type: multipart/mixed; boundary=\"{mixed}\"");
        Line(sb, "X-BkCad-Part: 99");
        Line(sb, "X-BkCad-Size: 12345");
        Line(sb);

        Line(sb, $"--{mixed}");
        Line(sb, $"Content-Type: multipart/related; boundary=\"{rel}\"; type=\"text/html\"");
        Line(sb);

        Line(sb, $"--{rel}");
        Line(sb, "Content-Type: text/plain; charset=utf-8");
        Line(sb);
        Line(sb, "plain body line");

        Line(sb, $"--{rel}");
        Line(sb, "Content-Type: text/html; charset=utf-8");
        Line(sb);
        Line(sb, "<html><body><p>Hi</p>"
            + $"<img src=\"cid:{SmallCid}\"><img src=\"cid:{BigCid}\"></body></html>");

        Line(sb, $"--{rel}");
        Line(sb, "Content-Type: image/png");
        Line(sb, $"Content-ID: <{SmallCid}>");
        Line(sb, "Content-Disposition: inline; filename=\"small.png\"");
        Line(sb, "Content-Transfer-Encoding: base64");
        Line(sb);
        Line(sb, Fold(Convert.ToBase64String(SmallPng)));

        Line(sb, $"--{rel}");
        Line(sb, "Content-Type: application/octet-stream");
        Line(sb, $"Content-ID: <{BigCid}>");
        Line(sb, "Content-Disposition: inline; filename=\"pasted-big.png\"");
        Line(sb, "Content-Transfer-Encoding: base64");
        Line(sb);
        Line(sb, Fold(Convert.ToBase64String(BigPng)));
        Line(sb, $"--{rel}--");

        Line(sb, $"--{mixed}");
        Line(sb, "Content-Type: application/pdf; name=\"report.pdf\"");
        Line(sb, "Content-Disposition: attachment; filename=\"report.pdf\"");
        Line(sb, "Content-Transfer-Encoding: base64");
        Line(sb);
        Line(sb, Fold(Convert.ToBase64String(ReportPdf)));

        Line(sb, $"--{mixed}");
        Line(sb, "Content-Type: text/calendar; charset=utf-8; method=REQUEST; name=\"invite.ics\"");
        Line(sb, "Content-Disposition: attachment; filename=\"invite.ics\"");
        Line(sb, "Content-Transfer-Encoding: base64");
        Line(sb);
        Line(sb, Fold(Convert.ToBase64String(InviteIcs)));

        Line(sb, $"--{mixed}");
        Line(sb, "Content-Type: message/rfc822; name=\"inner.eml\"");
        Line(sb, "Content-Disposition: attachment; filename=\"inner.eml\"");
        Line(sb);
        sb.Append(Encoding.ASCII.GetString(InnerRaw));

        Line(sb, $"--{mixed}--");
        Line(sb);
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}

public sealed class MailViewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bkcad_mailview_tests", Guid.NewGuid().ToString("N"));

    public MailViewTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Write(string name, byte[] raw)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, raw);
        return path;
    }

    private static List<MimeEntity> Leaves(MimeEntity? root)
    {
        var leaves = new List<MimeEntity>();
        void Walk(MimeEntity? entity)
        {
            if (entity is null) return;
            if (entity is Multipart multipart)
            {
                foreach (var child in multipart) Walk(child);
                return;
            }
            leaves.Add(entity);
        }
        Walk(root);
        return leaves;
    }

    private static byte[] Decode(MimePart part)
    {
        using var output = new MemoryStream();
        using (var input = part.Content!.Open()) input.CopyTo(output);
        return output.ToArray();
    }

    [Fact]
    public void BuildKeepsBodiesSmallInlineAndCalendarAndStubsAttachments()
    {
        var path = Write("mixed.eml", SlimMailFixture.Raw);
        var slim = MailView.Build(path, CancellationToken.None);
        var slimText = Encoding.ASCII.GetString(slim);

        Assert.True(slim.Length < 40_000, $"slim length {slim.Length}");
        Assert.True(SlimMailFixture.Raw.Length > 1_000_000);
        Assert.DoesNotContain("X-BkCad-Part: 99", slimText);
        Assert.DoesNotContain("X-BkCad-Size: 12345", slimText);
        var bigBase64 = Convert.ToBase64String(SlimMailFixture.BigPng);
        Assert.DoesNotContain(bigBase64[..48], slimText);
        Assert.Contains("Subject: " + SlimMailFixture.Subject, slimText);
        Assert.Contains("Message-ID: " + SlimMailFixture.MessageId, slimText);

        using var stream = new MemoryStream(slim);
        var message = MimeMessage.Load(ParserOptions.Default, stream);
        Assert.Equal("Slim view test", message.Subject);
        var leaves = Leaves(message.Body);
        Assert.Equal(7, leaves.Count);

        var plain = Assert.IsType<TextPart>(leaves[0]);
        Assert.Contains("plain body line", plain.Text);

        var html = Assert.IsType<TextPart>(leaves[1]);
        Assert.Contains($"cid:{SlimMailFixture.SmallCid}", html.Text);
        Assert.Contains($"cid:{SlimMailFixture.BigCid}", html.Text);

        var small = Assert.IsType<MimePart>(leaves[2]);
        Assert.Equal("image/png", small.ContentType.MimeType);
        Assert.Null(small.Headers["X-BkCad-Part"]);
        Assert.Equal(SlimMailFixture.SmallPng, Decode(small));

        var big = Assert.IsType<MimePart>(leaves[3]);
        Assert.Equal("3", big.Headers["X-BkCad-Part"]);
        Assert.Equal(SlimMailFixture.BigPng.Length.ToString(), big.Headers["X-BkCad-Size"]);
        Assert.Equal($"<{SlimMailFixture.BigCid}>", big.Headers["Content-ID"]);
        Assert.Equal("pasted-big.png", big.ContentDisposition?.FileName);
        Assert.Equal("application/octet-stream", big.ContentType.MimeType);
        Assert.Empty(Decode(big));

        var pdf = Assert.IsType<MimePart>(leaves[4]);
        Assert.Equal("4", pdf.Headers["X-BkCad-Part"]);
        Assert.Equal(SlimMailFixture.ReportPdf.Length.ToString(), pdf.Headers["X-BkCad-Size"]);
        Assert.Equal("report.pdf", pdf.ContentDisposition?.FileName);
        Assert.Empty(Decode(pdf));

        var calendar = Assert.IsType<TextPart>(leaves[5]);
        Assert.Null(calendar.Headers["X-BkCad-Part"]);
        Assert.Contains("BEGIN:VCALENDAR", calendar.Text);

        Assert.Equal("6", leaves[6].Headers["X-BkCad-Part"]);
        Assert.Contains("inner.eml", leaves[6].ContentDisposition?.FileName);
    }

    [Fact]
    public void ReadPartDecodesKeptAndStubbedLeavesByLeafIndex()
    {
        var path = Write("parts.eml", SlimMailFixture.Raw);

        Assert.Contains("plain body line", Encoding.UTF8.GetString(MailView.ReadPart(path, 0, CancellationToken.None)));
        Assert.Contains($"cid:{SlimMailFixture.BigCid}", Encoding.UTF8.GetString(MailView.ReadPart(path, 1, CancellationToken.None)));
        Assert.Equal(SlimMailFixture.SmallPng, MailView.ReadPart(path, 2, CancellationToken.None));
        Assert.Equal(SlimMailFixture.BigPng, MailView.ReadPart(path, 3, CancellationToken.None));
        Assert.Equal(SlimMailFixture.ReportPdf, MailView.ReadPart(path, 4, CancellationToken.None));
        Assert.Equal(SlimMailFixture.InviteIcs, MailView.ReadPart(path, 5, CancellationToken.None));

        var nested = MailView.ReadPart(path, 6, CancellationToken.None);
        using (var stream = new MemoryStream(nested))
        {
            var inner = MimeMessage.Load(ParserOptions.Default, stream);
            Assert.Equal(SlimMailFixture.InnerSubject, inner.Subject);
            Assert.Contains("inner message body", inner.TextBody);
        }

        Assert.Throws<InvalidOperationException>(() => MailView.ReadPart(path, 7, CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => MailView.ReadPart(path, -1, CancellationToken.None));
    }

    [Fact]
    public void NestedMessageStubSizeMatchesTheBytesReadPartReturns()
    {
        var path = Write("nested.eml", SlimMailFixture.Raw);
        var slim = MailView.Build(path, CancellationToken.None);
        using var stream = new MemoryStream(slim);
        var message = MimeMessage.Load(ParserOptions.Default, stream);
        var nestedLeaf = Leaves(message.Body)[6];
        var nested = MailView.ReadPart(path, 6, CancellationToken.None);
        Assert.Equal(nested.Length.ToString(), nestedLeaf.Headers["X-BkCad-Size"]);
    }

    [Fact]
    public void SinglePartHtmlMessageIsKeptAndSpoofedMarkersAreStripped()
    {
        var raw = Encoding.ASCII.GetBytes(
            "From: sender@x.com\r\n" +
            "To: u@x.com\r\n" +
            "Subject: Single html\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            "X-BkCad-Part: 77\r\n" +
            "X-BkCad-Size: 777\r\n" +
            "\r\n" +
            "<p>Hello single</p>\r\n");
        var path = Write("single-html.eml", raw);
        var slim = MailView.Build(path, CancellationToken.None);
        var text = Encoding.ASCII.GetString(slim);
        Assert.DoesNotContain("X-BkCad", text);
        using var stream = new MemoryStream(slim);
        var message = MimeMessage.Load(ParserOptions.Default, stream);
        Assert.Equal("Single html", message.Subject);
        Assert.Contains("Hello single", message.HtmlBody);
        Assert.Equal(Encoding.UTF8.GetBytes("<p>Hello single</p>\r\n"), MailView.ReadPart(path, 0, CancellationToken.None));
    }

    [Fact]
    public void SinglePartAttachmentRootBecomesAMarkedStub()
    {
        var b64 = Convert.ToBase64String(SlimMailFixture.ReportPdf);
        var raw = Encoding.ASCII.GetBytes(
            "From: sender@x.com\r\n" +
            "To: u@x.com\r\n" +
            "Subject: Single attachment\r\n" +
            "Content-Type: application/pdf; name=\"report.pdf\"\r\n" +
            "Content-Disposition: attachment; filename=\"report.pdf\"\r\n" +
            "Content-Transfer-Encoding: base64\r\n" +
            "\r\n" +
            Fold(b64) + "\r\n");
        var path = Write("single-attachment.eml", raw);
        var slim = MailView.Build(path, CancellationToken.None);
        var text = Encoding.ASCII.GetString(slim);
        Assert.Contains("X-BkCad-Part: 0\r\n", text);
        Assert.Contains("X-BkCad-Size: " + SlimMailFixture.ReportPdf.Length + "\r\n", text);
        Assert.DoesNotContain(b64, text);
        Assert.EndsWith("\r\n\r\n", text);
        Assert.Contains("Content-Type: application/pdf; name=\"report.pdf\"", text);
        Assert.Equal(SlimMailFixture.ReportPdf, MailView.ReadPart(path, 0, CancellationToken.None));
    }

    [Fact]
    public void StubSizesMatchDecodedBase64LengthForEveryPadding()
    {
        const string boundary = "size-boundary";
        var files = new[]
        {
            new byte[] { 0x41 },
            new byte[] { 0x41, 0x42 },
            new byte[] { 0x41, 0x42, 0x43 },
            new byte[] { 0x41, 0x42, 0x43, 0x44 },
            new byte[] { 0x41, 0x42, 0x43, 0x44, 0x45 },
        };
        var sb = new StringBuilder();
        sb.Append("From: sender@x.com\r\nTo: u@x.com\r\nSubject: Sizes\r\n");
        sb.Append($"Content-Type: multipart/mixed; boundary=\"{boundary}\"\r\n\r\n");
        for (var i = 0; i < files.Length; i++)
        {
            sb.Append($"--{boundary}\r\n");
            sb.Append($"Content-Type: application/octet-stream; name=\"f{i}.bin\"\r\n");
            sb.Append($"Content-Disposition: attachment; filename=\"f{i}.bin\"\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
            sb.Append(Fold(Convert.ToBase64String(files[i]))).Append("\r\n");
        }
        sb.Append($"--{boundary}--\r\n");
        var path = Write("sizes.eml", Encoding.ASCII.GetBytes(sb.ToString()));
        var slim = MailView.Build(path, CancellationToken.None);
        using var stream = new MemoryStream(slim);
        var message = MimeMessage.Load(ParserOptions.Default, stream);
        var leaves = Leaves(message.Body);
        Assert.Equal(files.Length, leaves.Count);
        for (var i = 0; i < files.Length; i++)
        {
            Assert.Equal(i.ToString(), leaves[i].Headers["X-BkCad-Part"]);
            Assert.Equal(files[i].Length.ToString(), leaves[i].Headers["X-BkCad-Size"]);
            Assert.Equal(files[i], MailView.ReadPart(path, i, CancellationToken.None));
        }
    }

    private static string Fold(string base64)
    {
        var sb = new StringBuilder(base64.Length + base64.Length / 38);
        for (var i = 0; i < base64.Length; i += 76)
        {
            if (i > 0) sb.Append("\r\n");
            sb.Append(base64, i, Math.Min(76, base64.Length - i));
        }
        return sb.ToString();
    }
}
