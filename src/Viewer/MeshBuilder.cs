using System;
using System.Collections.Generic;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Viewer;

/// <summary>Builds Godot ArrayMeshes from MeshData: winding swapped, normals smoothed below a crease angle.</summary>
public static class MeshBuilder
{
    /// <summary>
    /// Un-indexed mesh with one normal per triangle corner. A corner's normal averages (weighted by corner angle)
    /// the face normals of the triangles around the same position that are within the crease angle of its own face.
    /// Returns null for an empty mesh.
    /// </summary>
    public static ArrayMesh? Build(MeshData data, float creaseDegrees = 35f)
    {
        if (data.IsEmpty) return null;
        Vector3[] vs = data.Vertices;
        int[] idx = data.Indices;
        int triCount = data.TriangleCount;

        // Group vertices that share a position, so smoothing also works across unwelded vertices.
        var groupOf = new int[vs.Length];
        var lookup = new Dictionary<(int, int, int), int>(vs.Length);
        int groups = 0;
        for (int i = 0; i < vs.Length; i++)
        {
            Vector3 v = vs[i];
            var key = ((int)MathF.Round(v.X * 1000f), (int)MathF.Round(v.Y * 1000f), (int)MathF.Round(v.Z * 1000f));
            if (!lookup.TryGetValue(key, out int g))
            {
                g = groups++;
                lookup[key] = g;
            }
            groupOf[i] = g;
        }

        var faceN = new Vector3[triCount];
        var angle = new float[triCount * 3];
        var valid = new bool[triCount];
        int validCount = 0;
        var counts = new int[groups + 1];
        for (int t = 0; t < triCount; t++)
        {
            int i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
            if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= vs.Length || i1 >= vs.Length || i2 >= vs.Length) continue;
            Vector3 a = vs[i0], b = vs[i1], c = vs[i2];
            Vector3 n = (b - a).Cross(c - a);
            float len = n.Length();
            if (len < 1e-9f || float.IsNaN(len)) continue;
            faceN[t] = n / len;
            angle[t * 3] = CornerAngle(b - a, c - a);
            angle[t * 3 + 1] = CornerAngle(c - b, a - b);
            angle[t * 3 + 2] = CornerAngle(a - c, b - c);
            valid[t] = true;
            validCount++;
            counts[groupOf[i0]]++;
            counts[groupOf[i1]]++;
            counts[groupOf[i2]]++;
        }
        if (validCount == 0) return null;

        // Corners per position group in compressed form.
        var start = new int[groups + 1];
        for (int g = 0; g < groups; g++) start[g + 1] = start[g] + counts[g];
        var fill = new int[groups];
        var corners = new int[start[groups]];
        for (int t = 0; t < triCount; t++)
        {
            if (!valid[t]) continue;
            for (int k = 0; k < 3; k++)
            {
                int g = groupOf[idx[t * 3 + k]];
                corners[start[g] + fill[g]++] = t * 3 + k;
            }
        }

        float cosCrease = MathF.Cos(Mathf.DegToRad(creaseDegrees));
        var pos = new Vector3[validCount * 3];
        var nor = new Vector3[validCount * 3];
        int o = 0;
        for (int t = 0; t < triCount; t++)
        {
            if (!valid[t]) continue;
            Vector3 fn = faceN[t];
            for (int k = 0; k < 3; k++)
            {
                int vi = idx[t * 3 + k];
                int g = groupOf[vi];
                Vector3 sum = Vector3.Zero;
                for (int j = start[g]; j < start[g + 1]; j++)
                {
                    int cc = corners[j];
                    Vector3 other = faceN[cc / 3];
                    if (other.Dot(fn) >= cosCrease) sum += other * angle[cc];
                }
                float sl = sum.Length();
                Vector3 nn = sl > 1e-9f ? sum / sl : fn;

                // Swap corners 1 and 2: Godot treats clockwise triangles as front faces.
                int slot = k == 0 ? 0 : (k == 1 ? 2 : 1);
                pos[o + slot] = vs[vi];
                nor[o + slot] = nn;
            }
            o += 3;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = pos;
        arrays[(int)Mesh.ArrayType.Normal] = nor;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static float CornerAngle(Vector3 e1, Vector3 e2)
    {
        float l = e1.Length() * e2.Length();
        if (l < 1e-12f) return 0f;
        return MathF.Acos(Math.Clamp(e1.Dot(e2) / l, -1f, 1f));
    }

    /// <summary>Line mesh (pairs of points) in the part's model space, for the selection overlay.</summary>
    public static ArrayMesh BuildLines(List<Vector3> points)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = points.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines, arrays);
        return mesh;
    }
}
