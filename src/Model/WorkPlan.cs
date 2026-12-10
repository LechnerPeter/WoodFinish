using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WoodFinish.Model;

/// <summary>Where a list entry came from. Stored as text in project.json.</summary>
public static class PlanSource
{
    public const string Manual = "manual";
    public const string Ai = "ai";
    public const string CutPlan = "cutplan";
}

/// <summary>
/// One step of the build. Named WorkTask because System.Threading.Tasks.Task exists.
/// The order of tasks is their order in <see cref="Project.Tasks"/>.
/// </summary>
public sealed class WorkTask
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>How to do it: settings, sequence, things to watch out for.</summary>
    public string Description { get; set; } = "";

    /// <summary>Stage of the build, e.g. "Preparation", "Milling", "Joinery", "Assembly", "Finishing".</summary>
    public string Phase { get; set; } = "";

    public int EstimatedMinutes { get; set; }

    /// <summary>Names of the tools this step needs.</summary>
    public List<string> Tools { get; set; } = new();

    /// <summary>Ids of the parts this step works on. Empty when it concerns the whole piece.</summary>
    public List<string> PartIds { get; set; } = new();

    public bool Done { get; set; }

    /// <summary>Date the task was ticked off, "yyyy-MM-dd", or null.</summary>
    public string? DoneDate { get; set; }

    /// <summary>The user's own notes on how it went. These go into the web page.</summary>
    public string Notes { get; set; } = "";

    /// <summary>One of <see cref="PlanSource"/>.</summary>
    public string Source { get; set; } = PlanSource.Manual;
}

public sealed class ShoppingItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>"Wood", "Hardware", "Glue", "Finish", "Abrasives", "Tool" or "Other".</summary>
    public string Category { get; set; } = "Other";

    public double Quantity { get; set; } = 1;
    public string Unit { get; set; } = "pcs";

    /// <summary>Size, grade or type, e.g. "2500 × 1250 × 18 mm" or "4 × 40 mm, countersunk".</summary>
    public string Spec { get; set; } = "";

    /// <summary>Estimated price per unit in EUR. 0 means unknown.</summary>
    public double UnitPrice { get; set; }

    public bool Bought { get; set; }

    /// <summary>One of <see cref="PlanSource"/>. Entries from the cut plan are replaced when the plan is regenerated.</summary>
    public string Source { get; set; } = PlanSource.Manual;

    /// <summary>Material this entry buys, for board entries.</summary>
    public string? MaterialId { get; set; }

    public string Notes { get; set; } = "";

    [JsonIgnore] public double Total => Quantity * UnitPrice;
}

/// <summary>A tool the project needs, matched against the tools the user owns.</summary>
public sealed class ToolNeed
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>What it is used for in this project.</summary>
    public string Purpose { get; set; } = "";

    /// <summary>False when the job can reasonably be done without it.</summary>
    public bool Essential { get; set; } = true;

    public bool Owned { get; set; }

    /// <summary>Id of the matching <see cref="ToolItem"/> in the inventory when owned.</summary>
    public string? InventoryToolId { get; set; }

    /// <summary>What to use instead when the tool is not owned.</summary>
    public string Alternative { get; set; } = "";

    public string Notes { get; set; } = "";

    /// <summary>One of <see cref="PlanSource"/>.</summary>
    public string Source { get; set; } = PlanSource.Manual;
}
