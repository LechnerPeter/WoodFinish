using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Import;

/// <summary>
/// Reads 3MF (a ZIP archive with XML model parts). Walks the build items, follows components and
/// production-extension "path" references to other model parts, and emits one object per mesh reached.
/// </summary>
internal static class ThreeMfReader
{
    private const string DefaultModelPath = "3D/3dmodel.model";

    public static ReaderResult Read(string path, ImportOptions options)
    {
        string file = Path.GetFileName(path);
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw new ImportException($"\"{file}\" is not a valid 3MF file (3MF files are ZIP archives). Export it again from SolidCraft.", ex);
        }

        using (zip)
        {
            return new Loader(zip, file).Load(options);
        }
    }

    private static XmlReaderSettings Settings() => new()
    {
        IgnoreWhitespace = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    /// <summary>Attribute by local name, so prefixed attributes such as p:path are found too.</summary>
    private static string? Attr(XmlReader xr, string localName)
    {
        if (!xr.MoveToFirstAttribute()) return null;
        try
        {
            do
            {
                if (xr.LocalName == localName) return xr.Value;
            } while (xr.MoveToNextAttribute());
            return null;
        }
        finally
        {
            xr.MoveToElement();
        }
    }

    private static string NormalizePath(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>Parses "m00 m01 m02 m10 m11 m12 m20 m21 m22 m30 m31 m32"; a missing attribute is the identity.</summary>
    private static Affine ParseTransform(string? text, string where)
    {
        if (string.IsNullOrWhiteSpace(text)) return Affine.Identity;
        string[] tok = ImportUtil.Tokens(text);
        if (tok.Length != 12)
            throw new ImportException($"{where}: a transform needs 12 numbers, found {tok.Length}.");
        var m = new double[12];
        for (int i = 0; i < 12; i++) m[i] = ImportUtil.Float(tok[i], where);
        return Affine.FromSpec(m);
    }

    private static bool TryParseColor(string text, out Color color)
    {
        color = default;
        string t = text.Trim();
        if (t.Length != 7 && t.Length != 9) return false;
        if (t[0] != '#') return false;
        if (!int.TryParse(t.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int r)) return false;
        if (!int.TryParse(t.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int g)) return false;
        if (!int.TryParse(t.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int b)) return false;
        color = new Color(r / 255f, g / 255f, b / 255f);
        return true;
    }

    /// <summary>
    /// Affine map in the 3MF row-vector convention: p' = p * L + T, with L[row, col].
    /// </summary>
    private readonly struct Affine
    {
        public readonly double[,] L;
        public readonly double[] T;

        private Affine(double[,] l, double[] t)
        {
            L = l;
            T = t;
        }

        public static Affine Identity => new(new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } }, new double[3]);

        /// <summary>m00 m01 m02 m10 m11 m12 m20 m21 m22 m30 m31 m32, as written in 3MF.</summary>
        public static Affine FromSpec(double[] m) => new(
            new double[,] { { m[0], m[1], m[2] }, { m[3], m[4], m[5] }, { m[6], m[7], m[8] } },
            new[] { m[9], m[10], m[11] });

        /// <summary>The transform that applies this one first and then <paramref name="next"/>.</summary>
        public Affine Then(Affine next)
        {
            var l = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double s = 0;
                    for (int k = 0; k < 3; k++) s += L[i, k] * next.L[k, j];
                    l[i, j] = s;
                }

            var t = new double[3];
            for (int j = 0; j < 3; j++)
            {
                double s = next.T[j];
                for (int k = 0; k < 3; k++) s += T[k] * next.L[k, j];
                t[j] = s;
            }
            return new Affine(l, t);
        }

        public Vector3 Apply(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return new Vector3(
                (float)(x * L[0, 0] + y * L[1, 0] + z * L[2, 0] + T[0]),
                (float)(x * L[0, 1] + y * L[1, 1] + z * L[2, 1] + T[1]),
                (float)(x * L[0, 2] + y * L[1, 2] + z * L[2, 2] + T[2]));
        }

        /// <summary>True when the linear part has a negative determinant (the transform mirrors).</summary>
        public bool Mirrors =>
            L[0, 0] * (L[1, 1] * L[2, 2] - L[1, 2] * L[2, 1])
            - L[0, 1] * (L[1, 0] * L[2, 2] - L[1, 2] * L[2, 0])
            + L[0, 2] * (L[1, 0] * L[2, 1] - L[1, 1] * L[2, 0]) < 0;
    }

    private sealed class ComponentRef
    {
        public string ObjectId = "";
        public Affine Transform = Affine.Identity;
        public string? Path;
    }

    private sealed class ThreeMfObject
    {
        public string Id = "";
        public string Name = "";
        public string Type = "model";
        public string? Pid;
        public string? PIndex;
        public List<Vector3>? Vertices;
        public List<int>? Triangles;
        public List<ComponentRef>? Components;
    }

    private sealed class ModelFile
    {
        public float UnitFactor = 1f;
        public bool HasBuild;
        public readonly Dictionary<string, ThreeMfObject> Objects = new(StringComparer.Ordinal);
        public readonly List<string> Order = new();
        public readonly Dictionary<string, List<Color>> ColorGroups = new(StringComparer.Ordinal);
        public readonly List<ComponentRef> Items = new();
    }

    private sealed class Loader
    {
        private readonly ZipArchive _zip;
        private readonly string _file;
        private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ModelFile> _models = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _warnings = new();
        private readonly List<RawObject> _output = new();
        private float _scale = 1f;

        public Loader(ZipArchive zip, string file)
        {
            _zip = zip;
            _file = file;
            foreach (ZipArchiveEntry entry in zip.Entries)
                _entries[NormalizePath(entry.FullName)] = entry;
        }

        public ReaderResult Load(ImportOptions options)
        {
            string rootPath = FindRootModelPath();
            ModelFile root = GetModel(rootPath);

            _scale = ImportUtil.ScaleFor(options, root.UnitFactor);

            if (root.HasBuild)
            {
                foreach (ComponentRef item in root.Items)
                {
                    string key = item.Path == null ? rootPath : NormalizePath(item.Path);
                    ModelFile file = item.Path == null ? root : GetModel(key);
                    Visit(key, file, item.ObjectId, item.Transform, "", null, new HashSet<string>(StringComparer.Ordinal));
                }
            }
            else
            {
                // No build section: every mesh object is shown where it was defined.
                foreach (string id in root.Order)
                {
                    if (root.Objects[id].Vertices != null)
                        Visit(rootPath, root, id, Affine.Identity, "", null, new HashSet<string>(StringComparer.Ordinal));
                }
            }

            var result = new ReaderResult { Format = "3MF" };
            result.Objects.AddRange(_output);
            result.Warnings.AddRange(_warnings);
            return result;
        }

        private string FindRootModelPath()
        {
            if (_entries.TryGetValue("_rels/.rels", out ZipArchiveEntry? rels))
            {
                using Stream s = rels.Open();
                using XmlReader xr = XmlReader.Create(s, Settings());
                while (xr.Read())
                {
                    if (xr.NodeType != XmlNodeType.Element || xr.LocalName != "Relationship") continue;
                    string? type = Attr(xr, "Type");
                    string? target = Attr(xr, "Target");
                    if (type != null && target != null && type.EndsWith("/3dmodel", StringComparison.OrdinalIgnoreCase))
                        return NormalizePath(target);
                }
            }
            return DefaultModelPath;
        }

        private ModelFile GetModel(string key)
        {
            if (_models.TryGetValue(key, out ModelFile? cached)) return cached;

            if (!_entries.TryGetValue(key, out ZipArchiveEntry? entry))
                throw new ImportException($"\"{_file}\" refers to the part \"{key}\", which is missing from the file. The export is incomplete; export it again from SolidCraft.");

            ModelFile model;
            using (Stream s = entry.Open())
            {
                model = ParseModel(key, s);
            }
            _models[key] = model;
            return model;
        }

        private ModelFile ParseModel(string key, Stream stream)
        {
            var model = new ModelFile();
            ThreeMfObject? current = null;
            string? groupId = null;

            void Store(ThreeMfObject obj)
            {
                model.Objects[obj.Id] = obj;
                model.Order.Add(obj.Id);
            }

            using XmlReader xr = XmlReader.Create(stream, Settings());
            while (xr.Read())
            {
                if (xr.NodeType == XmlNodeType.EndElement)
                {
                    switch (xr.LocalName)
                    {
                        case "object":
                            if (current != null) Store(current);
                            current = null;
                            break;
                        case "basematerials":
                        case "colorgroup":
                            groupId = null;
                            break;
                    }
                    continue;
                }
                if (xr.NodeType != XmlNodeType.Element) continue;

                string where = $"\"{_file}\" ({key})";
                switch (xr.LocalName)
                {
                    case "model":
                        model.UnitFactor = UnitFactorFor(Attr(xr, "unit"));
                        break;

                    case "basematerials":
                    case "colorgroup":
                        groupId = Attr(xr, "id");
                        if (groupId != null && !model.ColorGroups.ContainsKey(groupId))
                            model.ColorGroups[groupId] = new List<Color>();
                        if (xr.IsEmptyElement) groupId = null;
                        break;

                    case "base":
                    case "color":
                        if (groupId != null)
                        {
                            string? text = xr.LocalName == "base" ? Attr(xr, "displaycolor") : Attr(xr, "color");
                            // Keep the list aligned with pindex even when a colour cannot be read.
                            Color color = text != null && TryParseColor(text, out Color parsed) ? parsed : new Color(0.8f, 0.8f, 0.8f);
                            model.ColorGroups[groupId].Add(color);
                        }
                        break;

                    case "object":
                        current = new ThreeMfObject
                        {
                            Id = Attr(xr, "id") ?? throw new ImportException($"{where}: an object has no id."),
                            Name = (Attr(xr, "name") ?? "").Trim(),
                            Type = Attr(xr, "type") ?? "model",
                            Pid = Attr(xr, "pid"),
                            PIndex = Attr(xr, "pindex"),
                        };
                        if (xr.IsEmptyElement)
                        {
                            Store(current);
                            current = null;
                        }
                        break;

                    case "mesh":
                        if (current != null)
                        {
                            current.Vertices = new List<Vector3>();
                            current.Triangles = new List<int>();
                        }
                        break;

                    case "vertex":
                        if (current?.Vertices != null)
                        {
                            current.Vertices.Add(new Vector3(
                                ImportUtil.Float(Attr(xr, "x") ?? "", where),
                                ImportUtil.Float(Attr(xr, "y") ?? "", where),
                                ImportUtil.Float(Attr(xr, "z") ?? "", where)));
                        }
                        break;

                    case "triangle":
                        if (current?.Triangles != null)
                        {
                            current.Triangles.Add(ImportUtil.Int(Attr(xr, "v1") ?? "", where));
                            current.Triangles.Add(ImportUtil.Int(Attr(xr, "v2") ?? "", where));
                            current.Triangles.Add(ImportUtil.Int(Attr(xr, "v3") ?? "", where));
                        }
                        break;

                    case "component":
                        if (current != null)
                        {
                            current.Components ??= new List<ComponentRef>();
                            current.Components.Add(new ComponentRef
                            {
                                ObjectId = Attr(xr, "objectid") ?? throw new ImportException($"{where}: a component has no objectid."),
                                Transform = ParseTransform(Attr(xr, "transform"), where),
                                Path = Attr(xr, "path"),
                            });
                        }
                        break;

                    case "build":
                        model.HasBuild = true;
                        break;

                    case "item":
                        if (current == null && model.HasBuild)
                        {
                            model.Items.Add(new ComponentRef
                            {
                                ObjectId = Attr(xr, "objectid") ?? throw new ImportException($"{where}: a build item has no objectid."),
                                Transform = ParseTransform(Attr(xr, "transform"), where),
                                Path = Attr(xr, "path"),
                            });
                        }
                        break;
                }
            }

            return model;
        }

        private float UnitFactorFor(string? unit)
        {
            switch (unit?.Trim().ToLowerInvariant())
            {
                case null:
                case "":
                case "millimeter":
                    return 1f;
                case "micron":
                    return 0.001f;
                case "centimeter":
                    return 10f;
                case "inch":
                    return 25.4f;
                case "foot":
                    return 304.8f;
                case "meter":
                    return 1000f;
                default:
                    _warnings.Add($"\"{_file}\" declares the unit \"{unit}\", which is not known. Millimetres were assumed.");
                    return 1f;
            }
        }

        private void Visit(string fileKey, ModelFile file, string objectId, Affine accum, string inheritedName, Color? inheritedColor, HashSet<string> active)
        {
            if (!file.Objects.TryGetValue(objectId, out ThreeMfObject? obj))
                throw new ImportException($"\"{_file}\" refers to object {objectId}, which is not defined in \"{fileKey}\". The file may be damaged.");

            if (string.Equals(obj.Type, "support", StringComparison.OrdinalIgnoreCase)
                || string.Equals(obj.Type, "solidsupport", StringComparison.OrdinalIgnoreCase))
                return;

            string key = fileKey + "#" + objectId;
            if (!active.Add(key))
            {
                _warnings.Add($"Object {objectId} contains itself through its components. The loop was cut.");
                return;
            }

            try
            {
                string name = obj.Name.Length > 0 ? obj.Name : inheritedName;
                Color? color = inheritedColor;
                if (obj.Pid != null && file.ColorGroups.TryGetValue(obj.Pid, out List<Color>? colors))
                {
                    int pindex = obj.PIndex == null ? 0 : ImportUtil.Int(obj.PIndex, $"\"{_file}\", object {objectId}");
                    if (pindex >= 0 && pindex < colors.Count) color = colors[pindex];
                }

                if (obj.Vertices != null && obj.Triangles != null)
                    Emit(obj, accum, name, color);

                if (obj.Components != null)
                {
                    foreach (ComponentRef c in obj.Components)
                    {
                        string childKey = c.Path == null ? fileKey : NormalizePath(c.Path);
                        ModelFile childFile = c.Path == null ? file : GetModel(childKey);
                        // The component's own transform is applied first, then the accumulated parent transform.
                        Visit(childKey, childFile, c.ObjectId, c.Transform.Then(accum), name, color, active);
                    }
                }
            }
            finally
            {
                active.Remove(key);
            }
        }

        private void Emit(ThreeMfObject obj, Affine accum, string name, Color? color)
        {
            List<Vector3> source = obj.Vertices!;
            var vertices = new Vector3[source.Count];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = accum.Apply(source[i]) * _scale;

            int[] triangles = obj.Triangles!.ToArray();
            foreach (int index in triangles)
            {
                if (index < 0 || index >= vertices.Length)
                    throw new ImportException($"\"{_file}\": object {obj.Id} has a triangle that uses vertex {index}, but it only has {vertices.Length} vertices. The file may be damaged.");
            }

            if (accum.Mirrors)
            {
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                    (triangles[i + 1], triangles[i + 2]) = (triangles[i + 2], triangles[i + 1]);
            }

            _output.Add(new RawObject
            {
                Name = name,
                Mesh = new MeshData(vertices, triangles),
                Color = color,
            });
        }
    }
}
