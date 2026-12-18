using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailTextTests
{
    [Theory]
    [InlineData("²úÆ·¼ìÑéÍ³¼Æ±í", "产品检验统计表")]
    [InlineData("Re: 20261216-A3149 ¼ÓÄÃ´óCADPJEFF-PO-15511", "Re: 20261216-A3149 加拿大CADPJEFF-PO-15511")]
    [InlineData("Æ·ÖÊ²¿£¨²úÆ·¼ìÑéÍ³¼Æ±í£©", "品质部（产品检验统计表）")]
    [InlineData("产品检验", "产品检验")]
    [InlineData("Résumé", "Résumé")]
    [InlineData("café", "café")]
    [InlineData("Plain ASCII", "Plain ASCII")]
    [InlineData("", "")]
    public void RepairsLatin1Gbk(string input, string expected)
    {
        Assert.Equal(expected, MailText.RepairLatin1Gbk(input));
    }

    [Fact]
    public void RepairsOnlyTheLatin1RunsOfAMixedSubject()
    {
        Assert.Equal("回复 加拿大 done", MailText.RepairLatin1Gbk("回复 ¼ÓÄÃ´ó done"));
    }
}
