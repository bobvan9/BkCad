// The localization layer: exact-dictionary lookups, composed templates, and
// the change notification the shells hang their repaint off (AGPL-3.0-only).

using BkCad.Editor;
using Xunit;

namespace BkCad.Tests;

// Loc is process-wide static state, so this collection must not run
// alongside the suites that assert the canonical English text.
[CollectionDefinition("Localization", DisableParallelization = true)]
public class LocalizationCollection;

[Collection("Localization")]
public class LocTests
{
    [Fact]
    public void EnglishIsTheDefaultAndPassesTextThrough()
    {
        var save = Loc.Current;
        try
        {
            Loc.Set(Lang.En);
            Assert.False(Loc.IsZh);
            Assert.Equal("Line", Loc.T("Line"));
            Assert.Equal("Drawings", Loc.T("Drawings"));
        }
        finally
        {
            Loc.Set(save);
        }
    }

    [Fact]
    public void ChineseTranslatesKnownStringsAndKeepsUnknownOnes()
    {
        var save = Loc.Current;
        try
        {
            Loc.Set(Lang.Zh);
            Assert.True(Loc.IsZh);
            Assert.Equal("直线", Loc.T("Line"));
            Assert.NotEqual("Layers", Loc.T("Layers"));
            Assert.Equal("SomeLayer", Loc.T("SomeLayer"));
            Assert.Equal("", Loc.T(""));
        }
        finally
        {
            Loc.Set(save);
        }
    }

    [Fact]
    public void FormatsTemplatesWithTranslatedText()
    {
        var save = Loc.Current;
        try
        {
            Loc.Set(Lang.Zh);
            Assert.Equal("已打开 a.dwg (3 个对象)", Loc.F("Opened {0} ({1:N0} objects)", "a.dwg", 3));
            // The Chinese template drops the English plural slot; the extra
            // argument is ignored by string.Format.
            Assert.Equal("已删除 2 个对象", Loc.F("{0} object{1} erased", 2, "s"));
            Assert.Equal("已删除 1 个对象", Loc.F("{0} object{1} erased", 1, ""));
        }
        finally
        {
            Loc.Set(save);
        }
    }

    [Fact]
    public void ChangedFiresOncePerActualSwitch()
    {
        var save = Loc.Current;
        try
        {
            Loc.Set(Lang.En);
            var fired = 0;
            void OnChanged() => fired++;
            Loc.Changed += OnChanged;
            try
            {
                Loc.Set(Lang.En);
                Assert.Equal(0, fired);
                Loc.Set(Lang.Zh);
                Assert.Equal(1, fired);
                Loc.Set(Lang.Zh);
                Assert.Equal(1, fired);
                Loc.Set(Lang.En);
                Assert.Equal(2, fired);
            }
            finally
            {
                Loc.Changed -= OnChanged;
            }
        }
        finally
        {
            Loc.Set(save);
        }
    }
}
