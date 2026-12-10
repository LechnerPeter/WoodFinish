using Godot;

namespace WoodFinish.Model;

/// <summary>Conversions between Godot vectors and the plain float arrays stored in JSON.</summary>
public static class Vec
{
    public static Vector3 ToV3(float[]? a)
    {
        if (a == null || a.Length < 3) return Vector3.Zero;
        return new Vector3(a[0], a[1], a[2]);
    }

    public static float[] ToArr(Vector3 v) => new[] { v.X, v.Y, v.Z };
}
