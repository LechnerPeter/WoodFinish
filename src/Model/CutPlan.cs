using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WoodFinish.Model;

/// <summary>Sawing parameters of a project.</summary>
public sealed class CutSettings
{
    /// <summary>Width of the saw cut in mm, kept free between neighbouring parts.</summary>
    public float Kerf { get; set; } = 3f;

    /// <summary>Unusable strip along every edge of a board in mm (rough or damaged edges).</summary>
    public float EdgeTrim { get; set; } = 0f;

    /// <summary>Extra length added to every part when cutting, trimmed off later.</summary>
    public float OversizeLength { get; set; } = 0f;

    /// <summary>Extra width added to every part when cutting.</summary>
    public float OversizeWidth { get; set; } = 0f;

    /// <summary>Extra width per strip of a glued-up panel, lost when jointing the edges.</summary>
    public float GlueUpAllowance { get; set; } = 3f;

    /// <summary>Use boards from stock before buying new ones.</summary>
    public bool UseStockFirst { get; set; } = true;

    /// <summary>Allow turning parts 90° on the board when their material has no grain.</summary>
    public bool AllowRotation { get; set; } = true;
}

public enum BoardSource
{
    /// <summary>A board the user already has (see <see cref="BoardLayout.StockBoardId"/>).</summary>
    Stock,

    /// <summary>A board that has to be bought.</summary>
    Buy,
}

/// <summary>
/// One piece to cut, positioned on a board. Board coordinates: origin in one corner,
/// X runs along the board's length, Y along its width, both in mm.
/// </summary>
public sealed class Placement
{
    public string PartId { get; set; } = "";

    /// <summary>0-based strip number when the part is glued up from several strips, else 0.</summary>
    public int Strip { get; set; }

    /// <summary>Number of strips the part consists of (1 for a normal part).</summary>
    public int StripCount { get; set; } = 1;

    /// <summary>Position of the piece's corner nearest the board origin.</summary>
    public float X { get; set; }

    public float Y { get; set; }

    /// <summary>Size of the piece along the board's length, including oversize, excluding kerf.</summary>
    public float SizeX { get; set; }

    /// <summary>Size of the piece along the board's width.</summary>
    public float SizeY { get; set; }

    /// <summary>False: the part's length (grain) runs along the board's length. True: turned 90°.</summary>
    public bool Rotated { get; set; }

    /// <summary>True once the user has moved this piece by hand.</summary>
    public bool Manual { get; set; }
}

/// <summary>One physical board or sheet with the pieces cut from it.</summary>
public sealed class BoardLayout
{
    public string Id { get; set; } = "";
    public string MaterialId { get; set; } = "";
    public BoardSource Source { get; set; } = BoardSource.Buy;

    /// <summary>Inventory board this layout uses, when <see cref="Source"/> is Stock.</summary>
    public string? StockBoardId { get; set; }

    /// <summary>Text shown above the diagram, e.g. "Birch plywood 18 mm, stock: Offcut from wardrobe".</summary>
    public string Label { get; set; } = "";

    public float Length { get; set; }
    public float Width { get; set; }
    public float Thickness { get; set; }

    /// <summary>Price in EUR when the board has to be bought, else 0.</summary>
    public double Price { get; set; }

    public List<Placement> Placements { get; set; } = new();

    [JsonIgnore] public float Area => Length * Width;
}

/// <summary>Result of planning all board parts of a project onto boards.</summary>
public sealed class CutPlan
{
    public List<BoardLayout> Boards { get; set; } = new();

    /// <summary>Parts that could not be placed (no material, too large for any board, no buy size defined).</summary>
    public List<string> UnplacedPartIds { get; set; } = new();

    /// <summary>Readable explanations for unplaced parts and other problems.</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>ISO 8601 UTC time the plan was generated.</summary>
    public string GeneratedUtc { get; set; } = "";
}
