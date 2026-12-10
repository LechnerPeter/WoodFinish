using System;
using System.IO;
using Godot;

namespace WoodFinish.Geometry;

/// <summary>
/// Compact binary storage of a part mesh inside a project folder ("parts/p001.mesh"), so a project
/// opens without the original CAD file.
///
/// File layout (little endian): 4 ASCII bytes "WFM1", int32 vertex count, int32 index count,
/// then vertex count × 3 float32 (x, y, z), then index count × int32.
/// </summary>
public static class MeshIO
{
    private const int HeaderSize = 12;

    /// <summary>Writes the mesh, creating the directory when needed. Overwrites an existing file.</summary>
    public static void Save(string path, MeshData mesh)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A file path is required.", nameof(path));
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));

        Vector3[] verts = mesh.Vertices;
        int[] idx = mesh.Indices;
        for (int i = 0; i < idx.Length; i++)
        {
            if (idx[i] < 0 || idx[i] >= verts.Length)
                throw new ArgumentException($"The mesh refers to vertex {idx[i]}, but it only has {verts.Length} vertices.", nameof(mesh));
        }

        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // Write next to the target first, then move over it, so a crash never leaves a half-written mesh.
        string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None, 1 << 16))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((byte)'W');
                w.Write((byte)'F');
                w.Write((byte)'M');
                w.Write((byte)'1');
                w.Write(verts.Length);
                w.Write(idx.Length);
                for (int i = 0; i < verts.Length; i++)
                {
                    w.Write(verts[i].X);
                    w.Write(verts[i].Y);
                    w.Write(verts[i].Z);
                }
                for (int i = 0; i < idx.Length; i++) w.Write(idx[i]);
                w.Flush();
            }
            File.Move(tmp, full, true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort cleanup */ }
            throw;
        }
    }

    /// <summary>
    /// Reads a mesh written by <see cref="Save"/>. Throws <see cref="System.IO.InvalidDataException"/>
    /// with a readable message when the file is not a WoodFinish mesh or is truncated.
    /// </summary>
    public static MeshData Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A file path is required.", nameof(path));

        using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, 1 << 16);
        long length = fs.Length;
        string name = Path.GetFileName(path);
        if (length < HeaderSize)
            throw new InvalidDataException($"'{name}' is too short to be a WoodFinish mesh file.");

        using var r = new BinaryReader(fs);
        byte[] magic = r.ReadBytes(4);
        if (magic.Length != 4 || magic[0] != (byte)'W' || magic[1] != (byte)'F' || magic[2] != (byte)'M' || magic[3] != (byte)'1')
            throw new InvalidDataException($"'{name}' is not a WoodFinish mesh file (wrong file signature).");

        int vertexCount = r.ReadInt32();
        int indexCount = r.ReadInt32();
        if (vertexCount < 0 || indexCount < 0)
            throw new InvalidDataException($"'{name}' is damaged (negative vertex or index count).");
        if (indexCount % 3 != 0)
            throw new InvalidDataException($"'{name}' is damaged (index count {indexCount} is not a multiple of 3).");

        long expected = HeaderSize + 12L * vertexCount + 4L * indexCount;
        if (length != expected)
        {
            throw new InvalidDataException(length < expected
                ? $"'{name}' is truncated: {length} bytes found, {expected} expected."
                : $"'{name}' is damaged: {length} bytes found, {expected} expected.");
        }

        var verts = new Vector3[vertexCount];
        for (int i = 0; i < verts.Length; i++)
        {
            float x = r.ReadSingle();
            float y = r.ReadSingle();
            float z = r.ReadSingle();
            verts[i] = new Vector3(x, y, z);
        }

        var idx = new int[indexCount];
        for (int i = 0; i < idx.Length; i++)
        {
            int v = r.ReadInt32();
            if (v < 0 || v >= vertexCount)
                throw new InvalidDataException($"'{name}' is damaged (index {v} is outside the {vertexCount} vertices).");
            idx[i] = v;
        }
        return new MeshData(verts, idx);
    }
}
