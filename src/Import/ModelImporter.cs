using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Import;

/// <summary>Length unit of the numbers in a CAD file.</summary>
public enum LengthUnit
{
    Millimeter,
    Centimeter,
    Meter,
    Inch,
}

public sealed class ImportOptions
{
    /// <summary>
    /// Unit of the file's coordinates. Null means: use the unit the file declares (3MF), otherwise the
    /// usual one for the format (STL, OBJ and STEP: millimetres, glTF: metres).
    /// </summary>
    public LengthUnit? Unit;

    /// <summary>Split every object into its separate solids (needed for STL, where the whole model is one mesh).</summary>
    public bool SplitDisconnected = true;

    /// <summary>Full path of FreeCADCmd.exe, used for STEP files. Empty means: look in the usual install places.</summary>
    public string FreeCadPath = "";
}

/// <summary>One solid from the file, already converted to millimetres and placed in model space.</summary>
public sealed class ImportedPart
{
    public string Name = "";
    public MeshData Mesh = MeshData.Empty;

    /// <summary>Colour stored in the file for this body, when there is one.</summary>
    public Color? Color;
}

public sealed class ImportResult
{
    public List<ImportedPart> Parts = new();

    /// <summary>Things the user should know: skipped objects, guessed units, open meshes.</summary>
    public List<string> Warnings = new();

    /// <summary>"3MF", "STL (binary)", "STL (ASCII)", "OBJ", "glTF", "STEP (via FreeCAD)".</summary>
    public string Format = "";
}

/// <summary>Import failure with a message that can be shown to the user as is.</summary>
public sealed class ImportException : Exception
{
    public ImportException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Entry point for reading CAD exports.
/// </summary>
public static class ModelImporter
{
    /// <summary>Lower-case extensions without the dot.</summary>
    public static readonly string[] Extensions = { "sc", "3mf", "stl", "obj", "gltf", "glb", "step", "stp" };

    /// <summary>Filters for a Godot FileDialog, e.g. "*.3mf, *.stl ; CAD models".</summary>
    public static readonly string[] FileDialogFilters =
    {
        "*.sc, *.3mf, *.stl, *.obj, *.gltf, *.glb, *.step, *.stp ; CAD models",
        "*.sc ; SolidCraft design",
        "*.3mf ; 3MF",
        "*.stl ; STL",
        "*.obj ; Wavefront OBJ",
        "*.gltf, *.glb ; glTF",
        "*.step, *.stp ; STEP (needs FreeCAD)",
    };

    public static bool IsSupported(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return Extensions.Contains(ext);
    }

    /// <summary>
    /// Reads the file and returns its solids in millimetres.
    /// Call from the main thread and await: parsing runs on a worker thread, except glTF, which goes
    /// through Godot's GltfDocument on the main thread.
    /// Every returned part is welded, has outward winding, and has at least 4 triangles.
    /// Parts are named from the file where it has names, otherwise "Part 1", "Part 2", ...;
    /// names are made unique by appending " (2)", " (3)".
    /// Throws <see cref="ImportException"/> for unreadable files, unsupported formats and a missing FreeCAD.
    /// </summary>
    public static async Task<ImportResult> ImportAsync(string path, ImportOptions options)
    {
        options ??= new ImportOptions();

        if (!File.Exists(path))
            throw new ImportException($"The file does not exist: {path}");

        string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (!Extensions.Contains(ext))
            throw new ImportException($"\"{Path.GetFileName(path)}\" is not a supported CAD file. Supported formats: SolidCraft (.sc), 3MF, STL, OBJ, glTF (.gltf, .glb) and STEP (.step, .stp).");

        if (ext is "gltf" or "glb")
        {
            // Godot's glTF importer has to run on the main thread. Only the post-processing goes to a worker.
            ReaderResult gltf = GltfReader.Read(path, options);
            return await Task.Run(() => Finish(gltf, options));
        }

        return await Task.Run(() => Finish(ReadFile(path, ext, options), options));
    }

    /// <summary>
    /// Finds FreeCADCmd.exe: the configured path when it exists, else the usual install folders
    /// ("C:\Program Files\FreeCAD *\bin", "%LOCALAPPDATA%\Programs\FreeCAD *\bin"), else null.
    /// </summary>
    public static string? FindFreeCad(string configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return configuredPath;

        string programFiles = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
        string localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var roots = new List<string> { programFiles };
        if (!string.IsNullOrEmpty(localAppData)) roots.Add(Path.Combine(localAppData, "Programs"));

        // Several FreeCAD versions may be installed. The newest executable wins.
        string? best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(root, "FreeCAD*");
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (string dir in dirs)
            {
                string bin = Path.Combine(dir, "bin");
                foreach (string exe in new[] { "FreeCADCmd.exe", "freecadcmd.exe" })
                {
                    string candidate = Path.Combine(bin, exe);
                    if (!File.Exists(candidate)) continue;

                    DateTime written = File.GetLastWriteTimeUtc(candidate);
                    if (best == null || written > bestTime)
                    {
                        best = candidate;
                        bestTime = written;
                    }
                    break;
                }
            }
        }
        return best;
    }

