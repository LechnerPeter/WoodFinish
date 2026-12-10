using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace WoodFinish.Viewer;

/// <summary>Creates the per-part ShaderMaterials of the wood shader and caches the shader and surface photos.</summary>
public static class WoodMaterials
{
    private static Shader? _shader;
    private static readonly Dictionary<string, ImageTexture?> Textures = new();

    public static ShaderMaterial Create(PartVisual pv)
    {
        _shader ??= GD.Load<Shader>("res://shaders/wood.gdshader");
        var mat = new ShaderMaterial { Shader = _shader };
        WoodLook look = pv.Look;

        mat.SetShaderParameter("base_color", look.Base);
        mat.SetShaderParameter("grain_color", look.Grain);
        // The shader knows kinds 0 to 4; veneer shows the same face figure as solid wood.
        mat.SetShaderParameter("kind", look.Kind == WoodFinish.Model.MaterialKind.Veneer ? 0 : (int)look.Kind);
        mat.SetShaderParameter("assigned", look.Assigned ? 1f : 0f);
        mat.SetShaderParameter("grain_scale", look.GrainScale <= 0f ? 1f : look.GrainScale);
        mat.SetShaderParameter("box_center", pv.Center);
        mat.SetShaderParameter("axis_l", pv.AxisLength);
        mat.SetShaderParameter("axis_w", pv.AxisWidth);
        mat.SetShaderParameter("axis_t", pv.AxisThickness);
        mat.SetShaderParameter("box_size", new Vector3(pv.Length, pv.Width, pv.Thickness));
        mat.SetShaderParameter("board_offset", pv.BoardOffset);
        mat.SetShaderParameter("board_rotated", pv.BoardRotated ? 1f : 0f);
        mat.SetShaderParameter("board_seed", pv.BoardSeed);
        mat.SetShaderParameter("dimmed", pv.Dimmed ? 1f : 0f);
        mat.SetShaderParameter("selected", 0f);

        ImageTexture? tex = look.Assigned ? LoadTexture(look.TexturePath) : null;
        if (tex != null)
        {
            mat.SetShaderParameter("surface_tex", tex);
            mat.SetShaderParameter("texture_size", new Vector2(tex.GetWidth(), tex.GetHeight()));
            mat.SetShaderParameter("use_texture", 1f);
        }
        else
        {
            mat.SetShaderParameter("use_texture", 0f);
        }
        return mat;
    }

    private static ImageTexture? LoadTexture(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        if (Textures.TryGetValue(key, out ImageTexture? cached)) return cached;

        ImageTexture? tex = null;
        try
        {
            Image? img = Image.LoadFromFile(path);
            if (img != null && !img.IsEmpty())
            {
                int max = Math.Max(img.GetWidth(), img.GetHeight());
                if (max > 4096)
                {
                    float f = 4096f / max;
                    img.Resize(Math.Max(1, (int)(img.GetWidth() * f)), Math.Max(1, (int)(img.GetHeight() * f)), Image.Interpolation.Lanczos);
                }
                img.GenerateMipmaps();
                tex = ImageTexture.CreateFromImage(img);
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning("Could not load surface photo " + path + ": " + ex.Message);
        }
        Textures[key] = tex;
        return tex;
    }
}
