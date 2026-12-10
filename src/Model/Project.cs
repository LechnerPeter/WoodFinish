using System.Collections.Generic;

namespace WoodFinish.Model;

/// <summary>Which model axis points up. CAD programs mostly use Z, Godot uses Y.</summary>
public enum UpAxis
{
    Z,
    Y,
}

/// <summary>A photo of the build. The image file is copied into the project folder.</summary>
public sealed class Photo
{
    public string Id { get; set; } = "";

    /// <summary>File relative to the project folder, e.g. "photos/glue-up-1.jpg".</summary>
    public string File { get; set; } = "";

    public string Caption { get; set; } = "";

    /// <summary>Task this photo documents, or null for a general photo of the project.</summary>
    public string? TaskId { get; set; }

    /// <summary>Whether the photo may appear on the website.</summary>
    public bool OnWebsite { get; set; } = true;

    /// <summary>ISO 8601 UTC time the photo was added.</summary>
    public string AddedUtc { get; set; } = "";
}

/// <summary>The project's page on the Hugo website.</summary>
public sealed class WebPageInfo
{
    /// <summary>File name stem of the page, e.g. "gartentisch". Empty until the user sets it.</summary>
    public string Slug { get; set; } = "";

    public string TitleEn { get; set; } = "";
    public string TitleDe { get; set; } = "";

    public bool Draft { get; set; }

    /// <summary>Hugo sort weight in the section list. 0 means "place after the last existing page".</summary>
    public int Weight { get; set; }

    /// <summary>Page date "yyyy-MM-dd". Empty means today when the page is first written.</summary>
    public string DateIso { get; set; } = "";

    /// <summary>Photo used as the card image in the section list. Null means the 3D render of the model.</summary>
    public string? HeroPhotoId { get; set; }

    /// <summary>Page body in Markdown (without front matter), English.</summary>
    public string MarkdownEn { get; set; } = "";

    /// <summary>Page body in Markdown, German.</summary>
    public string MarkdownDe { get; set; } = "";

    /// <summary>Things the user wants the page to mention, given to Claude.</summary>
    public string ExtraNotes { get; set; } = "";

    /// <summary>ISO 8601 UTC time the page was last written into the website folder, or null.</summary>
    public string? LastWrittenUtc { get; set; }

    /// <summary>Files written by the last export, relative to the website repo, with forward slashes.</summary>
    public List<string> LastWrittenFiles { get; set; } = new();
}

/// <summary>
/// One woodworking project. Saved as project.json in its own folder together with
/// "model/" (copy of the CAD file), "parts/" (meshes), "photos/" and "web/" (renders).
/// </summary>
public sealed class Project
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "New project";

    /// <summary>What is being built and why. Goes into the prompts and onto the web page.</summary>
    public string Goals { get; set; } = "";

    /// <summary>How many of the finished piece are built (15 identical chairs). At least 1.</summary>
    public int Quantity { get; set; } = 1;

    /// <summary>Joinery, finish, constraints, preferences: context for Claude when planning.</summary>
    public string Notes { get; set; } = "";

    public string CreatedUtc { get; set; } = "";
    public string ModifiedUtc { get; set; } = "";

    /// <summary>Copy of the imported CAD file, relative to the project folder, e.g. "model/table.3mf".</summary>
    public string SourceFile { get; set; } = "";

    public UpAxis UpAxis { get; set; } = UpAxis.Z;

    public List<Part> Parts { get; set; } = new();
    public CutSettings Cut { get; set; } = new();

    /// <summary>Null until the cut plan has been generated.</summary>
    public CutPlan? CutPlan { get; set; }

    public List<WorkTask> Tasks { get; set; } = new();
    public List<ShoppingItem> Shopping { get; set; } = new();
    public List<ToolNeed> Tools { get; set; } = new();

    /// <summary>Claude's short explanation of the approach behind its last plan. Empty when there is none.</summary>
    public string PlanSummary { get; set; } = "";

    public List<Photo> Photos { get; set; } = new();
    public WebPageInfo Web { get; set; } = new();
}
