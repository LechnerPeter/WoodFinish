using System.Collections.Generic;
using Godot;
using WoodFinish.Geometry;

namespace WoodFinish.Import;

/// <summary>
/// Reads glTF and GLB through Godot's GltfDocument. Must run on the main thread.
/// The node tree is walked by hand (the generated nodes are not in the scene tree), accumulating
/// the local transforms, and every mesh surface is merged into one object per node.
/// </summary>
internal static class GltfReader
{
    public static ReaderResult Read(string path, ImportOptions options)
    {
        string file = System.IO.Path.GetFileName(path);
        var doc = new GltfDocument();
        var state = new GltfState();

        Error err = doc.AppendFromFile(path, state);
        if (err != Error.Ok)
            throw new ImportException($"Godot could not read \"{file}\" as glTF (error {(int)err}: {err}). Check that it is a complete .gltf or .glb export.");

        Node? root = doc.GenerateScene(state);
        if (root == null)
            throw new ImportException($"Godot could not build the scene of \"{file}\".");

        try
        {
            // glTF is defined in metres.
            float scale = ImportUtil.ScaleFor(options, 1000f);
            var result = new ReaderResult { Format = "glTF" };
            Walk(root, Transform3D.Identity, scale, result);

            if (result.Objects.Count == 0)
                throw new ImportException($"\"{file}\" contains no triangle meshes.");
            return result;
        }
        finally
        {
            root.Free();
        }
    }

    private static void Walk(Node node, Transform3D parentWorld, float scale, ReaderResult result)
    {
        Transform3D world = parentWorld;
        if (node is Node3D node3D)
            world = parentWorld * node3D.Transform;

        string name = node.Name.ToString();
        if (node is MeshInstance3D meshInstance && meshInstance.Mesh != null)
        {
            AddMesh(meshInstance.Mesh, name, world, scale, result);
        }
        else if (node is ImporterMeshInstance3D importerInstance && importerInstance.Mesh != null)
        {
            ArrayMesh? arrayMesh = importerInstance.Mesh.GetMesh();
            if (arrayMesh != null) AddMesh(arrayMesh, name, world, scale, result);
        }

        foreach (Node child in node.GetChildren())
            Walk(child, world, scale, result);
    }

    private static void AddMesh(Mesh mesh, string name, Transform3D world, float scale, ReaderResult result)
    {
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        bool skippedSurfaces = false;

        int surfaces = mesh.GetSurfaceCount();
        for (int s = 0; s < surfaces; s++)
        {
            // The primitive type is only exposed on ArrayMesh; other mesh classes are always triangles here.
            if (mesh is ArrayMesh typed && typed.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles)
            {
                skippedSurfaces = true;
                continue;
            }

            Godot.Collections.Array arrays = mesh.SurfaceGetArrays(s);
            Vector3[] surfaceVertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (surfaceVertices.Length == 0) continue;

            int offset = vertices.Count;
            vertices.AddRange(surfaceVertices);

            Variant indexVariant = arrays[(int)Mesh.ArrayType.Index];
            int[] local;
            if (indexVariant.VariantType == Variant.Type.Nil)
            {
                // Non-indexed surface: consecutive vertices are triangles.
                local = new int[surfaceVertices.Length];
                for (int i = 0; i < local.Length; i++) local[i] = i;
            }
            else
            {
                local = indexVariant.AsInt32Array();
            }

            // Godot draws clockwise triangles as front faces; ours are counter-clockwise, so swap two indices.
            for (int i = 0; i + 2 < local.Length; i += 3)
            {
                indices.Add(offset + local[i]);
                indices.Add(offset + local[i + 2]);
                indices.Add(offset + local[i + 1]);
            }
        }

        if (skippedSurfaces)
            result.Warnings.Add($"Some surfaces of \"{name}\" are not triangles and were skipped.");
        if (indices.Count == 0) return;

        MeshData data = new MeshData(vertices.ToArray(), indices.ToArray())
            .Transformed(world)
            .Scaled(scale);
        result.Objects.Add(new RawObject { Name = name, Mesh = data });
    }
}