    private static ReaderResult ReadFile(string path, string ext, ImportOptions options)
    {
        return ext switch
        {
            "sc" => SolidCraftReader.Read(path, options),
            "stl" => StlReader.Read(path, options),
            "obj" => ObjReader.Read(path, options),
            "3mf" => ThreeMfReader.Read(path, options),
            "step" or "stp" => StepReader.Read(path, options),
            _ => throw new ImportException($"Unsupported file type: .{ext}"),
        };
    }

    /// <summary>Shared post-processing: weld, split, drop tiny pieces, fix winding, name, warn.</summary>
    private static ImportResult Finish(ReaderResult raw, ImportOptions options)
    {
        var result = new ImportResult { Format = raw.Format };
        result.Warnings.AddRange(raw.Warnings);

        var parts = new List<ImportedPart>();
        foreach (RawObject obj in raw.Objects)
        {
            if (obj.Mesh.IsEmpty) continue;

            MeshData welded = MeshAnalysis.Weld(obj.Mesh);
            List<MeshData> pieces = options.SplitDisconnected
                ? MeshAnalysis.SplitConnected(welded)
                : new List<MeshData> { welded };
            pieces = pieces.Where(p => p.TriangleCount >= 4).ToList();

            bool numbered = pieces.Count > 1 && obj.Name.Length > 0;
            for (int i = 0; i < pieces.Count; i++)
            {
                parts.Add(new ImportedPart
                {
                    Name = numbered ? $"{obj.Name} ({i + 1})" : obj.Name,
                    Mesh = MeshAnalysis.FixWinding(pieces[i]),
                    Color = obj.Color,
                });
            }
        }

        if (parts.Count == 0)
            throw new ImportException("The file contains no solid geometry.");

        int unnamed = 0;
        foreach (ImportedPart part in parts)
        {
            if (string.IsNullOrWhiteSpace(part.Name))
            {
                unnamed++;
                part.Name = $"Part {unnamed}";
            }
            else
            {
                part.Name = part.Name.Trim();
            }
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (ImportedPart part in parts)
        {
            string baseName = part.Name;
            string candidate = baseName;
            int n = 2;
            while (!used.Add(candidate))
                candidate = $"{baseName} ({n++})";
            part.Name = candidate;
        }

        foreach (ImportedPart part in parts)
        {
            if (!MeshAnalysis.IsClosed(part.Mesh))
                result.Warnings.Add($"\"{part.Name}\" is not a closed solid, so its volume cannot be measured.");
        }

        result.Parts = parts;
        return result;
    }
}

/// <summary>A raw object as a reader found it: name, mesh in millimetres in model space, optional colour.</summary>
internal sealed class RawObject
{
    public string Name = "";
    public MeshData Mesh = MeshData.Empty;
    public Color? Color;
}

/// <summary>What a format reader returns before the shared post-processing.</summary>
internal sealed class ReaderResult
{
    public string Format = "";
    public List<RawObject> Objects = new();
    public List<string> Warnings = new();
}

/// <summary>Helpers shared by the readers.</summary>
internal static class ImportUtil
{
    /// <summary>Factor that turns a number in the given unit into millimetres.</summary>
    public static float UnitFactor(LengthUnit unit) => unit switch
    {
        LengthUnit.Millimeter => 1f,
        LengthUnit.Centimeter => 10f,
        LengthUnit.Meter => 1000f,
        LengthUnit.Inch => 25.4f,
        _ => 1f,
    };

    /// <summary>The user's unit override when set, otherwise the file's own factor.</summary>
    public static float ScaleFor(ImportOptions options, float fileFactor)
    {
        return options.Unit.HasValue ? UnitFactor(options.Unit.Value) : fileFactor;
    }

    /// <summary>Splits on any whitespace, so odd spacing and tabs are tolerated.</summary>
    public static string[] Tokens(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static float Float(string text, string where)
    {
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value))
            return value;
        throw new ImportException($"{where}: \"{text}\" is not a valid number.");
    }

    public static int Int(string text, string where)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return value;
        throw new ImportException($"{where}: \"{text}\" is not a whole number.");
    }
}
