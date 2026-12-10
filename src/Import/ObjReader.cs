using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Import;

/// <summary>
/// Reads Wavefront OBJ. "o NAME" starts an object; when the file has no "o" lines, "g NAME" does.
/// Faces are fan-triangulated. Vertex indices are global, so each object gets its own compact vertex array.
/// </summary>
internal static class ObjReader
{
    public static ReaderResult Read(string path, ImportOptions options)
    {
        float scale = ImportUtil.ScaleFor(options, 1f);
        string file = Path.GetFileName(path);

        bool hasObjectLines = false;
        foreach (string line in File.ReadLines(path))
        {
            string[] tok = ImportUtil.Tokens(line);
            if (tok.Length > 0 && tok[0] == "o")
            {
                hasObjectLines = true;
                break;
            }
        }

        var vertices = new List<Vector3>(); // global list, already in mm
        var groups = new List<Group>();
        Group? current = null;
        int lineNo = 0;

        foreach (string line in File.ReadLines(path))
        {
            lineNo++;
            string[] tok = ImportUtil.Tokens(line);
            if (tok.Length == 0) continue;
            string where = $"\"{file}\", line {lineNo}";

            switch (tok[0])
            {
                case "v":
                    if (tok.Length < 4)
                        throw new ImportException($"{where}: a vertex line needs three coordinates.");
                    vertices.Add(new Vector3(
                        ImportUtil.Float(tok[1], where),
                        ImportUtil.Float(tok[2], where),
                        ImportUtil.Float(tok[3], where)) * scale);
                    break;

                case "o":
                    current = new Group(NameAfter(line, "o"));
                    groups.Add(current);
                    break;

                case "g":
                    if (!hasObjectLines)
                    {
                        current = new Group(NameAfter(line, "g"));
                        groups.Add(current);
                    }
                    break;

                case "f":
                    if (current == null)
                    {
                        current = new Group("");
                        groups.Add(current);
                    }
                    AddFace(tok, current, vertices, where);
                    break;
            }
        }

        var result = new ReaderResult { Format = "OBJ" };
        foreach (Group group in groups)
        {
            if (group.Indices.Count == 0) continue;
            result.Objects.Add(new RawObject
            {
                Name = group.Name,
                Mesh = new MeshData(group.Vertices.ToArray(), group.Indices.ToArray()),
            });
        }

        if (result.Objects.Count == 0)
            throw new ImportException($"\"{file}\" contains no faces.");

        return result;
    }

    private static void AddFace(string[] tok, Group group, List<Vector3> vertices, string where)
    {
        int count = vertices.Count;
        int[] local = new int[tok.Length - 1];
        int n = 0;

        for (int i = 1; i < tok.Length; i++)
        {
            string part = tok[i];
            int slash = part.IndexOf('/');
            string head = slash >= 0 ? part.Substring(0, slash) : part;
            int raw = ImportUtil.Int(head, where);

            int global;
            if (raw > 0) global = raw - 1;
            else if (raw < 0) global = count + raw;
            else throw new ImportException($"{where}: a face uses vertex index 0, but OBJ indices start at 1.");

            if (global < 0 || global >= count)
                throw new ImportException($"{where}: a face uses vertex {raw}, but only {count} vertices are defined before it. The file may be damaged.");

            local[n++] = group.LocalIndex(global, vertices);
        }

        if (n < 3) return;

        // Fan triangulation: a polygon (v0, v1, ..., vk) becomes (v0, vi, vi+1).
        for (int i = 1; i + 1 < n; i++)
        {
            group.Indices.Add(local[0]);
            group.Indices.Add(local[i]);
            group.Indices.Add(local[i + 1]);
        }
    }

    /// <summary>Text after the keyword, e.g. "o Table top" gives "Table top".</summary>
    private static string NameAfter(string line, string keyword)
    {
        string t = line.Trim();
        return t.Length > keyword.Length ? t.Substring(keyword.Length).Trim() : "";
    }

    private sealed class Group
    {
        public readonly string Name;
        public readonly List<Vector3> Vertices = new();
        public readonly List<int> Indices = new();
        private readonly Dictionary<int, int> _remap = new();

        public Group(string name)
        {
            Name = name;
        }

        /// <summary>Index of a global vertex in this group's own vertex array, adding it on first use.</summary>
        public int LocalIndex(int global, List<Vector3> all)
        {
            if (_remap.TryGetValue(global, out int local)) return local;
            local = Vertices.Count;
            Vertices.Add(all[global]);
            _remap[global] = local;
            return local;
        }
    }
}
