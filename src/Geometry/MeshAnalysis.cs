using System;
using System.Collections.Generic;
using Godot;

namespace WoodFinish.Geometry;

/// <summary>
/// Pure geometry on <see cref="MeshData"/>. No scene-tree access, safe to call from worker threads.
/// </summary>
public static class MeshAnalysis
{
    // ------------------------------------------------------------------ double precision helper

    private readonly struct D3
    {
        public readonly double X, Y, Z;
        public D3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public D3(Vector3 v) { X = v.X; Y = v.Y; Z = v.Z; }
        public static D3 operator +(D3 a, D3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static D3 operator -(D3 a, D3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static D3 operator *(D3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
        public double Dot(D3 b) => X * b.X + Y * b.Y + Z * b.Z;
        public D3 Cross(D3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
        public double LengthSquared() => X * X + Y * Y + Z * Z;
        public double Length() => Math.Sqrt(LengthSquared());
        public D3 Normalized()
        {
            double l = Length();
            return l > 0 ? new D3(X / l, Y / l, Z / l) : new D3(0, 0, 0);
        }
        public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    // ------------------------------------------------------------------ Weld

    /// <summary>
    /// Merges vertices that are closer than <paramref name="tolerance"/> (mm), re-indexes the triangles
    /// and drops degenerate triangles (two equal indices, or zero area). Winding is preserved.
    /// </summary>
    public static MeshData Weld(MeshData mesh, float tolerance = 0.001f)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        Vector3[] src = mesh.Vertices;
        int[] idx = mesh.Indices;

        double cell = Math.Max(tolerance, 1e-6);
        double tolSq = tolerance > 0 ? (double)tolerance * tolerance : 0.0;

        var remap = new int[src.Length];
        Array.Fill(remap, -1);
        var outVerts = new List<Vector3>();
        var grid = new Dictionary<(long, long, long), List<int>>();
        var outIdx = new List<int>(idx.Length);

        int Resolve(int original)
        {
            int existing = remap[original];
            if (existing >= 0) return existing;

            Vector3 p = src[original];
            long cx = (long)Math.Floor(p.X / cell);
            long cy = (long)Math.Floor(p.Y / cell);
            long cz = (long)Math.Floor(p.Z / cell);

            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            for (long dz = -1; dz <= 1; dz++)
            {
                if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                for (int k = 0; k < list.Count; k++)
                {
                    Vector3 q = outVerts[list[k]];
                    double ex = (double)p.X - q.X, ey = (double)p.Y - q.Y, ez = (double)p.Z - q.Z;
                    if (ex * ex + ey * ey + ez * ez <= tolSq)
                    {
                        remap[original] = list[k];
                        return list[k];
                    }
                }
            }

            int id = outVerts.Count;
            outVerts.Add(p);
            if (!grid.TryGetValue((cx, cy, cz), out var own))
            {
                own = new List<int>(2);
                grid[(cx, cy, cz)] = own;
            }
            own.Add(id);
            remap[original] = id;
            return id;
        }

        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int i0 = idx[t], i1 = idx[t + 1], i2 = idx[t + 2];
            if ((uint)i0 >= (uint)src.Length || (uint)i1 >= (uint)src.Length || (uint)i2 >= (uint)src.Length)
                throw new ArgumentException($"Triangle {t / 3} refers to a vertex outside the mesh ({src.Length} vertices).", nameof(mesh));
            if (!IsFinite(src[i0]) || !IsFinite(src[i1]) || !IsFinite(src[i2])) continue;

            int a = Resolve(i0), b = Resolve(i1), c = Resolve(i2);
            if (a == b || b == c || a == c) continue;

            D3 pa = new(outVerts[a]);
            D3 cross = (new D3(outVerts[b]) - pa).Cross(new D3(outVerts[c]) - pa);
            if (cross.LengthSquared() <= 1e-18) continue;

            outIdx.Add(a);
            outIdx.Add(b);
            outIdx.Add(c);
        }

        return new MeshData(outVerts.ToArray(), outIdx.ToArray());
    }

    // ------------------------------------------------------------------ Edge table

    /// <summary>
    /// Lists every triangle edge as a key (smaller vertex id in the high bits) and an item
    /// (triangle * 2 + 1 when the triangle runs from the smaller to the larger id, else triangle * 2),
    /// sorted by key so that equal edges are adjacent.
    /// </summary>
    private static void BuildEdges(int[] idx, out long[] keys, out int[] items)
    {
        int triCount = idx.Length / 3;
        keys = new long[triCount * 3];
        items = new int[triCount * 3];
        int n = 0;
        for (int t = 0; t < triCount; t++)
        {
            for (int e = 0; e < 3; e++)
            {
                int from = idx[t * 3 + e];
                int to = idx[t * 3 + (e + 1) % 3];
                bool forward = from < to;
                int lo = forward ? from : to;
                int hi = forward ? to : from;
                keys[n] = ((long)lo << 32) | (uint)hi;
                items[n] = t * 2 + (forward ? 1 : 0);
                n++;
            }
        }
        Array.Sort(keys, items);
    }

    // ------------------------------------------------------------------ SplitConnected

    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }
        return x;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int ra = Find(parent, a), rb = Find(parent, b);
        if (ra == rb) return;
        // Keep the smaller index as root so results do not depend on union order.
        if (ra < rb) parent[rb] = ra; else parent[ra] = rb;
    }

    private struct RadialEntry
    {
        public double Theta;
        public int Tri;
        public bool Forward;
    }

    /// <summary>
    /// Pairs the triangles that share an edge used by more than two triangles. Triangles are sorted
    /// by angle around the edge; with outward winding the material lies between a backward triangle and
    /// the next forward one. When the sequence does not alternate, nothing is paired and every triangle
    /// on the edge is flagged as having an open edge.
    /// </summary>
    private static void ResolveRadial(Vector3[] verts, int[] idx, int a, int b, int[] items, int start, int count,
        int[] parent, bool[] open)
    {
        D3 pa = new(verts[a]);
        D3 d = (new D3(verts[b]) - pa).Normalized();
        bool ok = d.LengthSquared() > 0.5;

        var entries = new RadialEntry[count];
        if (ok)
        {
            D3 axis = Math.Abs(d.X) <= Math.Abs(d.Y) && Math.Abs(d.X) <= Math.Abs(d.Z) ? new D3(1, 0, 0)
                : Math.Abs(d.Y) <= Math.Abs(d.Z) ? new D3(0, 1, 0) : new D3(0, 0, 1);
            D3 u = d.Cross(axis).Normalized();
            D3 v = d.Cross(u);

            for (int k = 0; k < count; k++)
            {
                int item = items[start + k];
                int tri = item >> 1;
                int third = -1;
                for (int e = 0; e < 3; e++)
                {
                    int vi = idx[tri * 3 + e];
                    if (vi != a && vi != b) { third = vi; break; }
                }
                D3 w = new D3(verts[third]) - pa;
                double theta = Math.Atan2(w.Dot(v), w.Dot(u));
                // Fold angles at the -pi/pi seam so equal angles on both sides of it end up together.
                if (theta < -Math.PI + 1e-4) theta += 2 * Math.PI;
                entries[k] = new RadialEntry { Theta = theta, Tri = tri, Forward = (item & 1) != 0 };
            }

            Array.Sort(entries, (x, y) =>
            {
                int c = x.Theta.CompareTo(y.Theta);
                return c != 0 ? c : x.Tri.CompareTo(y.Tri);
            });

            // Within a run of (nearly) equal angles a forward triangle goes before a backward one.
            int runStart = 0;
            for (int i = 1; i <= count; i++)
            {
                if (i < count && entries[i].Theta - entries[i - 1].Theta < 1e-4) continue;
                if (i - runStart > 1)
                {
                    var run = new List<RadialEntry>(i - runStart);
                    for (int k = runStart; k < i; k++) if (entries[k].Forward) run.Add(entries[k]);
                    for (int k = runStart; k < i; k++) if (!entries[k].Forward) run.Add(entries[k]);
                    for (int k = 0; k < run.Count; k++) entries[runStart + k] = run[k];
                }
                runStart = i;
            }

            // The sequence must alternate cyclically (this also forces equal forward and backward counts).
            if (count % 2 != 0) ok = false;
            for (int k = 0; ok && k < count; k++)
                if (entries[k].Forward == entries[(k + 1) % count].Forward) ok = false;
        }

        if (!ok)
        {
            for (int k = 0; k < count; k++) open[items[start + k] >> 1] = true;
            return;
        }

        for (int k = 0; k < count; k++)
        {
            if (!entries[k].Forward)
                Union(parent, entries[k].Tri, entries[(k + 1) % count].Tri);
        }
    }

    /// <summary>
    /// Splits a mesh that holds several solids into one mesh per solid.
    /// The input is welded internally first.
    ///
    /// Two triangles belong to the same solid when they are joined across an edge. Solids that merely
    /// touch (a flush corner, a shared edge, one board lying on another) must stay separate, so
    /// connectivity is by edges, not by shared vertices:
    ///  - an edge used by exactly two triangles joins them;
    ///  - an edge used by more than two triangles (two solids touching along that edge) is resolved by
    ///    sorting its triangles radially around the edge and pairing each triangle with the neighbour it
    ///    encloses material with (see the implementation notes in the task description).
    /// Fallback for sloppy meshes: a component that is not closed (has an edge used by one triangle only)
    /// is merged with every other non-closed component it shares a welded vertex with.
    ///
    /// Components with fewer than 4 triangles are dropped. The result keeps the order in which the
    /// solids first appear in the index buffer. Each result has its own compact vertex array.
    /// </summary>
    public static List<MeshData> SplitConnected(MeshData mesh, float weldTolerance = 0.001f)
    {
        var result = new List<MeshData>();
        MeshData welded = Weld(mesh, weldTolerance);
        Vector3[] verts = welded.Vertices;
        int[] idx = welded.Indices;
        int triCount = welded.TriangleCount;
        if (triCount == 0) return result;

        var parent = new int[triCount];
        for (int i = 0; i < triCount; i++) parent[i] = i;
        var open = new bool[triCount];

        BuildEdges(idx, out long[] keys, out int[] items);

        int pos = 0;
        while (pos < keys.Length)
        {
            int end = pos + 1;
            while (end < keys.Length && keys[end] == keys[pos]) end++;
            int count = end - pos;

            if (count == 1)
            {
                open[items[pos] >> 1] = true;
            }
            else if (count == 2)
            {
                Union(parent, items[pos] >> 1, items[pos + 1] >> 1);
            }
            else
            {
                int a = (int)(keys[pos] >> 32);
                int b = (int)(keys[pos] & 0xFFFFFFFFL);
                ResolveRadial(verts, idx, a, b, items, pos, count, parent, open);
            }
            pos = end;
        }

        // A component is open when any of its triangles has an unpaired edge.
        var rootOpen = new bool[triCount];
        for (int t = 0; t < triCount; t++)
            if (open[t]) rootOpen[Find(parent, t)] = true;

        // Open components that share a welded vertex are merged; closed components never are.
        var vertexOwner = new int[verts.Length];
        Array.Fill(vertexOwner, -1);
        for (int t = 0; t < triCount; t++)
        {
            if (!rootOpen[Find(parent, t)]) continue;
            for (int e = 0; e < 3; e++)
            {
                int v = idx[t * 3 + e];
                if (vertexOwner[v] < 0) vertexOwner[v] = t;
                else Union(parent, vertexOwner[v], t);
            }
        }

        // Collect components in order of their smallest triangle index.
        var compOfRoot = new int[triCount];
        Array.Fill(compOfRoot, -1);
        var comps = new List<List<int>>();
        for (int t = 0; t < triCount; t++)
        {
            int r = Find(parent, t);
            int c = compOfRoot[r];
            if (c < 0)
            {
                c = comps.Count;
                compOfRoot[r] = c;
                comps.Add(new List<int>());
            }
            comps[c].Add(t);
        }

        var stamp = new int[verts.Length];
        Array.Fill(stamp, -1);
        var map = new int[verts.Length];
        for (int c = 0; c < comps.Count; c++)
        {
            List<int> tris = comps[c];
            if (tris.Count < 4) continue;

            var cv = new List<Vector3>();
            var ci = new int[tris.Count * 3];
            for (int k = 0; k < tris.Count; k++)
            {
                for (int e = 0; e < 3; e++)
                {
                    int v = idx[tris[k] * 3 + e];
                    if (stamp[v] != c)
                    {
                        stamp[v] = c;
                        map[v] = cv.Count;
                        cv.Add(verts[v]);
                    }
                    ci[k * 3 + e] = map[v];
                }
            }
            result.Add(new MeshData(cv.ToArray(), ci));
        }
        return result;
    }

    // ------------------------------------------------------------------ Volume, area, closedness

    /// <summary>
    /// Signed volume in mm³ (divergence theorem). Positive for a closed mesh with counter-clockwise
    /// outward winding, negative when the mesh is inside out.
    /// </summary>
    public static float SignedVolume(MeshData mesh)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        Vector3[] v = mesh.Vertices;
        int[] idx = mesh.Indices;
        double sum = 0;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            D3 a = new(v[idx[t]]), b = new(v[idx[t + 1]]), c = new(v[idx[t + 2]]);
            sum += a.Dot(b.Cross(c));
        }
        return (float)(sum / 6.0);
    }

    /// <summary>Total triangle area in mm².</summary>
    public static float SurfaceArea(MeshData mesh)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        Vector3[] v = mesh.Vertices;
        int[] idx = mesh.Indices;
        double sum = 0;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            D3 a = new(v[idx[t]]);
            sum += (new D3(v[idx[t + 1]]) - a).Cross(new D3(v[idx[t + 2]]) - a).Length() * 0.5;
        }
        return (float)sum;
    }

    /// <summary>True when every edge of the welded mesh is used by exactly two triangles.</summary>
    public static bool IsClosed(MeshData mesh, float weldTolerance = 0.001f)
    {
        MeshData welded = Weld(mesh, weldTolerance);
        if (welded.TriangleCount == 0) return false;

        BuildEdges(welded.Indices, out long[] keys, out _);
        int pos = 0;
        while (pos < keys.Length)
        {
            int end = pos + 1;
            while (end < keys.Length && keys[end] == keys[pos]) end++;
            if (end - pos != 2) return false;
            pos = end;
        }
        return true;
    }

    /// <summary>Returns the mesh with outward winding: flips every triangle when the signed volume is negative.</summary>
    public static MeshData FixWinding(MeshData mesh)
    {
        if (SignedVolume(mesh) >= 0f) return mesh;
        var idx = (int[])mesh.Indices.Clone();
        for (int i = 0; i + 2 < idx.Length; i += 3)
            (idx[i + 1], idx[i + 2]) = (idx[i + 2], idx[i + 1]);
        return new MeshData(mesh.Vertices, idx);
    }

    // ------------------------------------------------------------------ FitBox

    private struct Frame
    {
        public D3 A, B, C;
    }

    private sealed class NormalCell
    {
        public double Area, Sx, Sy, Sz;
    }

    private sealed class NormalCluster
    {
        public D3 Dir;
        public D3 Sum;
        public double Area;
    }

    private static bool TryFrame(D3 a, D3 b, out Frame frame)
    {
        frame = default;
        D3 a1 = a.Normalized();
        if (a1.LengthSquared() < 0.5) return false;
        D3 b1 = (b - a1 * b.Dot(a1));
        if (b1.Length() < 1e-9 * Math.Max(1.0, b.Length())) return false;
        b1 = b1.Normalized();
        D3 c1 = a1.Cross(b1).Normalized();
        if (c1.LengthSquared() < 0.5) return false;
        frame = new Frame { A = a1, B = b1, C = c1 };
        return true;
    }

    /// <summary>Clusters triangle normals by area (n and -n count as one direction) and returns the heaviest directions.</summary>
    private static List<D3> DominantNormals(MeshData mesh, int maxCount)
    {
        Vector3[] v = mesh.Vertices;
        int[] idx = mesh.Indices;
        var cells = new Dictionary<(int, int, int), NormalCell>();

        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int i0 = idx[t], i1 = idx[t + 1], i2 = idx[t + 2];
            if ((uint)i0 >= (uint)v.Length || (uint)i1 >= (uint)v.Length || (uint)i2 >= (uint)v.Length) continue;
            if (!IsFinite(v[i0]) || !IsFinite(v[i1]) || !IsFinite(v[i2])) continue;

            D3 p0 = new(v[i0]);
            D3 cross = (new D3(v[i1]) - p0).Cross(new D3(v[i2]) - p0);
            double len = cross.Length();
            if (len < 1e-12) continue;
            double area = len * 0.5;
            D3 n = cross * (1.0 / len);

            // Put n and -n into the same half space (largest component positive).
            double ax = Math.Abs(n.X), ay = Math.Abs(n.Y), az = Math.Abs(n.Z);
            double lead = ax >= ay && ax >= az ? n.X : (ay >= az ? n.Y : n.Z);
            if (lead < 0) n = n * -1.0;

            var key = ((int)Math.Round(n.X * 50.0), (int)Math.Round(n.Y * 50.0), (int)Math.Round(n.Z * 50.0));
            if (!cells.TryGetValue(key, out var cell))
            {
                cell = new NormalCell();
                cells[key] = cell;
            }
            cell.Area += area;
            cell.Sx += n.X * area;
            cell.Sy += n.Y * area;
            cell.Sz += n.Z * area;
        }

        var ordered = new List<NormalCell>(cells.Values);
        ordered.Sort((x, y) => y.Area.CompareTo(x.Area));

        // Cells that are within about 2 degrees of a heavier cell's direction are merged into it.
        const double cosLimit = 0.99939; // cos(2 degrees)
        var clusters = new List<NormalCluster>();
        foreach (NormalCell cell in ordered)
        {
            D3 sum = new(cell.Sx, cell.Sy, cell.Sz);
            D3 dir = sum.Normalized();
            if (dir.LengthSquared() < 0.5) continue;

            NormalCluster target = null;
            double sign = 1.0;
            for (int k = 0; k < clusters.Count; k++)
            {
                double d = dir.Dot(clusters[k].Dir);
                if (Math.Abs(d) > cosLimit)
                {
                    target = clusters[k];
                    sign = d >= 0 ? 1.0 : -1.0;
                    break;
                }
            }
            if (target == null)
                clusters.Add(new NormalCluster { Dir = dir, Sum = sum, Area = cell.Area });
            else
            {
                target.Sum = target.Sum + sum * sign;
                target.Area += cell.Area;
            }
        }

        clusters.Sort((x, y) => y.Area.CompareTo(x.Area));
        var result = new List<D3>();
        for (int k = 0; k < clusters.Count && result.Count < maxCount; k++)
        {
            D3 d = clusters[k].Sum.Normalized();
            result.Add(d.LengthSquared() > 0.5 ? d : clusters[k].Dir);
        }
        return result;
    }

    /// <summary>Principal axes of a point cloud through a Jacobi eigen-decomposition of its covariance matrix.</summary>
    private static bool TryPrincipalFrame(D3[] pts, out Frame frame)
    {
        frame = default;
        int n = pts.Length;
        if (n < 2) return false;

        double mx = 0, my = 0, mz = 0;
        foreach (D3 p in pts) { mx += p.X; my += p.Y; mz += p.Z; }
        mx /= n; my /= n; mz /= n;

        var m = new double[3, 3];
        foreach (D3 p in pts)
        {
            double x = p.X - mx, y = p.Y - my, z = p.Z - mz;
            m[0, 0] += x * x; m[0, 1] += x * y; m[0, 2] += x * z;
            m[1, 1] += y * y; m[1, 2] += y * z; m[2, 2] += z * z;
        }
        m[1, 0] = m[0, 1]; m[2, 0] = m[0, 2]; m[2, 1] = m[1, 2];

        double scale = 0;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++) scale = Math.Max(scale, Math.Abs(m[i, j]));
        if (!(scale > 0) || double.IsInfinity(scale)) return false;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++) m[i, j] /= scale;

        var vec = new double[3, 3];
        for (int i = 0; i < 3; i++) vec[i, i] = 1.0;

        for (int sweep = 0; sweep < 60; sweep++)
        {
            double off = m[0, 1] * m[0, 1] + m[0, 2] * m[0, 2] + m[1, 2] * m[1, 2];
            if (off < 1e-30) break;
            for (int p = 0; p < 2; p++)
            {
                for (int q = p + 1; q < 3; q++)
                {
                    double apq = m[p, q];
                    if (Math.Abs(apq) < 1e-300) continue;
                    double theta = (m[q, q] - m[p, p]) / (2.0 * apq);
                    double t = Math.Sign(theta == 0 ? 1.0 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
                    double c = 1.0 / Math.Sqrt(t * t + 1.0);
                    double s = t * c;
                    for (int k = 0; k < 3; k++)
                    {
                        double akp = m[k, p], akq = m[k, q];
                        m[k, p] = c * akp - s * akq;
                        m[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double apk = m[p, k], aqk = m[q, k];
                        m[p, k] = c * apk - s * aqk;
                        m[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double vkp = vec[k, p], vkq = vec[k, q];
                        vec[k, p] = c * vkp - s * vkq;
                        vec[k, q] = s * vkp + c * vkq;
                    }
                }
            }
        }

        // Order by eigenvalue, largest first, so the result is deterministic.
        int i0 = 0, i1 = 1, i2 = 2;
        if (m[i0, i0] < m[i1, i1]) (i0, i1) = (i1, i0);
        if (m[i1, i1] < m[i2, i2]) (i1, i2) = (i2, i1);
        if (m[i0, i0] < m[i1, i1]) (i0, i1) = (i1, i0);

        D3 e0 = new(vec[0, i0], vec[1, i0], vec[2, i0]);
        D3 e1 = new(vec[0, i1], vec[1, i1], vec[2, i1]);
        return TryFrame(e0, e1, out frame);
    }

    /// <summary>Extents of the points in a frame: min and max along each of the three axes.</summary>
    private static void Project(D3[] pts, in Frame f, double[] min, double[] max)
    {
        for (int k = 0; k < 3; k++) { min[k] = double.PositiveInfinity; max[k] = double.NegativeInfinity; }
        for (int i = 0; i < pts.Length; i++)
        {
            D3 p = pts[i];
            double a = p.Dot(f.A), b = p.Dot(f.B), c = p.Dot(f.C);
            if (a < min[0]) min[0] = a; if (a > max[0]) max[0] = a;
            if (b < min[1]) min[1] = b; if (b > max[1]) max[1] = b;
            if (c < min[2]) min[2] = c; if (c > max[2]) max[2] = c;
        }
    }

    /// <summary>
    /// Fits the oriented box a woodworker would measure around the part. Boards are rarely aligned with
    /// the model axes (legs lean, aprons are mitred), so several candidate orientations are tried and the
    /// one with the smallest box volume wins:
    ///  - frames built from the dominant face normals (largest total triangle area),
    ///  - the model axes,
    ///  - the principal axes of the vertex cloud.
    /// The three sides are then sorted: Length ≥ Width ≥ Thickness, AxisThickness = AxisLength × AxisWidth.
    /// Axis signs are canonical (the largest component of AxisLength and of AxisWidth is positive), so the
    /// same mesh always gives the same result. Sizes are not rounded.
    /// </summary>
    public static BoxFit FitBox(MeshData mesh)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        var box = new BoxFit();

        // Points: only vertices that triangles actually use.
        Vector3[] v = mesh.Vertices;
        int[] idx = mesh.Indices;
        var used = new bool[v.Length];
        int usedCount = 0;
        for (int i = 0; i < idx.Length; i++)
        {
            int k = idx[i];
            if ((uint)k >= (uint)v.Length || used[k] || !IsFinite(v[k])) continue;
            used[k] = true;
            usedCount++;
        }
        if (usedCount == 0) return box;

        var pts = new D3[usedCount];
        int n = 0;
        for (int k = 0; k < v.Length; k++)
            if (used[k]) pts[n++] = new D3(v[k]);

        // Candidate frames in priority order: face normals, model axes, principal axes.
        var frames = new List<Frame>();
        List<D3> normals = DominantNormals(mesh, 8);
        for (int i = 0; i < normals.Count; i++)
        {
            for (int j = i + 1; j < normals.Count; j++)
            {
                if (Math.Abs(normals[i].Dot(normals[j])) >= 0.99) continue;
                if (TryFrame(normals[i], normals[j], out Frame f)) frames.Add(f);
            }
        }
        frames.Add(new Frame { A = new D3(1, 0, 0), B = new D3(0, 1, 0), C = new D3(0, 0, 1) });
        if (TryPrincipalFrame(pts, out Frame principal)) frames.Add(principal);

        var mins = new double[frames.Count][];
        var maxs = new double[frames.Count][];
        var vols = new double[frames.Count];
        double bestVol = double.PositiveInfinity;
        for (int i = 0; i < frames.Count; i++)
        {
            mins[i] = new double[3];
            maxs[i] = new double[3];
            Project(pts, frames[i], mins[i], maxs[i]);
            double vol = (maxs[i][0] - mins[i][0]) * (maxs[i][1] - mins[i][1]) * (maxs[i][2] - mins[i][2]);
            vols[i] = double.IsFinite(vol) ? vol : double.PositiveInfinity;
            if (vols[i] < bestVol) bestVol = vols[i];
        }

        // The earliest candidate within 0.1% of the smallest volume wins, so axis-aligned boards keep clean axes.
        int chosen = 0;
        double limit = bestVol * 1.001 + 1e-12;
        for (int i = 0; i < frames.Count; i++)
        {
            if (vols[i] <= limit) { chosen = i; break; }
        }

        Frame fr = frames[chosen];
        D3[] axes = { fr.A, fr.B, fr.C };
        double[] ext = new double[3];
        for (int k = 0; k < 3; k++) ext[k] = maxs[chosen][k] - mins[chosen][k];

        // Sort sides largest first (stable for equal sizes).
        int[] order = { 0, 1, 2 };
        if (ext[order[0]] < ext[order[1]]) (order[0], order[1]) = (order[1], order[0]);
        if (ext[order[1]] < ext[order[2]]) (order[1], order[2]) = (order[2], order[1]);
        if (ext[order[0]] < ext[order[1]]) (order[0], order[1]) = (order[1], order[0]);

        D3 axisL = CanonicalSign(axes[order[0]]);
        D3 axisW = CanonicalSign(axes[order[1]]);
        D3 axisT = axisL.Cross(axisW);

        D3 center = new(0, 0, 0);
        for (int k = 0; k < 3; k++)
            center = center + axes[k] * ((mins[chosen][k] + maxs[chosen][k]) * 0.5);

        box.Center = center.ToVector3();
        box.AxisLength = axisL.ToVector3();
        box.AxisWidth = axisW.ToVector3();
        box.AxisThickness = axisT.ToVector3();
        box.Length = (float)ext[order[0]];
        box.Width = (float)ext[order[1]];
        box.Thickness = (float)ext[order[2]];

        double volume = IsClosed(mesh) ? Math.Abs((double)SignedVolume(mesh)) : 0.0;
        double boxVolume = ext[0] * ext[1] * ext[2];
        box.Volume = (float)volume;
        if (boxVolume <= 0 || volume <= 0 || double.IsNaN(boxVolume))
            box.FillRatio = 1f;
        else
            box.FillRatio = (float)Math.Clamp(volume / boxVolume, 0.0, 1.0);

        return box;
    }

    /// <summary>Flips the vector so that its largest-magnitude component is positive.</summary>
    private static D3 CanonicalSign(D3 a)
    {
        double[] c = { a.X, a.Y, a.Z };
        int best = 0;
        for (int k = 1; k < 3; k++)
            if (Math.Abs(c[k]) > Math.Abs(c[best]) + 1e-9) best = k;
        return c[best] < 0 ? a * -1.0 : a;
    }

    // ------------------------------------------------------------------ RayCast

    /// <summary>
    /// Nearest intersection of a ray with the mesh, treating triangles as double-sided.
    /// Returns the distance along <paramref name="direction"/> (which must be normalized), or null for a miss.
    /// Used for picking parts with the mouse.
    /// </summary>
    public static float? RayCast(MeshData mesh, Vector3 origin, Vector3 direction)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        if (mesh.IsEmpty) return null;

        D3 o = new(origin);
        D3 dir = new(direction);

        // Reject early against the (slightly padded) bounds with the slab method.
        Aabb bounds = mesh.Bounds();
        double[] bmin = { bounds.Position.X, bounds.Position.Y, bounds.Position.Z };
        double[] bmax = { bounds.End.X, bounds.End.Y, bounds.End.Z };
        double[] oo = { o.X, o.Y, o.Z };
        double[] dd = { dir.X, dir.Y, dir.Z };
        double tNear = double.NegativeInfinity, tFar = double.PositiveInfinity;
        for (int k = 0; k < 3; k++)
        {
            double pad = 1e-4 + 1e-6 * Math.Max(Math.Abs(bmin[k]), Math.Abs(bmax[k]));
            double lo = bmin[k] - pad, hi = bmax[k] + pad;
            if (Math.Abs(dd[k]) < 1e-15)
            {
                if (oo[k] < lo || oo[k] > hi) return null;
                continue;
            }
            double t1 = (lo - oo[k]) / dd[k], t2 = (hi - oo[k]) / dd[k];
            if (t1 > t2) (t1, t2) = (t2, t1);
            if (t1 > tNear) tNear = t1;
            if (t2 < tFar) tFar = t2;
            if (tNear > tFar || tFar < 0) return null;
        }

        Vector3[] v = mesh.Vertices;
        int[] idx = mesh.Indices;
        double best = double.PositiveInfinity;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            D3 p0 = new(v[idx[t]]);
            D3 e1 = new D3(v[idx[t + 1]]) - p0;
            D3 e2 = new D3(v[idx[t + 2]]) - p0;

            // Moller-Trumbore, double-sided.
            D3 pvec = dir.Cross(e2);
            double det = e1.Dot(pvec);
            if (Math.Abs(det) < 1e-12) continue;
            double inv = 1.0 / det;
            D3 tvec = o - p0;
            double u = tvec.Dot(pvec) * inv;
            if (u < 0.0 || u > 1.0) continue;
            D3 qvec = tvec.Cross(e1);
            double w = dir.Dot(qvec) * inv;
            if (w < 0.0 || u + w > 1.0) continue;
            double dist = e2.Dot(qvec) * inv;
            if (dist > 0.0 && dist < best) best = dist;
        }

        return double.IsInfinity(best) ? null : (float)best;
    }
}
