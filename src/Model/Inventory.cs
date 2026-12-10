using System.Collections.Generic;

namespace WoodFinish.Model;

/// <summary>A tool the user owns.</summary>
public sealed class ToolItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Free text grouping, e.g. "Saws", "Routing", "Clamps", "Measuring".</summary>
    public string Category { get; set; } = "";

    public string Notes { get; set; } = "";
}

/// <summary>A board, sheet or offcut the user has in stock.</summary>
public sealed class StockBoard
{
    public string Id { get; set; } = "";

    /// <summary>Material of this board. Boards without a material are never used by the cut planner.</summary>
    public string? MaterialId { get; set; }

    /// <summary>What the user calls it, e.g. "Offcut from wardrobe".</summary>
    public string Label { get; set; } = "";

    public float Length { get; set; }
    public float Width { get; set; }
    public float Thickness { get; set; }

    /// <summary>How many identical pieces are in stock.</summary>
    public int Quantity { get; set; } = 1;

    /// <summary>Where it is stored.</summary>
    public string Location { get; set; } = "";

    public string Notes { get; set; } = "";

    /// <summary>Optional photo of the board face (absolute path), shown behind the parts in the cut plan.</summary>
    public string PhotoPath { get; set; } = "";
}

/// <summary>Glue, screws, finishes, sandpaper and other consumables in stock.</summary>
public sealed class SupplyItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Free text grouping, e.g. "Hardware", "Glue", "Finish", "Abrasives".</summary>
    public string Category { get; set; } = "";

    public double Quantity { get; set; } = 1;

    /// <summary>"pcs", "ml", "g", "m", "sheets", ...</summary>
    public string Unit { get; set; } = "pcs";

    public string Notes { get; set; } = "";
}

/// <summary>Everything the user already owns. One file shared by all projects.</summary>
public sealed class Inventory
{
    public List<ToolItem> Tools { get; set; } = new();
    public List<StockBoard> Boards { get; set; } = new();
    public List<SupplyItem> Supplies { get; set; } = new();
}
