// Ported from reference/everything/src/parametric/src/model/ids.ts (AGPL-3.0-only).

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace BkCad.Parametric.Model;

public static class Ids
{
    /// <summary>Allocates and reserves an identifier independently of the wall clock.</summary>
    public static string UniqueId(string prefix, ISet<string> used)
    {
        string id;
        do
        {
            Span<byte> b = stackalloc byte[16];
            RandomNumberGenerator.Fill(b);
            var a = BinaryPrimitives.ReadUInt32BigEndian(b[..4]);
            var c = BinaryPrimitives.ReadUInt32BigEndian(b[4..8]);
            var d = BinaryPrimitives.ReadUInt32BigEndian(b[8..12]);
            var e = BinaryPrimitives.ReadUInt32BigEndian(b[12..16]);
            id = $"{prefix}{a}-{c}-{d}-{e}";
        } while (used.Contains(id));
        used.Add(id);
        return id;
    }
}
