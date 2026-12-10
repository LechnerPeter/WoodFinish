using System;
using System.Text.Json.Serialization;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Model;

/// <summary>How a part is obtained.</summary>
public enum PartKind
{
    /// <summary>Cut from a board or sheet: appears in the cut plan.</summary>
    Board,

    /// <summary>Bought ready-made (hinge, leg, metal bracket): goes on the shopping list, not on a board.</summary>
    Purchased,

    /// <summary>Shown in 3D but left out of every list (a wall, a reference body).</summary>
    Ignored,
}

/// <summary>
/// One solid of the imported model. Saved inside project.json; its triangles live in <see cref="MeshFile"/>.
/// All lengths are millimetres, in model space.
/// </summary>
public sealed class Part
{
    public string Id { get; set; } = "";

    /// <summary>Name shown to the user. Starts as the name from the CAD file and can be edited.</summary>
    public string Name { get; set; } = "";

    /// <summary>Name as it came from the CAD file. Used to keep assignments when the model is imported again.</summary>
    public string SourceName { get; set; } = "";

    public PartKind Kind { get; set; } = PartKind.Board;

    /// <summary>Id of a <see cref="MaterialDef"/> in the material library, or null while unassigned.</summary>
    public string? MaterialId { get; set; }

    /// <summary>Mesh file relative to the project folder, e.g. "parts/p001.mesh" (see MeshIO).</summary>
    public string MeshFile { get; set; } = "";

    /// <summary>Centre of the part's oriented box, [x, y, z].</summary>
    public float[] Center { get; set; } = { 0, 0, 0 };

    /// <summary>Unit vector of the grain direction, [x, y, z].</summary>
    public float[] AxisLength { get; set; } = { 1, 0, 0 };

    public float[] AxisWidth { get; set; } = { 0, 1, 0 };

    /// <summary>Always AxisLength × AxisWidth.</summary>
    public float[] AxisThickness { get; set; } = { 0, 0, 1 };

    /// <summary>Size along the grain. Usually the longest side, but the user may turn the grain.</summary>
    public float Length { get; set; }

    public float Width { get; set; }

    public float Thickness { get; set; }

    /// <summary>Volume of the solid in mm³, 0 when the mesh is not closed.</summary>
    public float Volume { get; set; }

    /// <summary>Solid volume divided by box volume. Below about 0.9 the part is not a plain rectangular board.</summary>
    public float FillRatio { get; set; } = 1f;

    /// <summary>
    /// Whether the part may be turned 90° on the board. Null means "follow the material":
    /// allowed when the material has no grain.
    /// </summary>
    public bool? AllowRotation { get; set; }

    /// <summary>
    /// A panel wider than any board is glued up from strips. 1 means the part is cut in one piece;
    /// n means it is cut as n strips of Width / n (plus the glue-up allowance) and glued together.
    /// </summary>
    public int GlueUpStrips { get; set; } = 1;

    public string Notes { get; set; } = "";

    /// <summary>Colour stored in the CAD file ("#rrggbb"), shown while no material is assigned.</summary>
    public string? ImportColor { get; set; }

    [JsonIgnore] public Vector3 CenterV => Vec.ToV3(Center);
    [JsonIgnore] public Vector3 AxisLengthV => Vec.ToV3(AxisLength);
    [JsonIgnore] public Vector3 AxisWidthV => Vec.ToV3(AxisWidth);
    [JsonIgnore] public Vector3 AxisThicknessV => Vec.ToV3(AxisThickness);

    /// <summary>True when the part is clearly not a plain rectangular board (curved, mitred, with cut-outs).</summary>
    [JsonIgnore] public bool IsIrregular => Volume > 0f && FillRatio < 0.9f;

    /// <summary>Copies a measured box into this part, rounding sizes to 0.01 mm to hide float noise.</summary>
    public void ApplyBox(BoxFit fit)
    {
        Center = Vec.ToArr(fit.Center);
        AxisLength = Vec.ToArr(fit.AxisLength);
        AxisWidth = Vec.ToArr(fit.AxisWidth);
        AxisThickness = Vec.ToArr(fit.AxisThickness);
        Length = Round(fit.Length);
        Width = Round(fit.Width);
        Thickness = Round(fit.Thickness);
        Volume = fit.Volume;
        FillRatio = fit.FillRatio;
    }

    /// <summary>Turns the grain 90° within the face: what was the width becomes the length.</summary>
    public void SwapLengthWidth()
    {
        (AxisLength, AxisWidth) = (AxisWidth, AxisLength);
        (Length, Width) = (Width, Length);
        FixThicknessAxis();
    }

    /// <summary>
    /// Picks a different side as the face: (Length, Width, Thickness) becomes (Width, Thickness, Length).
    /// Pressing it three times returns to the start. Useful for square stock where the fit cannot know the face.
    /// </summary>
    public void CycleAxes()
    {
        (AxisLength, AxisWidth, AxisThickness) = (AxisWidth, AxisThickness, AxisLength);
        (Length, Width, Thickness) = (Width, Thickness, Length);
        FixThicknessAxis();
    }

    private void FixThicknessAxis()
    {
        AxisThickness = Vec.ToArr(AxisLengthV.Cross(AxisWidthV).Normalized());
    }

    private static float Round(float mm) => MathF.Round(mm * 100f) / 100f;
}
