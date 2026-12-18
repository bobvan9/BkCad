using System.Text.Json;
using BkCad.App.Mail;

namespace BkCad.Mail.Tests;

public sealed class MailKvStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bkcad_mail_tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string FilePath => Path.Combine(_dir, "kv.json");

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static Dictionary<string, object?> Dict(object result) => (Dictionary<string, object?>)result;

    private static List<Dictionary<string, object?>> Items(object result) =>
        (List<Dictionary<string, object?>>)Dict(result)["items"]!;

    [Fact]
    public void SetGetDelAndPersist()
    {
        var kv = new MailKvStore(FilePath);
        Assert.Null(kv.Get("flag:1"));
        kv.Set("flag:1", Json("true"));
        kv.Set("flag:1", Json("\"starred\""));
        Assert.Equal("starred", kv.Get("flag:1")!.Value.GetString());

        var again = new MailKvStore(FilePath);
        Assert.Equal("starred", again.Get("flag:1")!.Value.GetString());
        again.Del("flag:1");
        Assert.Null(again.Get("flag:1"));
        Assert.Null(new MailKvStore(FilePath).Get("flag:1"));
    }

    [Fact]
    public void ListPrefixAndGlob()
    {
        var kv = new MailKvStore(FilePath);
        kv.Set("snooze:b", Json("2"));
        kv.Set("snooze:a", Json("1"));
        kv.Set("snoozed:x", Json("0"));
        kv.Set("other", Json("{}"));

        var prefix = Items(kv.List("snooze:", false, null, null));
        Assert.Equal(new[] { "snooze:a", "snooze:b" }, prefix.Select(i => (string)i["key"]!).ToArray());
        Assert.False(prefix[0].ContainsKey("value"));

        var withValues = Items(kv.List("snooze:*", true, null, null));
        Assert.Equal("1", withValues[0]["value"]!.ToString());

        var glob = Items(kv.List("*e:a", false, null, null));
        Assert.Equal(new[] { "snooze:a" }, glob.Select(i => (string)i["key"]!).ToArray());

        Assert.Empty(Items(kv.List("nope", false, null, null)));
        Assert.Equal(4, Items(kv.List(null, false, null, null)).Count);
    }

    [Fact]
    public void ListPagesWithCursor()
    {
        var kv = new MailKvStore(FilePath);
        for (var i = 0; i < 5; i++) kv.Set($"k:{i}", Json(i.ToString()));

        var first = Dict(kv.List("k:", false, 2, null));
        Assert.Equal(2, ((List<Dictionary<string, object?>>)first["items"]!).Count);
        Assert.Equal("2", first["cursor"]);

        var second = Dict(kv.List("k:", false, 2, "2"));
        Assert.Equal("k:2", ((List<Dictionary<string, object?>>)second["items"]!)[0]["key"]);
        Assert.Equal("4", second["cursor"]);

        var third = Dict(kv.List("k:", false, 2, "4"));
        Assert.Single((List<Dictionary<string, object?>>)third["items"]!);
        Assert.Null(third["cursor"]);
    }

    [Fact]
    public void DamagedFileStartsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{not json");
        var kv = new MailKvStore(FilePath);
        Assert.Null(kv.Get("x"));
        kv.Set("x", Json("1"));
        Assert.Equal("1", new MailKvStore(FilePath).Get("x")!.Value.GetRawText());
    }
}
