// Ported from reference/everything/src/parametric/tests/opfs-writer.test.ts (AGPL-3.0-only).
// Whole-file writes through an OPFS sync access handle: exact replacement, and
// old contents kept when the disk has no room.

using System.Text;
using BkCad.Parametric.Platform;

namespace BkCad.Parametric.Tests;

public class OpfsWriterTests
{
    private sealed class QuotaExceeded : Exception
    {
        public string Name => "QuotaExceededError";
        public QuotaExceeded() : base("The quota has been exceeded.") { }
    }

    /// <summary>A file on a disk with room for <paramref name="capacity"/> bytes.</summary>
    private sealed class FakeFile
    {
        private byte[] data;
        private readonly int capacity;

        public FakeFile(string contents, int capacity)
        {
            data = Encoding.UTF8.GetBytes(contents);
            this.capacity = capacity;
        }

        public string Text => Encoding.UTF8.GetString(data);

        public ISyncAccessHandle Handle => new FakeHandle(this);

        private sealed class FakeHandle : ISyncAccessHandle
        {
            private readonly FakeFile f;
            public FakeHandle(FakeFile f) => this.f = f;

            public ValueTask<long> GetSize() => ValueTask.FromResult((long)f.data.Length);

            public ValueTask Truncate(long size)
            {
                if (size > f.capacity) throw new QuotaExceeded();
                var next = new byte[size];
                Array.Copy(f.data, 0, next, 0, Math.Min(f.data.Length, (int)size));
                f.data = next;
                return ValueTask.CompletedTask;
            }

            public ValueTask<int> Write(ReadOnlyMemory<byte> chunk, long at)
            {
                if (at + chunk.Length > f.capacity) throw new QuotaExceeded();
                if (at + chunk.Length > f.data.Length) Truncate(at + chunk.Length);
                chunk.Span.CopyTo(f.data.AsSpan((int)at));
                return ValueTask.FromResult(chunk.Length);
            }

            public ValueTask Flush() => ValueTask.CompletedTask;
            public ValueTask Close() => ValueTask.CompletedTask;
        }
    }

    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public async Task ReplacesLongerAndShorterContentsExactly()
    {
        var f = new FakeFile("the old contents", 1000);
        await OpfsWriter.WriteAll(f.Handle, Bytes("new"));
        Assert.Equal("new", f.Text);
        await OpfsWriter.WriteAll(f.Handle, Bytes("a longer new text than before"));
        Assert.Equal("a longer new text than before", f.Text);
    }

    [Fact]
    public async Task KeepsTheOldContentsWhenTheDiskHasNoRoomForTheNewOnes()
    {
        var f = new FakeFile("saved part", 20);
        var err = await Assert.ThrowsAsync<QuotaExceeded>(() => OpfsWriter.WriteAll(f.Handle, Bytes("a part too large for the room left")));
        Assert.Equal("QuotaExceededError", err.Name);
        Assert.Equal("saved part", f.Text);
    }
}
