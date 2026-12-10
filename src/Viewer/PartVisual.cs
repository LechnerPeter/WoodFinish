using Godot;
using WoodFinish.Geometry;
using WoodFinish.Model;

namespace WoodFinish.Viewer;

/// <summary>How a part's surface should look.</summary>
public sealed class WoodLook
{
    /// <summary>False while the part has no material: it is drawn in a neutral colour without grain.</summary>
    public bool Assigned;

    public MaterialKind Kind = MaterialKind.SolidWood;
    public Color Base = new(0.72f, 0.72f, 0.74f);
    public Color Grain = new(0.55f, 0.55f, 0.58f);

    /// <summary>1 is natural size; larger values stretch the figure.</summary>
    public float GrainScale = 1f;

    /// <summary>Optional photo of the surface (absolute path). Empty means procedural wood.</summary>
    public string TexturePath = "";

    /// <summary>Look of a part without a material, tinted with the colour from the CAD file when there is one.</summary>
    public static WoodLook Unassigned(string? importColorHex)
    {
        var look = new WoodLook();
        if (!string.IsNullOrWhiteSpace(importColorHex) && Color.HtmlIsValid(importColorHex))
        {
            look.Base = new Color(importColorHex);
            look.Grain = look.Base.Darkened(0.2f);
        }
        return look;
    }

    public static WoodLook From(MaterialDef material)
    {
        return new WoodLook
        {
            Assigned = true,
            Kind = material.Kind,
            Base = Color.HtmlIsValid(material.ColorHex) ? new Color(material.ColorHex) : new Color(0.79f, 0.64f, 0.42f),
            Grain = Color.HtmlIsValid(material.GrainColorHex) ? new Color(material.GrainColorHex) : new Color(0.56f, 0.42f, 0.23f),
            GrainScale = material.GrainScale <= 0f ? 1f : material.GrainScale,
            TexturePath = material.TexturePath ?? "",
        };
    }
}

/// <summary>Everything the 3D viewport needs to draw one part. Lengths in mm, model space.</summary>
public sealed class PartVisual
{
    public string PartId = "";
    public MeshData Mesh = MeshData.Empty;

    public Vector3 Center;
    public Vector3 AxisLength = new(1, 0, 0);
    public Vector3 AxisWidth = new(0, 1, 0);
    public Vector3 AxisThickness = new(0, 0, 1);
    public float Length;
    public float Width;
    public float Thickness;

    public WoodLook Look = new();

    /// <summary>Drawn faded (parts of kind Ignored).</summary>
    public bool Dimmed;

    /// <summary>
    /// Where the part lies on the board it is cut from, in mm (board X along the board's length).
    /// Feeding this into the wood pattern makes the grain run on across neighbouring parts of one board.
    /// Zero while the part is not in a cut plan.
    /// </summary>
    public Vector2 BoardOffset;

    /// <summary>True when the part lies turned 90° on its board.</summary>
    public bool BoardRotated;

    /// <summary>Stable pseudo-random number 0..1000 per board (per part while unplanned), so every board has its own figure.</summary>
    public float BoardSeed;
}
