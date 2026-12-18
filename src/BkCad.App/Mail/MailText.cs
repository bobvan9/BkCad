// Subjects and other header text that arrive as raw 8-bit bytes: RFC 2047
// words carry their charset, but older Chinese desktop mailers write GBK
// straight into Subject/From. MailKit reads those bytes as Latin-1, so
// "产品检验统计表" arrives as "²úÆ·¼ìÑéÍ³¼Æ±í". Decoding each Latin-1 run as
// GB18030 turns such strings back into text; anything that does not parse
// as GB18030 with CJK in it is left untouched.

using System.Text;

namespace BkCad.App.Mail;

internal static class MailText
{
    private static readonly Encoding Gb18030Strict = CreateGb18030();

    private static Encoding CreateGb18030()
    {
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(54936,
                EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) ?? Encoding.UTF8;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mail: GB18030 encoding provider is unavailable; UTF-8 is used for repair.", ex);
            return Encoding.UTF8;
        }
    }

    public static string RepairLatin1Gbk(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        StringBuilder? text = null;
        var at = 0;
        var i = 0;
        while (i < value.Length)
        {
            if (value[i] > 0xFF)
            {
                i++;
                continue;
            }
            var start = i;
            var high = false;
            while (i < value.Length && value[i] <= 0xFF)
            {
                if (value[i] >= 0x80) high = true;
                i++;
            }
            if (!high) continue;
            var run = value[start..i];
            var repaired = DecodeRun(run);
            if (repaired == run) continue;
            text ??= new StringBuilder(value.Length);
            text.Append(value, at, start - at).Append(repaired);
            at = i;
        }
        if (text == null) return value;
        text.Append(value, at, value.Length - at);
        return text.ToString();
    }

    private static string DecodeRun(string run)
    {
        var bytes = new byte[run.Length];
        for (var i = 0; i < run.Length; i++) bytes[i] = (byte)run[i];
        string decoded;
        try
        {
            decoded = Gb18030Strict.GetString(bytes);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or ArgumentException or NotSupportedException)
        {
            return run;
        }
        return ContainsCjk(decoded) ? decoded : run;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
            if (ch >= 0x3400 && ch <= 0x9FFF) return true;
        return false;
    }
}
