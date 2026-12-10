using Godot;

namespace WoodFinish.Geometry;

/// <summary>
/// The oriented box a woodworker would measure around a part: result of <see cref="MeshAnalysis.FitBox"/>.
/// All values are in millimetres and model space.
/// </summary>
public sealed class BoxFit
{
    /// <summary>Centre of the box.</summary>
    public Vector3 Center;

    /// <summary>Unit vector along the longest side. Grain runs along this axis by default.</summary>
    public Vector3 AxisLength = new(1, 0, 0);

    /// <summary>Unit vector along the middle side.</summary>
    public Vector3 AxisWidth = new(0, 1, 0);

    /// <summary>Unit vector along the shortest side. Always AxisLength × AxisWidth (right-handed).</summary>
    public Vector3 AxisThickness = new(0, 0, 1);

    /// <summary>Longest side.</summary>
    public float Length;

    /// <summary>Middle side.</summary>
    public float Width;

    /// <summary>Shortest side.</summary>
    public float Thickness;

    /// <summary>Volume enclosed by the mesh in mm³ (0 when the mesh is not closed enough to measure).</summary>
    public float Volume;

    /// <summary>Mesh volume divided by box volume, 0..1. Close to 1 for a plain rectangular board.</summary>
    public float FillRatio = 1f;
}
