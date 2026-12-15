// Ported from reference/everything/src/parametric/src/platform/opfs-writer.ts (AGPL-3.0-only).
// Writes files to the browser's private storage (OPFS) for browsers whose
// pages cannot write there themselves: Safari before 26 has no
// createWritable(), only the synchronous access handles of a worker.
// (The worker onmessage glue is browser-only; the native file layer replaces it.)

namespace BkCad.Parametric.Platform;

public interface ISyncAccessHandle
{
    ValueTask<long> GetSize();
    ValueTask Truncate(long size);
    ValueTask<int> Write(ReadOnlyMemory<byte> data, long at);
    ValueTask Flush();
    ValueTask Close();
}

public static class OpfsWriter
{
    /// <summary>
    /// Replaces the file's contents. The room for the new contents is taken
    /// before the old ones are touched, so a full disk fails the write and leaves
    /// the file as it was, instead of emptied or cut short.
    /// </summary>
    public static async Task WriteAll(ISyncAccessHandle handle, byte[] data)
    {
        if (data.Length > await handle.GetSize()) await handle.Truncate(data.Length);
        for (var at = 0; at < data.Length;)
        {
            var n = await handle.Write(data.AsMemory(at), at);
            if (!(n > 0)) throw new Exception("The file could not be written.");
            at += n;
        }
        await handle.Truncate(data.Length);
        await handle.Flush();
    }
}
