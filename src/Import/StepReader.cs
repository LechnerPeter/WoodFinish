using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Import;

/// <summary>
/// Reads STEP by running FreeCAD's command-line tool with a generated script. The script writes the
/// tessellated solids as JSON, which is read back here.
/// </summary>
internal static class StepReader
{
    private const int TimeoutMs = 180_000;
    private const int TailLines = 20;

    private const string MissingFreeCadMessage =
        "STEP import needs FreeCAD, which is free (https://www.freecad.org). Install it, or set the path to FreeCADCmd.exe in Settings. Alternatively export 3MF from SolidCraft with File > Save as mesh.";

    public static ReaderResult Read(string path, ImportOptions options)
    {
        string? freeCad = ModelImporter.FindFreeCad(options.FreeCadPath ?? "");
        if (freeCad == null)
            throw new ImportException(MissingFreeCadMessage);

        string input = Path.GetFullPath(path);
        string workDir = Path.Combine(Path.GetTempPath(), "WoodFinish-step-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            string script = Path.Combine(workDir, "import_step.py");
            string output = Path.Combine(workDir, "mesh.json");
            File.WriteAllText(script, BuildScript(input, output), new UTF8Encoding(false));

            RunFreeCad(freeCad, script, output, workDir);
            return ParseOutput(output, options);
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void RunFreeCad(string freeCad, string script, string output, string workDir)
    {
        var stdout = new List<string>();
        var stderr = new List<string>();

        var psi = new ProcessStartInfo
        {
            FileName = freeCad,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workDir,
        };
        psi.ArgumentList.Add(script);

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null) lock (stdout) stdout.Add(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) lock (stderr) stderr.Add(e.Data);
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new ImportException($"FreeCAD could not be started from \"{freeCad}\": {ex.Message}", ex);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (!process.WaitForExit(TimeoutMs))
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            throw new ImportException("FreeCAD took longer than 3 minutes to convert this STEP file, so the import was stopped. The file may be very large. Alternatively export 3MF from SolidCraft with File > Save as mesh.");
        }

        // The argument-less WaitForExit flushes the asynchronous output readers.
        process.WaitForExit();

        if (process.ExitCode != 0 || !File.Exists(output))
        {
            string tail;
            lock (stderr)
            {
                tail = string.Join("\n", stderr.Skip(Math.Max(0, stderr.Count - TailLines)));
            }
            if (tail.Length == 0)
            {
                lock (stdout)
                {
                    tail = string.Join("\n", stdout.Skip(Math.Max(0, stdout.Count - TailLines)));
                }
            }
            throw new ImportException($"FreeCAD could not convert this STEP file (exit code {process.ExitCode}). The last lines of its output:\n{tail}");
        }
    }

    private static ReaderResult ParseOutput(string output, ImportOptions options)
    {
        float scale = ImportUtil.ScaleFor(options, 1f);
        var result = new ReaderResult { Format = "STEP (via FreeCAD)" };

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(output));
            foreach (JsonElement part in doc.RootElement.GetProperty("parts").EnumerateArray())
            {
                string name = part.GetProperty("name").GetString() ?? "";
                float[] flat = part.GetProperty("v").EnumerateArray().Select(e => e.GetSingle()).ToArray();
                int[] indices = part.GetProperty("t").EnumerateArray().Select(e => e.GetInt32()).ToArray();

                if (flat.Length % 3 != 0 || indices.Length % 3 != 0)
                    throw new ImportException($"The FreeCAD conversion of \"{name}\" produced an incomplete mesh.");

                var vertices = new Vector3[flat.Length / 3];
                for (int k = 0; k < vertices.Length; k++)
                    vertices[k] = new Vector3(flat[3 * k], flat[3 * k + 1], flat[3 * k + 2]) * scale;

                foreach (int index in indices)
                {
                    if (index < 0 || index >= vertices.Length)
                        throw new ImportException($"The FreeCAD conversion of \"{name}\" produced an invalid triangle.");
                }

                result.Objects.Add(new RawObject { Name = name, Mesh = new MeshData(vertices, indices) });
            }
        }
        catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException)
        {
            throw new ImportException("The FreeCAD conversion produced output that could not be read. Export 3MF from SolidCraft with File > Save as mesh instead.", ex);
        }

        return result;
    }

    /// <summary>Python source: imports the STEP file, tessellates every body and writes the JSON output.</summary>
    private static string BuildScript(string input, string output)
    {
        string template =
"""
# Generated by WoodFinish. Tessellates every body of a STEP file into JSON.
import json
import sys
import traceback

import FreeCAD
import Import

SRC = __SRC__
OUT = __OUT__

doc = FreeCAD.newDocument("WoodFinishImport")
Import.insert(SRC, doc.Name)
doc.recompute()

CONTAINERS = ("App::Part", "App::DocumentObjectGroup")
parts = []
for obj in doc.Objects:
    try:
        if obj.TypeId in CONTAINERS:
            continue
        if not obj.isDerivedFrom("Part::Feature"):
            continue
        base = obj.Shape
        if base is None or base.isNull() or len(base.Solids) == 0:
            continue
        shape = base.copy()
        if hasattr(obj, "getGlobalPlacement"):
            shape.Placement = obj.getGlobalPlacement()
        else:
            shape.Placement = obj.Placement
        solids = shape.Solids
        for n, solid in enumerate(solids, 1):
            verts, tris = solid.tessellate(0.1)
            flat = []
            for p in verts:
                flat.extend([float(p.x), float(p.y), float(p.z)])
            idx = []
            for tri in tris:
                idx.extend([int(tri[0]), int(tri[1]), int(tri[2])])
            name = obj.Label
            if len(solids) > 1:
                name = "%s (%d)" % (obj.Label, n)
            parts.append({"name": name, "v": flat, "t": idx})
    except Exception:
        label = getattr(obj, "Label", "?")
        print("WoodFinish: skipped %s: %s" % (label, traceback.format_exc()), file=sys.stderr)

with open(OUT, "w") as f:
    json.dump({"parts": parts}, f)
print("WoodFinish: wrote %d solids" % len(parts))
""";
        return template.Replace("__SRC__", PyString(input)).Replace("__OUT__", PyString(output));
    }

    /// <summary>
    /// A Python string literal with backslashes and quotes escaped, so any Windows path is safe to embed.
    /// </summary>
    private static string PyString(string value)
    {
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
