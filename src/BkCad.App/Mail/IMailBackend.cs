// What the mail session needs from a mail server, and the shapes it passes
// back and forth. ImapMailBackend is the real one; tests use an in-memory
// implementation.

namespace BkCad.App.Mail;

/// <summary>An error the bridge can describe to the web app.</summary>
/// <remarks>
/// <see cref="Code"/> is set only for domain errors the app distinguishes
/// (a missing file or folder). Connection and sign-in failures leave it null,
/// which the app treats as "the mailbox could not be reached", never as "the
/// folder is empty".
/// </remarks>
internal sealed class MailBackendException : Exception
{
    public string? Code { get; }

    public MailBackendException(string message, string? code = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }

    public static MailBackendException NotFound(string message, Exception? inner = null) => new(message, "not_found", inner);
}

/// <summary>One custom folder on the mail server (a folder that is not one of the built-in boxes).</summary>
internal sealed record MailFolderInfo(string Box, string Name, string Path, int Depth);

/// <summary>One message summarised from the server.</summary>
internal sealed record MailFetched(uint Uid, string Key, long Size, long DateMs, string Subject);

/// <summary>What changed in a folder since the index last looked.</summary>
internal sealed class MailBoxDelta
{
    /// <summary>The folder does not exist on the server.</summary>
    public bool Missing;
    public string Folder = "";
    public uint UidValidity;
    /// <summary>
    /// The folder was never synced, or its path/UIDVALIDITY changed:
    /// <see cref="Added"/> holds the newest messages of the whole folder.
    /// </summary>
    public bool Reset;
    public List<MailFetched> Added = new();
    public List<uint> Removed = new();
    /// <summary>
    /// Highest UID the server reported for the folder (0 when the folder was
    /// empty or missing). Later syncs only fetch UIDs above this watermark, so
    /// messages deleted locally by the size limit are not downloaded again.
    /// </summary>
    public uint HighWaterUid;
}

/// <summary>The newest messages of a folder by arrival order (IMAP UIDs grow with arrival).</summary>
internal static class MailRecentWindow
{
    public static HashSet<uint> Pick(IReadOnlyCollection<uint> serverUids, int limit)
    {
        var take = Math.Clamp(limit, 1, int.MaxValue);
        if (take >= serverUids.Count) return new HashSet<uint>(serverUids);
        var sorted = serverUids.ToArray();
        Array.Sort(sorted);
        var window = new HashSet<uint>();
        for (var i = sorted.Length - take; i < sorted.Length; i++) window.Add(sorted[i]);
        return window;
    }
}

internal interface IMailBackend : IAsyncDisposable
{
    /// <summary>
    /// Lists what changed in a folder since the index last synced it.
    /// <paramref name="folder"/>, <paramref name="uidValidity"/> and
    /// <paramref name="initialized"/> are what the index recorded (null/0/false
    /// for a folder it has never synced). On a reset the newest configured
    /// messages of the folder are returned; otherwise only UIDs above
    /// <paramref name="highWaterUid"/> that are not in <paramref name="knownUids"/>
    /// are returned, and UIDs in <paramref name="knownUids"/> that vanished
    /// from the server are listed in <see cref="MailBoxDelta.Removed"/>.
    /// <paramref name="knownUids"/> only holds messages currently kept on this
    /// computer, so the backend does not use it to decide what is "new" above
    /// the watermark except to avoid duplicates.
    /// </summary>
    Task<MailBoxDelta> SyncBoxAsync(string box, string? folder, uint uidValidity, bool initialized,
        uint highWaterUid, IReadOnlyCollection<uint> knownUids, CancellationToken ct);

    /// <summary>
    /// Streams the whole raw message into <paramref name="destination"/>. The
    /// destination must be seekable so a transient retry can restart it.
    /// </summary>
    Task DownloadAsync(string box, uint uid, Stream destination, CancellationToken ct);

    /// <summary>Adds a raw RFC 822 message to the folder; returns its UID, or 0 when the server does not say.</summary>
    Task<uint> AppendAsync(string box, byte[] raw, DateTimeOffset date, string key, CancellationToken ct);

    /// <summary>Moves a message to another folder; returns its new UID, or 0 when the server does not say.</summary>
    Task<uint> MoveAsync(string fromBox, uint uid, string toBox, CancellationToken ct);

    /// <summary>
    /// Lists the custom folders on the server. There is deliberately no way to
    /// delete a message through this interface: BkCad never removes mail from
    /// the server.
    /// </summary>
    Task<IReadOnlyList<MailFolderInfo>> ListFoldersAsync(CancellationToken ct);

    /// <summary>Makes sure the folder for a box exists (creating it when needed); returns its full name.</summary>
    Task<string> EnsureFolderAsync(string box, CancellationToken ct);

    /// <summary>
    /// Sets or clears a flag on the mail server itself. That flag, not a file on
    /// this computer, is what makes the same message read, starred or answered
    /// on every machine the account is open on.
    /// </summary>
    Task SetFlagAsync(string box, uint uid, MailFlag flag, bool on, CancellationToken ct);

    /// <summary>The UIDs the folder's server already carries the flag on.</summary>
    Task<IReadOnlyCollection<uint>> UidsWithFlagAsync(string box, MailFlag flag, CancellationToken ct);
}

/// <summary>
/// A per-message state the server keeps for the whole account (IMAP's
/// \Seen, \Flagged and \Answered), rather than this computer keeping it.
/// </summary>
internal enum MailFlag
{
    Seen,
    Starred,
    Answered,
}
