using System.IO;
using System.Linq;
using Godot;

namespace WoodFinish.Core;

/// <summary>Where the app keeps its files. None of these are inside the source repo.</summary>
public static class AppPaths
{
    public const string ProjectFileName = "project.json";

    /// <summary>
    /// Optional: when the WOODFINISH_HOME environment variable names a folder, settings and data live there
    /// instead of the usual places. For a portable copy, and for trying things without touching real projects.
    /// </summary>
    private static string? Home
    {
        get
        {
            string? home = System.Environment.GetEnvironmentVariable("WOODFINISH_HOME");
            return string.IsNullOrWhiteSpace(home) ? null : home.Trim();
        }
    }

    /// <summary>%APPDATA%\WoodFinish: settings and the encrypted API key.</summary>
    public static string SettingsDir => Home ?? OS.GetUserDataDir();

    public static string SettingsFile => Path.Combine(SettingsDir, "settings.json");

    public static string DefaultDataDir => Home != null
        ? Path.Combine(Home, "data")
        : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "WoodFinish");

    /// <summary>Folder for projects, inventory and materials: the one from the settings, else Documents\WoodFinish.</summary>
    public static string DataDir =>
        string.IsNullOrWhiteSpace(App.Settings.DataDir) ? DefaultDataDir : App.Settings.DataDir;

    public static string ProjectsDir => Path.Combine(DataDir, "projects");
    public static string InventoryFile => Path.Combine(DataDir, "inventory.json");
    public static string MaterialsFile => Path.Combine(DataDir, "materials.json");

    /// <summary>Turns any text into a usable file or folder name.</summary>
    public static string SafeName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string((name ?? "").Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "project" : cleaned;
    }

    /// <summary>The path itself when free, else the path with " 2", " 3", ... appended (before the extension for files).</summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path) ?? "";
        string stem = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int n = 2; ; n++)
        {
            string candidate = Path.Combine(dir, $"{stem} {n}{ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }
}
