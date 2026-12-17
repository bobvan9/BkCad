using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

public sealed class ScreenTranslateTests
{
    // ---- BingTranslateClient -----------------------------------------------

    [Theory]
    [InlineData("这是一个测试", true)]
    [InlineData("点击 Save 按钮保存更改", true)]
    [InlineData("Hello world", false)]
    [InlineData("Settings", false)]
    [InlineData("こんにちは世界", false)]
    [InlineData("", false)]
    public void LooksChinese_DetectsHanText(string text, bool expected)
    {
        Assert.Equal(expected, BingTranslateClient.LooksChinese(text));
    }

    [Fact]
    public void TargetFor_PicksDirectionFromText()
    {
        Assert.Equal("en", BingTranslateClient.TargetFor("请保存文件"));
        Assert.Equal("zh-Hans", BingTranslateClient.TargetFor("Save the file"));
    }

    [Theory]
    [InlineData("zh-Hans", true)]
    [InlineData("zh-Hant", true)]
    [InlineData("ZH", true)]
    [InlineData("en", false)]
    [InlineData("en-US", false)]
    public void IsChineseLanguage_MatchesZhTags(string tag, bool expected)
    {
        Assert.Equal(expected, BingTranslateClient.IsChineseLanguage(tag));
    }

    [Fact]
    public void SplitChunks_KeepsShortTextInOneChunk()
    {
        var chunks = BingTranslateClient.SplitChunks("Open the file.\nSave your changes.");
        Assert.Single(chunks);
        Assert.Equal("Open the file.\nSave your changes.", chunks[0]);
    }

    [Fact]
    public void SplitChunks_NormalizesNewlines()
    {
        var chunks = BingTranslateClient.SplitChunks("a\r\nb\rc");
        Assert.Single(chunks);
        Assert.Equal("a\nb\nc", chunks[0]);
    }

