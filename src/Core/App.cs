using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WoodFinish.Geometry;
using WoodFinish.Model;

namespace WoodFinish.Core;

/// <summary>A project folder found in the data directory.</summary>
public sealed class ProjectEntry
{
    public string Name = "";
    public string Dir = "";
    public string ModifiedUtc = "";
    public int PartCount;
}

/// <summary>
/// The one place that holds the app's state: settings, the material library, the inventory,
/// the open project and the selection. UI code reads from here and listens to the events.
///
/// Rules:
///  - Main thread only.
///  - After changing data, call the matching Notify... method. It saves what needs saving
///    (library files at once, the project on the next autosave) and raises the event.
///  - A tab refreshes itself on the events for the data it shows and on <see cref="ProjectChanged"/>.
/// </summary>
public static class App
{
    public static AppSettings Settings { get; private set; } = new();
    public static Inventory Inventory { get; private set; } = new();
    public static List<MaterialDef> Materials { get; private set; } = new();

    /// <summary>The open project, or null.</summary>
    public static Project? Project { get; private set; }

    /// <summary>Absolute folder of the open project, or empty.</summary>
    public static string ProjectDir { get; private set; } = "";

    public static bool HasProject => Project != null;

    /// <summary>True when the project has changes that are not yet on disk.</summary>
    public static bool Dirty { get; private set; }

    /// <summary>True while a long operation started with <see cref="RunBusyAsync"/> is running.</summary>
    public static bool IsBusy { get; private set; }

    // ---- events -------------------------------------------------------------------------------

    /// <summary>Another project (or none) became the open project. Everything must be redrawn.</summary>
    public static event Action? ProjectChanged;

    /// <summary>Name, goals or notes of the project were edited.</summary>
    public static event Action? ProjectInfoChanged;

    /// <summary>Parts were added, removed or edited (name, kind, material, sizes, grain).</summary>
    public static event Action? PartsChanged;

    public static event Action? MaterialsChanged;
    public static event Action? InventoryChanged;
    public static event Action? CutPlanChanged;

    /// <summary>Tasks, shopping list or tools list changed.</summary>
    public static event Action? PlanChanged;

    public static event Action? PhotosChanged;

    /// <summary>The web page data of the project changed.</summary>
    public static event Action? WebChanged;

    public static event Action? SelectionChanged;
    public static event Action? SettingsChanged;

    /// <summary>Text for the status bar.</summary>
    public static event Action<string>? StatusChanged;

    /// <summary>An error to show to the user: title and message.</summary>
    public static event Action<string, string>? ErrorReported;

    /// <summary>A long operation started (true, label) or ended (false, "").</summary>
    public static event Action<bool, string>? BusyChanged;

    // ---- start-up -----------------------------------------------------------------------------

    /// <summary>Loads settings, material library and inventory. Called once by Main before any UI is built.</summary>
    public static void Init()
    {
        Settings = SettingsStore.Load();
        LoadLibrary();
    }

    /// <summary>(Re)loads the material library and the inventory from the data folder, creating defaults on first run.</summary>
    public static void LoadLibrary()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        Directory.CreateDirectory(AppPaths.ProjectsDir);

        Inventory = LoadOrBackup<Inventory>(AppPaths.InventoryFile) ?? new Inventory();
        Inventory.Tools ??= new List<ToolItem>();
        Inventory.Boards ??= new List<StockBoard>();
        Inventory.Supplies ??= new List<SupplyItem>();

        List<MaterialDef>? materials = LoadOrBackup<List<MaterialDef>>(AppPaths.MaterialsFile);
        if (materials == null)
        {
            materials = MaterialDef.Defaults();
            Json.Save(AppPaths.MaterialsFile, materials);
        }
        if (!materials.Any(m => m.Kind == MaterialKind.Veneer))
        {
            // Libraries from before veneer existed get the starter veneers once.
            materials.AddRange(MaterialDef.Veneers());
            Json.Save(AppPaths.MaterialsFile, materials);
        }
        Materials = materials;

