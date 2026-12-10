using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Import;

/// <summary>Reads binary and ASCII STL. Every "solid ... endsolid" block of an ASCII file is one object.</summary>
internal static class StlReader
{
    public static ReaderResult Read(string path, ImportOptions options)
    {
        float scale = ImportUtil.ScaleFor(options, 1f);
        string file = Path.GetFileName(path);
        byte[] data = File.ReadAllBytes(path);

        if (data.Length >= 84)
        {
            uint count = BitConverter.ToUInt32(data, 80);
            if (84L + 50L * count == data.Length)
                return ReadBinary(data, count, scale, file);
        }

        string text = Encoding.UTF8.GetString(data);
        if (text.Contains("facet", StringComparison.OrdinalIgnoreCase))
            return ReadAscii(path, scale, file);

        // Neither layout matches exactly. A binary file with trailing padding is still readable.
        if (data.Length >= 84)
        {
            uint count = BitConverter.ToUInt32(data, 80);
            if (84L + 50L * count <= data.Length)
                return ReadBinary(data, count, scale, file);
        }

        throw new ImportException($"\"{file}\" is not a readable STL file. It is neither binary STL (the size does not match its triangle count) nor ASCII STL (no \"facet\" lines). The file may be truncated or damaged; export it again from SolidCraft.");
    }

    private static ReaderResult ReadBinary(byte[] data, uint count, float scale, string file)
    {
        if (count > int.MaxValue / 3)
            throw new ImportException($"\"{file}\" claims {count} triangles, which is too many to import.");

        int n = (int)count;
        var vertices = new Vector3[n * 3];
        var indices = new int[n * 3];
        int p = 84;
        for (int t = 0; t < n; t++)
        {
            p += 12; // stored normal: ignored, the winding gives the orientation
            for (int k = 0; k < 3; k++)
            {
                float x = BitConverter.ToSingle(data, p);
                float y = BitConverter.ToSingle(data, p + 4);
                float z = BitConverter.ToSingle(data, p + 8);
                vertices[t * 3 + k] = new Vector3(x, y, z) * scale;
                indices[t * 3 + k] = t * 3 + k;
                p += 12;
            }
            p += 2; // attribute byte count
        }

        var result = new ReaderResult { Format = "STL (binary)" };
        result.Objects.Add(new RawObject { Name = "", Mesh = new MeshData(vertices, indices) });
        return result;
    }

    private static ReaderResult ReadAscii(string path, float scale, string file)
    {
        var result = new ReaderResult { Format = "STL (ASCII)" };
        var vertices = new List<Vector3>();
        string name = "";
        bool open = false;
        int lineNo = 0;

        void Close()
        {
            if (open && vertices.Count > 0)
            {
                if (vertices.Count % 3 != 0)
                    throw new ImportException($"\"{file}\" has a facet that does not have three vertices (near line {lineNo}). The file is damaged; export it again.");

                var indices = new int[vertices.Count];
                for (int i = 0; i < indices.Length; i++) indices[i] = i;
                result.Objects.Add(new RawObject { Name = name, Mesh = new MeshData(vertices.ToArray(), indices) });
            }
            vertices.Clear();
            open = false;
        }

        foreach (string raw in File.ReadLines(path))
        {
            lineNo++;
            string[] tok = ImportUtil.Tokens(raw);
            if (tok.Length == 0) continue;

            if (tok[0].Equals("solid", StringComparison.OrdinalIgnoreCase))
            {
                Close();
                string t = raw.Trim();
                name = t.Length > 5 ? t.Substring(5).Trim() : "";
                open = true;
            }
            else if (tok[0].Equals("endsolid", StringComparison.OrdinalIgnoreCase))
            {
                Close();
            }
            else if (tok[0].Equals("vertex", StringComparison.OrdinalIgnoreCase))
            {
                if (tok.Length < 4)
                    throw new ImportException($"\"{file}\", line {lineNo}: a vertex line needs three coordinates.");
                string where = $"\"{file}\", line {lineNo}";
                vertices.Add(new Vector3(
                    ImportUtil.Float(tok[1], where),
                    ImportUtil.Float(tok[2], where),
                    ImportUtil.Float(tok[3], where)) * scale);
                if (!open)
                {
                    // Some exporters omit "solid" and "endsolid".
                    open = true;
                    name = "";
                }
            }
        }
        Close();

        if (result.Objects.Count == 0)
            throw new ImportException($"\"{file}\" contains no triangles.");

        return result;
    }
}
