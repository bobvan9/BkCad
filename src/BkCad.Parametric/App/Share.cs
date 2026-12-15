// Ported from reference/everything/src/parametric/src/app/share.ts (AGPL-3.0-only).
// Sharing a cloud part with other Puter users. Sharing is per file: the other
// person opens it from "Shared with me" in the Open dialog; with edit access
// their saves update the same file.
// (The Share dialog's form lives in the WinForms UI layer; the data part is here.)

using BkCad.Parametric.Platform;

namespace BkCad.Parametric.App;

public sealed class ShareRecipient
{
    public string? Email { get; set; }
    public string? Username { get; set; }
}

public sealed class ShareResult
{
    public bool? IsNew { get; set; }
}

public sealed class ShareRevoke
{
    public int Revoked { get; set; }
}

public sealed class ShareTeam
{
    public string? Name { get; set; }
    public string? Handle { get; set; }
}

public sealed class ShareHolder
{
    public string? Username { get; set; }
    public string? Email { get; set; }
}

public sealed class ShareRecord
{
    /// <summary>A username, a <see cref="ShareHolder"/>, or null.</summary>
    public object? Holder { get; set; }
    public string? RecipientEmail { get; set; }
    public string Mode { get; set; } = "";
    public bool? Pending { get; set; }
    public string? InheritedFrom { get; set; }
    /// <summary>A share with a team, which has no holder.</summary>
    public ShareTeam? HolderTeam { get; set; }
    /// <summary>A share with every signed-in account that has the link.</summary>
    public bool? Anyone { get; set; }
}

public sealed class SharedItem
{
    public string? Name { get; set; }
    public string? Path { get; set; }
    public double? Size { get; set; }
    public bool? IsDir { get; set; }
    public double? Modified { get; set; }
    public string? Mode { get; set; }
    /// <summary>A username string or a <see cref="ShareHolder"/>.</summary>
    public object? Owner { get; set; }
}

public sealed class SharedListPage
{
    public List<SharedItem> Items { get; set; } = new();
    public string? Cursor { get; set; }
}

public sealed class SharedListOptions
{
    public string? Cursor { get; set; }
    public int? Limit { get; set; }
}

public sealed class SharedPart
{
    public string Name { get; set; } = "";
    public PartLocation Location { get; set; } = new();
    public double Modified { get; set; }
    /// <summary>Checked before a too large part is downloaded.</summary>
    public double? Size { get; set; }
    public string Owner { get; set; } = "";
    public string Mode { get; set; } = "read";
}

public static class Share
{
    /// <summary>Parts other people shared with the current user (all pages); throws when none could be read.</summary>
    public static async Task<List<SharedPart>> SharedWithMe()
    {
        var fs = Puter.Sdk()?.Fs;
        if (!Puter.CloudAvailable() || fs?.ListShared == null) return new List<SharedPart>();
        var outp = new List<SharedPart>();
        string? cursor = null;
        try
        {
            // Pages can come back short; keep going until there is no cursor.
            for (var page = 0; page < 50; page++)
            {
                var res = await fs.ListShared(new SharedListOptions { Cursor = cursor, Limit = 100 });
                if (res?.Items != null)
                {
                    foreach (var i in res.Items)
                    {
                        // One unnamed or pathless row must not hide every other shared part.
                        if (i?.Path is not string path || path.Length == 0) continue;
                        var name = !string.IsNullOrEmpty(i.Name) ? i.Name! : path.Split('/').Last();
                        if (i.IsDir == true || !Files.IsPartFile(name)) continue;
                        outp.Add(new SharedPart
                        {
                            Name = name[..^Files.EXT.Length],
                            Location = PartLocation.Cloud(path),
                            Modified = Puter.ToMs(i.Modified),
                            // Checked before a too large part is downloaded.
                            Size = i.Size,
                            Owner = i.Owner is string owner ? owner : (i.Owner as ShareHolder)?.Username ?? "",
                            Mode = i.Mode ?? "read",
                        });
                    }
                }
                cursor = res?.Cursor;
                if (string.IsNullOrEmpty(cursor)) break;
            }
        }
        catch
        {
            // Later pages failing still leaves the ones read; nothing read is an error to show.
            if (outp.Count == 0) throw;
        }
        return outp;
    }
}
