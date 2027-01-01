// The avatar shown in the title bar for the signed-in ERP account: the picture
// the ERP points at when one is available, otherwise the account's initial on a
// tinted disc. Images are downloaded once per URL and cached for the session.

using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.Http;
using BkCad.App.Chrome;
using BkCad.App.Ui;
using BkCad.Editor;

namespace BkCad.App.Account;

internal static class AccountAvatar
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Image> Images = new();
    private static readonly HashSet<string> Pending = new();

    /// <summary>Raised on a worker thread once a newly downloaded avatar is ready to paint.</summary>
    public static event Action? Arrived;

    public static void Paint(UiGraphics g, RectangleF r, string url, string caption)
    {
        var t = ThemeManager.Active;
        var image = ImageFor(url);
        var state = g.Save();
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(r);
            g.SetClip(path);
            if (image != null)
            {
                g.DrawImage(image, r);
            }
            else
            {
                ChromeStyle.Fill(g, r, 0, t.BorderStrong);
                string initial = InitialOf(caption);
                if (initial.Length > 0)
                {
                    ChromeStyle.Text(g, initial, ChromeStyle.Ui(11, bold: true), t.Fg, r,
                        StringAlignment.Center);
                }
            }
        }
        g.Restore(state);
        ChromeStyle.Stroke(g, r, 0, t.BorderStrong);
    }

    private static string InitialOf(string caption)
    {
        foreach (char c in caption ?? "")
        {
            if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        }
        return "";
    }

    private static Image? ImageFor(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        lock (Gate)
        {
            if (Images.TryGetValue(url, out var cached)) return cached;
            if (!Pending.Add(url)) return null;
        }
        _ = DownloadAsync(url);
        return null;
    }

    private static async Task DownloadAsync(string url)
    {
        try
        {
            byte[]? bytes = await ErpAuthClient.Shared.FetchAvatarAsync(url).ConfigureAwait(false);
            if (bytes is { Length: > 0 })
            {
                using var stream = new MemoryStream(bytes);
                var image = Image.FromStream(stream);
                lock (Gate)
                {
                    Images[url] = image;
                    // Every profile refresh hands out a new signed link, so cap the cache instead of
                    // keeping one picture per URL. Entries are dropped without disposing: the UI may
                    // be drawing one of them right now, and the finalizer releases the native buffer.
                    while (Images.Count > 8)
                    {
                        string stale = Images.Keys.First(k => !string.Equals(k, url, StringComparison.Ordinal));
                        Images.Remove(stale);
                    }
                }
                Arrived?.Invoke();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or OutOfMemoryException)
        {
            AppLog.Warn("Account: the avatar image could not be decoded.", ex);
        }
        finally
        {
            lock (Gate) Pending.Remove(url);
        }
    }
}
