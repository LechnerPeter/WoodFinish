using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WoodFinish.Geometry;
using WoodFinish.Import;
using WoodFinish.Model;

namespace WoodFinish.Core;

/// <summary>What an import did, for the message shown afterwards.</summary>
public sealed class ImportSummary
{
    public string Format = "";
    public int PartCount;

    /// <summary>Parts that kept their material, kind and notes from the previous import.</summary>
    public int KeptAssignments;

    public List<string> Warnings = new();
}

/// <summary>
/// Operations on the open project that touch files in its folder: importing the CAD model,
/// adding and removing photos, saving the 3D render.
/// Main thread only (awaits internally).
/// </summary>
public static class ProjectOps
{
    public const string PartsFolder = "parts";
    public const string ModelFolder = "model";
    public const string PhotosFolder = "photos";
    public const string WebFolder = "web";

    /// <summary>Project-relative path of the saved 3D render.</summary>
    public const string RenderFile = WebFolder + "/render.png";

    /// <summary>
    /// Set by the Model tab: returns a picture of the 3D view, or null when nothing is drawn.
    /// Lets other tabs save a render without knowing the viewport.
    /// </summary>
    public static Func<Image?>? RenderProvider;

    /// <summary>
    /// Imports a CAD file into the open project, replacing its parts.
    /// A part whose name in the file matches a part of the previous import keeps that part's id,
    /// display name, kind, material, rotation setting, glue-up strips and notes, so re-importing a
    /// changed model does not lose the work already done. The cut plan is cleared because sizes may
    /// have changed.
    /// </summary>
    public static async Task<ImportSummary> ImportModelAsync(string filePath, ImportOptions options)
    {
        Project project = App.Project ?? throw new InvalidOperationException("Open or create a project first.");
        string projectDir = App.ProjectDir;

        ImportResult result = await ModelImporter.ImportAsync(filePath, options);
        List<BoxFit> fits = await Task.Run(() => result.Parts.Select(p => MeshAnalysis.FitBox(p.Mesh)).ToList());

        // Old parts by their name in the CAD file, in order, so duplicates are matched one to one.
        var previous = new Dictionary<string, Queue<Part>>(StringComparer.Ordinal);
        foreach (Part old in project.Parts)
        {
            if (!previous.TryGetValue(old.SourceName, out Queue<Part>? queue))
                previous[old.SourceName] = queue = new Queue<Part>();
            queue.Enqueue(old);
        }

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var parts = new List<Part>();
        var matched = new List<Part?>();
        int kept = 0;

        // First pass: reuse ids of matched parts so tasks that refer to them stay valid.
        foreach (ImportedPart imported in result.Parts)
        {
            Part? old = previous.TryGetValue(imported.Name, out Queue<Part>? queue) && queue.Count > 0 ? queue.Dequeue() : null;
            matched.Add(old);
            if (old != null) usedIds.Add(old.Id);
        }

        int counter = 1;
        for (int i = 0; i < result.Parts.Count; i++)
        {
            ImportedPart imported = result.Parts[i];
            Part? old = matched[i];

            string id;
            if (old != null)
            {
                id = old.Id;
            }
            else
            {
                do { id = $"p{counter++:000}"; } while (!usedIds.Add(id));
            }

            var part = new Part
            {
                Id = id,
                Name = imported.Name,
                SourceName = imported.Name,
                MeshFile = $"{PartsFolder}/{id}.mesh",
                ImportColor = imported.Color.HasValue ? "#" + imported.Color.Value.ToHtml(false) : null,
            };
            part.ApplyBox(fits[i]);

            if (old != null)
            {
                part.Name = old.Name;
                part.Kind = old.Kind;
                part.MaterialId = old.MaterialId;
                part.AllowRotation = old.AllowRotation;
                part.GlueUpStrips = old.GlueUpStrips;
                part.Notes = old.Notes;
                kept++;
            }
            parts.Add(part);
        }

        // Write the new meshes, then drop mesh files that no longer belong to a part.
        string partsDir = Path.Combine(projectDir, PartsFolder);
        Directory.CreateDirectory(partsDir);
        await Task.Run(() =>
        {
            for (int i = 0; i < parts.Count; i++)
                MeshIO.Save(Path.Combine(projectDir, PartsFolder, parts[i].Id + ".mesh"), result.Parts[i].Mesh);

            var keep = new HashSet<string>(parts.Select(p => p.Id + ".mesh"), StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(partsDir, "*.mesh"))
            {
                if (!keep.Contains(Path.GetFileName(file))) File.Delete(file);
            }
        });

        // Keep a copy of the CAD file with the project.
        string modelDir = Path.Combine(projectDir, ModelFolder);
        Directory.CreateDirectory(modelDir);
        string copyName = Path.GetFileName(filePath);
        string copyPath = Path.Combine(modelDir, copyName);
        if (!string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(copyPath), StringComparison.OrdinalIgnoreCase))
            File.Copy(filePath, copyPath, true);