        Raise(MaterialsChanged);
        Raise(InventoryChanged);
    }

    /// <summary>
    /// Reads a library file. A damaged file is renamed aside (never overwritten) and reported,
    /// and null is returned so the caller starts fresh.
    /// </summary>
    private static T? LoadOrBackup<T>(string path) where T : class
    {
        try
        {
            return Json.Load<T>(path);
        }
        catch (Exception e)
        {
            string backup = path + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Move(path, backup); } catch (Exception) { /* keep going with defaults */ }
            ReportError("A data file could not be read",
                $"{Path.GetFileName(path)} is damaged and was set aside as {Path.GetFileName(backup)}.\n\n{e.Message}");
            return null;
        }
    }

    // ---- selection ----------------------------------------------------------------------------

    private static readonly List<string> _selection = new();

    /// <summary>Ids of the selected parts, in selection order.</summary>
    public static IReadOnlyList<string> SelectedPartIds => _selection;

    public static void SetSelection(IEnumerable<string> partIds)
    {
        List<string> next = partIds.Distinct().ToList();
        if (next.SequenceEqual(_selection)) return;
        _selection.Clear();
        _selection.AddRange(next);
        Raise(SelectionChanged);
    }

    /// <summary>The selected parts of the open project.</summary>
    public static List<Part> SelectedParts()
    {
        if (Project == null) return new List<Part>();
        return Project.Parts.Where(p => _selection.Contains(p.Id)).ToList();
    }

    // ---- change notifications -----------------------------------------------------------------

    public static void MarkDirty()
    {
        if (Project != null) Dirty = true;
    }

    public static void NotifyProjectInfoChanged() { MarkDirty(); Raise(ProjectInfoChanged); }
    public static void NotifyPartsChanged() { MarkDirty(); Raise(PartsChanged); }
    public static void NotifyCutPlanChanged() { MarkDirty(); Raise(CutPlanChanged); }
    public static void NotifyPlanChanged() { MarkDirty(); Raise(PlanChanged); }
    public static void NotifyPhotosChanged() { MarkDirty(); Raise(PhotosChanged); }
    public static void NotifyWebChanged() { MarkDirty(); Raise(WebChanged); }

    /// <summary>Saves the material library and tells everyone.</summary>
    public static void NotifyMaterialsChanged()
    {
        TrySave("the material library", () => Json.Save(AppPaths.MaterialsFile, Materials));
        Raise(MaterialsChanged);
    }

    /// <summary>Saves the inventory and tells everyone.</summary>
    public static void NotifyInventoryChanged()
    {
        TrySave("the inventory", () => Json.Save(AppPaths.InventoryFile, Inventory));
        Raise(InventoryChanged);
    }

    /// <summary>Saves the settings and tells everyone.</summary>
    public static void NotifySettingsChanged()
    {
        TrySave("the settings", () => SettingsStore.Save(Settings));
        Raise(SettingsChanged);
    }

    private static void TrySave(string what, Action save)
    {
        try { save(); }
        catch (Exception e) { ReportError($"Could not save {what}", e); }
    }

    // ---- lookups ------------------------------------------------------------------------------

    public static MaterialDef? FindMaterial(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        return Materials.FirstOrDefault(m => m.Id == id);
    }

    public static Part? FindPart(string? id)
    {
        if (Project == null || string.IsNullOrEmpty(id)) return null;
        return Project.Parts.FirstOrDefault(p => p.Id == id);
    }

    public static WorkTask? FindTask(string? id)
    {
        if (Project == null || string.IsNullOrEmpty(id)) return null;
        return Project.Tasks.FirstOrDefault(t => t.Id == id);
    }

    /// <summary>Name of a part for display, or "(deleted part)" when the id is unknown.</summary>
    public static string PartName(string partId) => FindPart(partId)?.Name ?? "(deleted part)";

    /// <summary>Name of a material for display, or "No material".</summary>
    public static string MaterialName(string? materialId) => FindMaterial(materialId)?.Name ?? "No material";

    /// <summary>Absolute path of a file given relative to the project folder.</summary>
    public static string AbsPath(string projectRelative) =>
        Path.GetFullPath(Path.Combine(ProjectDir, projectRelative.Replace('/', Path.DirectorySeparatorChar)));

    private static readonly Dictionary<string, MeshData> _meshCache = new();

    /// <summary>Triangles of a part, loaded from the project folder on first use. Empty when the file is missing.</summary>
    public static MeshData GetMesh(Part part)
    {
        if (_meshCache.TryGetValue(part.Id, out MeshData? cached)) return cached;

        MeshData mesh;
        try
        {
            mesh = MeshIO.Load(AbsPath(part.MeshFile));
        }
        catch (Exception e)
        {
            GD.PushWarning($"Mesh of part '{part.Name}' could not be loaded: {e.Message}");
            mesh = MeshData.Empty;
        }
        _meshCache[part.Id] = mesh;
        return mesh;
    }

    /// <summary>Puts a freshly imported mesh into the cache so it is not read back from disk.</summary>
    public static void CacheMesh(string partId, MeshData mesh) => _meshCache[partId] = mesh;

    public static void ClearMeshCache() => _meshCache.Clear();

    // ---- project lifecycle --------------------------------------------------------------------

    /// <summary>Creates a new, empty project in its own folder under the data folder and opens it.</summary>
    public static void NewProject(string name)
    {
        SaveIfDirty();
        name = string.IsNullOrWhiteSpace(name) ? "New project" : name.Trim();
        string dir = AppPaths.Unique(Path.Combine(AppPaths.ProjectsDir, AppPaths.SafeName(name)));
        Directory.CreateDirectory(dir);

        var project = new Project
        {
            Id = Ids.New("prj"),
            Name = name,
            CreatedUtc = Ids.NowUtc(),
            ModifiedUtc = Ids.NowUtc(),
        };
        project.Web.TitleEn = name;
        project.Web.TitleDe = name;

        SetProject(project, dir);
        SaveProject();
        Status($"Created project \"{name}\".");
    }

    /// <summary>Opens the project in the given folder. Throws when there is no readable project.json.</summary>
    public static void OpenProject(string dir)
    {
        SaveIfDirty();
        string file = Path.Combine(dir, AppPaths.ProjectFileName);
        Project project = Json.Load<Project>(file)
            ?? throw new FileNotFoundException($"There is no {AppPaths.ProjectFileName} in '{dir}'.");
        Normalize(project);
        SetProject(project, dir);
        Status($"Opened \"{project.Name}\".");
    }

    /// <summary>Writes project.json of the open project.</summary>
    public static void SaveProject()
    {
        if (Project == null) return;
        Project.ModifiedUtc = Ids.NowUtc();
        Json.Save(Path.Combine(ProjectDir, AppPaths.ProjectFileName), Project);
        Dirty = false;
    }

    /// <summary>Saves the project when it has unsaved changes. Errors are reported, not thrown.</summary>
    public static void SaveIfDirty()
    {
        if (!Dirty || Project == null) return;
        TrySave("the project", SaveProject);
    }

    public static void CloseProject()
    {
        SaveIfDirty();
        SetProject(null, "");
    }

    /// <summary>Projects in the data folder, most recently changed first.</summary>
    public static List<ProjectEntry> ListProjects()
    {
        var list = new List<ProjectEntry>();
        if (!Directory.Exists(AppPaths.ProjectsDir)) return list;

        foreach (string dir in Directory.GetDirectories(AppPaths.ProjectsDir))
        {
            string file = Path.Combine(dir, AppPaths.ProjectFileName);
            if (!File.Exists(file)) continue;
            try
            {
                Project? p = Json.Load<Project>(file);
                if (p == null) continue;
                list.Add(new ProjectEntry
                {
                    Name = p.Name,
                    Dir = dir,
                    ModifiedUtc = p.ModifiedUtc,
                    PartCount = p.Parts?.Count ?? 0,
                });
            }
            catch (Exception)
            {
                // A damaged project is simply not offered; the folder stays untouched.
            }
        }
        return list.OrderByDescending(e => e.ModifiedUtc, StringComparer.Ordinal).ToList();
    }

    private static void SetProject(Project? project, string dir)
    {
        Project = project;
        ProjectDir = dir;
        Dirty = false;
        _meshCache.Clear();
        _selection.Clear();

        Settings.LastProjectDir = dir;
        TrySave("the settings", () => SettingsStore.Save(Settings));

        Raise(ProjectChanged);
        Raise(SelectionChanged);
    }

    /// <summary>Fills in anything an older or hand-edited project file left out, so the rest of the app never sees null lists.</summary>
    private static void Normalize(Project p)
    {
        p.Parts ??= new List<Part>();
        p.Cut ??= new CutSettings();
        p.Tasks ??= new List<WorkTask>();
        p.Shopping ??= new List<ShoppingItem>();
        p.Tools ??= new List<ToolNeed>();
        p.Photos ??= new List<Photo>();
        p.Web ??= new WebPageInfo();
        p.Web.LastWrittenFiles ??= new List<string>();
        foreach (WorkTask t in p.Tasks)
        {
            t.Tools ??= new List<string>();
            t.PartIds ??= new List<string>();
        }
        if (p.CutPlan != null)
        {
            p.CutPlan.Boards ??= new List<BoardLayout>();
            p.CutPlan.UnplacedPartIds ??= new List<string>();
            p.CutPlan.Warnings ??= new List<string>();
            foreach (BoardLayout b in p.CutPlan.Boards) b.Placements ??= new List<Placement>();
        }
    }

    // ---- status, errors, long operations ------------------------------------------------------

    /// <summary>Shows a line in the status bar.</summary>
    public static void Status(string text)
    {
        if (StatusChanged == null) return;
        foreach (Action<string> handler in StatusChanged.GetInvocationList().Cast<Action<string>>())
        {
            try { handler(text); }
            catch (Exception e) { GD.PushError($"Status handler failed: {e}"); }
        }
    }

    /// <summary>Shows an error dialog (through Main) and logs it.</summary>
    public static void ReportError(string title, Exception error) => ReportError(title, Describe(error));

    public static void ReportError(string title, string message)
    {
        GD.PushError($"{title}: {message}");
        if (ErrorReported == null) return;
        foreach (Action<string, string> handler in ErrorReported.GetInvocationList().Cast<Action<string, string>>())
        {
            try { handler(title, message); }
            catch (Exception e) { GD.PushError($"Error handler failed: {e}"); }
        }
    }

    /// <summary>The message of an exception without the wrappers async code adds.</summary>
    public static string Describe(Exception error)
    {
        Exception e = error;
        while (e is AggregateException or System.Reflection.TargetInvocationException && e.InnerException != null)
            e = e.InnerException;
        return e.Message;
    }

    /// <summary>
    /// Runs a long operation (import, Claude call, publish) with the busy indicator on.
    /// Exceptions are shown to the user under <paramref name="errorTitle"/> and not rethrown.
    /// Returns true when the work completed without an exception.
    /// Use from UI event handlers: <c>await App.RunBusyAsync("Importing…", "Import failed", async () => { ... });</c>
    /// </summary>
    public static async Task<bool> RunBusyAsync(string label, string errorTitle, Func<Task> work)
    {
        if (IsBusy)
        {
            Status("Please wait until the current operation has finished.");
            return false;
        }

        IsBusy = true;
        RaiseBusy(true, label);
        Status(label);
        try
        {
            await work();
            return true;
        }
        catch (OperationCanceledException)
        {
            Status("Cancelled.");
            return false;
        }
        catch (Exception e)
        {
            ReportError(errorTitle, e);
            return false;
        }
        finally
        {
            IsBusy = false;
            RaiseBusy(false, "");
        }
    }

    private static void RaiseBusy(bool busy, string label)
    {
        if (BusyChanged == null) return;
        foreach (Action<bool, string> handler in BusyChanged.GetInvocationList().Cast<Action<bool, string>>())
        {
            try { handler(busy, label); }
            catch (Exception e) { GD.PushError($"Busy handler failed: {e}"); }
        }
    }

    /// <summary>Calls every subscriber even when one of them throws, so one broken view cannot stop the others.</summary>
    private static void Raise(Action? handlers)
    {
        if (handlers == null) return;
        foreach (Action handler in handlers.GetInvocationList().Cast<Action>())
        {
            try { handler(); }
            catch (Exception e) { GD.PushError($"Event handler failed: {e}"); }
        }
    }
}
