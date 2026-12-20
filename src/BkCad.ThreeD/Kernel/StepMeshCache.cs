using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using BkCad.Core;

namespace BkCad.ThreeD.Kernel;

internal static class StepMeshCache
{
    internal sealed record Entry(string Id, int FaceCount, int EdgeCount, MeshData Mesh, byte[] Colors);
    private const long MaxFile = 512L << 20;
    private const long MaxTotal = 2L << 30;
    private const int Chunk = 128 * 1024;

    private static byte[] Digest(Stream stream, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Chunk];
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
        }
        return hash.GetHashAndReset();
    }

    internal static string SourcePrefix(Stream source, string directory, CancellationToken cancel) =>
        Path.Combine(directory, Convert.ToHexString(Digest(source, cancel)));

    internal static string Key(string prefix, double quality, Quat q, Vec3 p, double scale)
    {
        var settings = FormattableString.Invariant($"{typeof(StepMeshCache).Module.ModuleVersionId:N}:{quality:R}:{q.X:R}:{q.Y:R}:{q.Z:R}:{q.W:R}:{p.X:R}:{p.Y:R}:{p.Z:R}:{scale:R}");
        return prefix + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings))) + ".bkmesh";
    }

    internal static AssemblyModel.DisplayPreview? Preview(Entry[] entries, CancellationToken cancel)
    {
        if (entries.All(e => e.Mesh.Indices.Length == 0)) return null;
        var colors = new byte[entries.Sum(e => e.Colors.Length)];
        var mesh = new MeshData
        {
            Positions = new float[entries.Sum(e => e.Mesh.Positions.Length)],
            Normals = new float[entries.Sum(e => e.Mesh.Normals.Length)],
            VertexFace = new float[entries.Sum(e => e.Mesh.VertexFace.Length)],
            Indices = new uint[entries.Sum(e => e.Mesh.Indices.Length)],
            EdgePositions = new float[entries.Sum(e => e.Mesh.EdgePositions.Length)],
            EdgeIds = new float[entries.Sum(e => e.Mesh.EdgeIds.Length)],
            EdgePull = new float[entries.Sum(e => e.EdgeCount)],
            ChordTolerance = entries.Max(e => e.Mesh.ChordTolerance),
        };
        int vertex = 0, index = 0, endpoint = 0, face = 0, edge = 0;
        foreach (var entry in entries)
        {
            cancel.ThrowIfCancellationRequested();
            var part = entry.Mesh;
            part.Positions.CopyTo(mesh.Positions, vertex * 3);
            part.Normals.CopyTo(mesh.Normals, vertex * 3);
            part.EdgePositions.CopyTo(mesh.EdgePositions, endpoint * 3);
            part.EdgePull.CopyTo(mesh.EdgePull, edge);
            entry.Colors.CopyTo(colors, face * 4);
            foreach (var i in part.Indices) mesh.Indices[index++] = i + (uint)vertex;
            foreach (var f in part.VertexFace) mesh.VertexFace[vertex++] = f + face;
            foreach (var e in part.EdgeIds) mesh.EdgeIds[endpoint++] = e + edge;
            face += entry.FaceCount;
            edge += entry.EdgeCount;
        }
        return new AssemblyModel.DisplayPreview(mesh, colors, edge);
    }

    internal static Entry[]? Read(string path, int? expectedCount, CancellationToken cancel)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, Chunk);
            if (file.Length is < 36 or > MaxFile) return null;
            using var reader = new BinaryReader(file);
            var expected = reader.ReadBytes(32);
            if (!expected.AsSpan().SequenceEqual(Digest(file, cancel))) return null;
            file.Position = 32;
            if (reader.ReadString() != Path.GetFileName(path)) return null;
            var count = reader.ReadInt32();
            if (count <= 0 || count > file.Length / 53 || (expectedCount.HasValue && count != expectedCount)) return null;
            var entries = new Entry[count];
            for (var i = 0; i < count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var id = reader.ReadString();
                var faces = reader.ReadInt32();
                var edges = reader.ReadInt32();
                var colors = ReadArray<byte>();
                if (colors.Length != 4L * faces) return null;
                var mesh = new MeshData
                {
                    ChordTolerance = reader.ReadDouble(),
                    Positions = ReadArray<float>(), Normals = ReadArray<float>(), Indices = ReadArray<uint>(),
                    VertexFace = ReadArray<float>(), EdgePositions = ReadArray<float>(), EdgeIds = ReadArray<float>(),
                    Vertices = ReadArray<float>(), EdgePull = ReadArray<float>(),
                };
                if (faces < 0 || edges < 0 || !double.IsFinite(mesh.ChordTolerance) || mesh.ChordTolerance < 0 ||
                    mesh.Positions.Length != mesh.Normals.Length || mesh.Positions.Length != mesh.VertexFace.Length * 3 ||
                    mesh.Indices.Length % 3 != 0 || mesh.EdgePositions.Length % 6 != 0 || mesh.Vertices.Length % 3 != 0 ||
                    mesh.EdgePositions.Length != mesh.EdgeIds.Length * 3 || mesh.EdgePull.Length != edges) return null;
                foreach (var index in mesh.Indices) if (index >= mesh.VertexFace.Length) return null;
                foreach (var face in mesh.VertexFace) if (!(face >= 0 && face < faces && face == (int)face)) return null;
                foreach (var edge in mesh.EdgeIds) if (!(edge >= 0 && edge < edges && edge == (int)edge)) return null;
                entries[i] = new Entry(id, faces, edges, mesh, colors);
            }
            return file.Position == file.Length ? entries : null;

            T[] ReadArray<T>() where T : unmanaged
            {
                cancel.ThrowIfCancellationRequested();
                var length = reader.ReadInt32();
                if (length < 0 || length > (file.Length - file.Position) / Marshal.SizeOf<T>()) throw new InvalidDataException();
                var values = GC.AllocateUninitializedArray<T>(length);
                file.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
                return values;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return null;
        }
    }

    internal static void Write(string path, Entry[] entries, CancellationToken cancel)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, Chunk))
            {
                file.Position = 32;
                using var writer = new BinaryWriter(file);
                writer.Write(Path.GetFileName(path));
                writer.Write(entries.Length);
                foreach (var entry in entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    writer.Write(entry.Id);
                    writer.Write(entry.FaceCount);
                    writer.Write(entry.EdgeCount);
                    WriteArray(entry.Colors);
                    var m = entry.Mesh;
                    writer.Write(m.ChordTolerance);
                    WriteArray(m.Positions); WriteArray(m.Normals); WriteArray(m.Indices); WriteArray(m.VertexFace);
                    WriteArray(m.EdgePositions); WriteArray(m.EdgeIds); WriteArray(m.Vertices); WriteArray(m.EdgePull);
                }
                writer.Flush();
                file.Position = 32;
                var digest = Digest(file, cancel);
                file.Position = 0;
                file.Write(digest);

                void WriteArray<T>(T[] values) where T : unmanaged
                {
                    cancel.ThrowIfCancellationRequested();
                    var bytes = MemoryMarshal.AsBytes(values.AsSpan());
                    if (file.Position + 4 + bytes.Length > MaxFile) throw new InvalidDataException();
                    writer.Write(values.Length);
                    file.Write(bytes);
                }
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
            long retained = 0;
            foreach (var item in new DirectoryInfo(directory).EnumerateFiles("*.bkmesh").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                if (item.Name.Length != 136 || item.Name[64] != '-') continue;
                retained += item.Length;
                if (retained > MaxTotal) item.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Diagnostics.Report("3D STEP mesh cache write skipped", e);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diagnostics.Report("3D STEP cache cleanup", e); }
        }
    }
}