    [Fact]
    public void SplitChunks_SplitsOnLineBoundariesAndRoundTrips()
    {
        var text = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"Line {i:D2}: the quick brown fox"));
        var chunks = BingTranslateClient.SplitChunks(text, 200);
        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 200));
        Assert.Equal(text, string.Join("\n", chunks));
    }

    [Fact]
    public void SplitChunks_HardSplitsOverlongLine()
    {
        var longLine = new string('x', 450);
        var chunks = BingTranslateClient.SplitChunks("abc\n" + longLine + "\ndef", 200);
        Assert.Equal(4, chunks.Count);
        Assert.Equal("abc", chunks[0]);
        Assert.Equal(new string('x', 200), chunks[1]);
        Assert.Equal(new string('x', 200), chunks[2]);
        Assert.Equal(new string('x', 50) + "\ndef", chunks[3]);
    }

    [Fact]
    public void ParseResponse_ReadsTextAndDetectedLanguage()
    {
        const string json = """[{"detectedLanguage":{"language":"en","score":0.9},"translations":[{"text":"世界好。","to":"zh-Hans","sentLen":{"srcSentLen":[12],"transSentLen":[4]}}]}]""";
        var (text, detected) = BingTranslateClient.ParseResponse(json);
        Assert.Equal("世界好。", text);
        Assert.Equal("en", detected);
    }

    [Fact]
    public void ParseResponse_ToleratesMissingDetectedLanguage()
    {
        const string json = """[{"translations":[{"text":"Hello","to":"en"}]}]""";
        var (text, detected) = BingTranslateClient.ParseResponse(json);
        Assert.Equal("Hello", text);
        Assert.Equal("", detected);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""[{"translations":[]}]""")]
    [InlineData("""[{"translations":[{"to":"zh-Hans"}]}]""")]
    public void ParseResponse_RejectsMalformedPayloads(string json)
    {
        Assert.Throws<FormatException>(() => BingTranslateClient.ParseResponse(json));
    }

    // ---- ScreenTextOcr.JoinWords -------------------------------------------

    private static RecognizedWord W(string text, double x, double y, double w, double h) => new(text, x, y, w, h);

    [Fact]
    public void JoinWords_UsesSpacesBetweenLatinWords()
    {
        // Boxes measured from Windows OCR on a 14px UI line; fox->jumps has a small gap with a shorter min height.
        var words = new[]
        {
            W("The", 36, 41, 45, 22),
            W("quick", 89, 41, 62, 28),
            W("brown", 161, 41, 76, 22),
            W("fox", 246, 41, 37, 22),
            W("jumps", 287, 41, 77, 28),
        };
        Assert.Equal("The quick brown fox jumps", ScreenTextOcr.JoinWords(words));
    }

    [Fact]
    public void JoinWords_KeepsLatinPunctuationSpaced()
    {
        var words = new[]
        {
            W("Version", 35, 281, 92, 22),
            W("1.2.3", 138, 281, 56, 22),
            W("-", 205, 293, 9, 4),
            W("Settings", 225, 281, 97, 28),
        };
        Assert.Equal("Version 1.2.3 - Settings", ScreenTextOcr.JoinWords(words));
    }

    [Fact]
    public void JoinWords_NoSpacesBetweenCjkGlyphsButKeepsLargeGaps()
    {
        // 屏 sits 28px after 试: the OCR engine dropped the glyph in between.
        var words = new[]
        {
            W("这", 36, 160, 28, 25),
            W("是", 65, 159, 27, 26),
            W("试", 92, 160, 27, 25),
            W("屏", 147, 159, 25, 25),
            W("译", 172, 159, 25, 25),
        };
        Assert.Equal("这是试 屏译", ScreenTextOcr.JoinWords(words));
    }

    [Fact]
    public void JoinWords_DoesNotSpaceAroundCjkPunctuation()
    {
        var words = new[]
        {
            W("件", 260, 219, 28, 26),
            W("，", 291, 237, 6, 10),
            W("然", 316, 219, 28, 26),
            W("后", 343, 219, 29, 26),
            W("。", 372, 237, 8, 8),
        };
        Assert.Equal("件，然后。", ScreenTextOcr.JoinWords(words));
    }

    [Fact]
    public void JoinWords_SkipsBlankTokens()
    {
        var words = new[] { W("  ", 0, 0, 10, 10), W("Hello", 20, 0, 40, 20), W("", 100, 0, 1, 1) };
        Assert.Equal("Hello", ScreenTextOcr.JoinWords(words));
    }

    // ---- ScreenTranslator --------------------------------------------------

    [Theory]
    [InlineData("zh-Hans", "en", "中文 → English")]
    [InlineData("en", "zh-Hans", "English → 中文")]
    [InlineData("ja", "zh-Hans", "ja → 中文")]
    [InlineData("", "zh-Hans", "")]
    public void DirectionLabel_FormatsLanguages(string source, string target, string expected)
    {
        Assert.Equal(expected, ScreenTranslator.DirectionLabel(new TranslationResult("x", source, target)));
    }

    [Fact]
    public void ErrorText_MapsKnownExceptions()
    {
        Assert.Equal(Loc.T("The request timed out."), ScreenTranslator.ErrorText(new TaskCanceledException()));
        Assert.Equal(Loc.T("Could not reach the translation service. Check the network connection."),
            ScreenTranslator.ErrorText(new HttpRequestException("HTTP 400")));
        Assert.Equal(Loc.T("Translation failed."), ScreenTranslator.ErrorText(new InvalidOperationException("Unexpected translation response.")));
    }

    // ---- HotkeyGesture -----------------------------------------------------

    [Fact]
    public void DefaultHotkey_IsAltD()
    {
        var def = ScreenTranslateHotkey.Default;
        Assert.Equal(HotkeyGesture.ModAlt, def.Modifiers);
        Assert.Equal(0x44u, def.Key);
        Assert.Equal("Alt+D", def.Format());
        Assert.True(def.IsValid);
        Assert.Equal(ScreenTranslateHotkey.Default, ScreenTranslateHotkey.Current);
    }

    [Theory]
    [InlineData("Alt+D", "Alt+D")]
    [InlineData("alt+d", "Alt+D")]
    [InlineData("Ctrl+Alt+T", "Ctrl+Alt+T")]
    [InlineData("shift+ctrl+s", "Ctrl+Shift+S")]
    [InlineData("Win+Space", "Win+Space")]
    [InlineData("Ctrl+Shift+Win+F12", "Ctrl+Shift+Win+F12")]
    [InlineData("Alt+F24", "Alt+F24")]
    [InlineData("Alt+Num5", "Alt+Num5")]
    [InlineData("Ctrl+;", "Ctrl+;")]
    [InlineData("Ctrl+=", "Ctrl+=")]
    [InlineData("Ctrl+PageDown", "Ctrl+PageDown")]
    [InlineData("Ctrl+Backspace", "Ctrl+Backspace")]
    public void TryParse_RoundTrips(string text, string expected)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var g));
        Assert.True(g.IsValid);
        Assert.Equal(expected, g.Format());
        Assert.True(HotkeyGesture.TryParse(g.Format(), out var again));
        Assert.Equal(g, again);
    }

    [Fact]
    public void Format_OrdersModifiersCtrlAltShiftWin()
    {
        var g = new HotkeyGesture(HotkeyGesture.ModWin | HotkeyGesture.ModShift | HotkeyGesture.ModAlt | HotkeyGesture.ModControl, 0x54);
        Assert.Equal("Ctrl+Alt+Shift+Win+T", g.Format());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("D")]
    [InlineData("Shift+D")]
    [InlineData("Alt")]
    [InlineData("Alt+Alt")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Meta+D")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+F0")]
    public void TryParse_RejectsIncompleteOrModifierOnlyShortcuts(string? text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }

    [Theory]
    [InlineData(HotkeyGesture.ModAlt, 0x44u, true)]
    [InlineData(HotkeyGesture.ModControl | HotkeyGesture.ModShift, 0x70u, true)]
    [InlineData(HotkeyGesture.ModWin, 0x20u, true)]
    [InlineData(HotkeyGesture.ModShift, 0x41u, false)]
    [InlineData(HotkeyGesture.ModAlt, 0x12u, false)] // Alt alone is a modifier, not a key
    [InlineData(HotkeyGesture.ModAlt, 0x00u, false)]
    [InlineData(HotkeyGesture.ModAlt, 0xFFu, false)] // unknown key code
    [InlineData(0u, 0x44u, false)]
    public void IsValid_RequiresModifierAndKnownKey(uint modifiers, uint key, bool expected)
    {
        Assert.Equal(expected, new HotkeyGesture(modifiers, key).IsValid);
    }

    [Fact]
    public void CommitEdit_RejectsInvalidGestureAndAcceptsUnchangedCurrent()
    {
        Assert.False(ScreenTranslateHotkey.CommitEdit(new HotkeyGesture(HotkeyGesture.ModShift, 0x41)));
        Assert.True(ScreenTranslateHotkey.CommitEdit(ScreenTranslateHotkey.Default));
        Assert.Equal(ScreenTranslateHotkey.Default, ScreenTranslateHotkey.Current);
        Assert.True(ScreenTranslateHotkey.CurrentAvailable);
    }
}
