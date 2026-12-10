using System;
using Godot;

namespace WoodFinish.Geometry;

/// <summary>
/// Indexed triangle mesh of one part, in millimetres, in model space.
/// Winding is counter-clockwise seen from outside (the right-hand rule gives the outward normal),
/// as in STL and 3MF. Godot draws clockwise triangles as front faces, so swap two indices of
/// every triangle when building an ArrayMesh from this.
/// Instances are immutable by convention: never modify the arrays after construction.
/// </summary>
public sealed class MeshData
{
    public static readonly MeshData Empty = new(Array.Empty<Vector3>(), Array.Empty<int>());

    public Vector3[] Vertices { get; }

    /// <summary>Three vertex indices per triangle.</summary>
    public int[] Indices { get; }

    public MeshData(Vector3[] vertices, int[] indices)
    {
        Vertices = vertices ?? throw new ArgumentNullException(nameof(vertices));
        Indices = indices ?? throw new ArgumentNullException(nameof(indices));
        if (indices.Length % 3 != 0)
            throw new ArgumentException("Index count must be a multiple of 3.", nameof(indices));
    }

    public int TriangleCount => Indices.Length / 3;

    public bool IsEmpty => Vertices.Length == 0 || Indices.Length == 0;

    /// <summary>Axis-aligned bounds in model space. Returns a zero box for an empty mesh.</summary>
    public Aabb Bounds()
    {
        if (Vertices.Length == 0) return new Aabb();
        Vector3 min = Vertices[0], max = Vertices[0];
        for (int i = 1; i < Vertices.Length; i++)
        {
            Vector3 v = Vertices[i];
            min = new Vector3(Mathf.Min(min.X, v.X), Mathf.Min(min.Y, v.Y), Mathf.Min(min.Z, v.Z));
            max = new Vector3(Mathf.Max(max.X, v.X), Mathf.Max(max.Y, v.Y), Mathf.Max(max.Z, v.Z));
        }
        return new Aabb(min, max - min);
    }

    /// <summary>Copy with every vertex transformed. A mirroring transform flips the winding back so it stays outward.</summary>
    public MeshData Transformed(Transform3D transform)
    {
        var v = new Vector3[Vertices.Length];
        for (int i = 0; i < v.Length; i++) v[i] = transform * Vertices[i];

        var idx = (int[])Indices.Clone();
        if (transform.Basis.Determinant() < 0f)
        {
            for (int i = 0; i + 2 < idx.Length; i += 3)
                (idx[i + 1], idx[i + 2]) = (idx[i + 2], idx[i + 1]);
        }
        return new MeshData(v, idx);
    }

    /// <summary>Copy with every coordinate multiplied by <paramref name="factor"/> (unit conversion).</summary>
    public MeshData Scaled(float factor)
    {
        var v = new Vector3[Vertices.Length];
        for (int i = 0; i < v.Length; i++) v[i] = Vertices[i] * factor;
        return new MeshData(v, (int[])Indices.Clone());
    }
}