        project.SourceFile = $"{ModelFolder}/{copyName}";
        project.Parts = parts;
        project.CutPlan = null;

        App.ClearMeshCache();
        for (int i = 0; i < parts.Count; i++) App.CacheMesh(parts[i].Id, result.Parts[i].Mesh);
        App.SetSelection(Array.Empty<string>());
        App.NotifyPartsChanged();
        App.NotifyCutPlanChanged();
        App.SaveIfDirty();

        return new ImportSummary
        {
            Format = result.Format,
            PartCount = parts.Count,
            KeptAssignments = kept,
            Warnings = result.Warnings,
        };
    }

    /// <summary>
    /// Copies an image into the project's photos folder and adds it to the project.
    /// <paramref name="taskId"/> ties the photo to a task; null makes it a general photo.
    /// </summary>
    public static Photo AddPhoto(string sourceFile, string? taskId)
    {
        Project project = App.Project ?? throw new InvalidOperationException("Open or create a project first.");
        if (!File.Exists(sourceFile)) throw new FileNotFoundException("The photo file does not exist.", sourceFile);

        string dir = Path.Combine(App.ProjectDir, PhotosFolder);
        Directory.CreateDirectory(dir);
        string target = AppPaths.Unique(Path.Combine(dir, AppPaths.SafeName(Path.GetFileName(sourceFile))));
        File.Copy(sourceFile, target);

        var photo = new Photo
        {
            Id = Ids.New("ph"),
            File = $"{PhotosFolder}/{Path.GetFileName(target)}",
            TaskId = taskId,
            AddedUtc = Ids.NowUtc(),
        };
        project.Photos.Add(photo);
        App.NotifyPhotosChanged();
        return photo;
    }

    /// <summary>Removes a photo from the project and deletes its copy in the project folder.</summary>
    public static void RemovePhoto(Photo photo)
    {
        Project? project = App.Project;
        if (project == null) return;

        project.Photos.Remove(photo);
        if (project.Web.HeroPhotoId == photo.Id) project.Web.HeroPhotoId = null;
        try
        {
            string file = App.AbsPath(photo.File);
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Photo file could not be deleted: {e.Message}");
        }
        App.NotifyPhotosChanged();
    }

    /// <summary>Absolute path of a photo's image file.</summary>
    public static string PhotoPath(Photo photo) => App.AbsPath(photo.File);

    /// <summary>
    /// Saves the current 3D view as the project's render ("web/render.png").
    /// Returns the absolute path, or null when no project is open or nothing is drawn.
    /// </summary>
    public static string? SaveRender()
    {
        if (App.Project == null || RenderProvider == null) return null;
        Image? image = RenderProvider();
        if (image == null || image.IsEmpty()) return null;

        string path = App.AbsPath(RenderFile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Error result = image.SavePng(path);
        if (result != Error.Ok) return null;

        App.NotifyWebChanged();
        return path;
    }

    /// <summary>Absolute path of the saved render when it exists, else null.</summary>
    public static string? RenderPath()
    {
        if (App.Project == null) return null;
        string path = App.AbsPath(RenderFile);
        return File.Exists(path) ? path : null;
    }
}
