using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using WoodFinish.Model;

namespace WoodFinish.Core;

/// <summary>One material in all its thicknesses, e.g. "Oak panel" with members of 20 and 27 mm.</summary>
public sealed class MaterialFamily
{
    public string Name = "";
    public MaterialKind Kind;
    public List<MaterialDef> Members = new();
}

/// <summary>
/// Choosing a material in two steps: the type (solid wood, factory board, veneer, other), then the
/// exact material. The thickness is not chosen: it is taken from the part.
/// </summary>
public static class MaterialPicker
{
    public static readonly string[] TypeLabels =
    {
        "Solid wood (Massivholz)",
        "Factory board (MDF, Sperrholz, Spanplatte)",
        "Veneer (Furnier)",
        "Other",
    };

    private static readonly Regex ThicknessText = new(@"\s*\d+([.,]\d+)?\s*mm\b", RegexOptions.IgnoreCase);

    /// <summary>Name without its thickness: "Oak panel 20 mm" gives "Oak panel".</summary>
    public static string FamilyName(MaterialDef material)
    {
        string name = ThicknessText.Replace(material.Name ?? "", "").Trim();
        return name.Length > 0 ? name : (material.Name ?? "").Trim();
    }

    public static bool SameFamily(MaterialDef a, MaterialDef b) =>
        a.Kind == b.Kind && string.Equals(FamilyName(a), FamilyName(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The families of one type, in library order.</summary>
    public static List<MaterialFamily> Families(IEnumerable<MaterialDef> materials, MaterialType type)
    {
        var result = new List<MaterialFamily>();
        foreach (MaterialDef m in materials.Where(m => m.Type == type))
        {
            MaterialFamily? family = result.FirstOrDefault(f => SameFamily(f.Members[0], m));
            if (family == null)
            {
                family = new MaterialFamily { Name = FamilyName(m), Kind = m.Kind };
                result.Add(family);
            }
            family.Members.Add(m);
        }
        return result;
    }

    /// <summary>
    /// The member of the family for this thickness. When the library has none within the tolerance (0.5 mm,
    /// for veneer 0.05 mm, unless given), a new
    /// one is added to <paramref name="library"/> as a copy of the nearest member (prices cleared, because they
    /// differ by thickness) and <paramref name="created"/> is true.
    /// </summary>
    public static MaterialDef ForThickness(MaterialFamily family, float thickness, List<MaterialDef> library, out bool created, float tolerance = -1f)
    {
        created = false;
        if (!(thickness > 0f)) return family.Members[0];
        if (tolerance < 0f) tolerance = family.Kind == MaterialKind.Veneer ? 0.05f : 0.5f;

        MaterialDef nearest = family.Members.OrderBy(m => Math.Abs(m.Thickness - thickness)).First();
        if (Math.Abs(nearest.Thickness - thickness) <= tolerance) return nearest;

        float rounded = MathF.Max(0.1f, MathF.Round(thickness * 10f) / 10f);
        var copy = new MaterialDef
        {
            Id = Ids.New("mat"),
            Name = family.Name + " " + rounded.ToString("0.#", CultureInfo.InvariantCulture) + " mm",
            Kind = nearest.Kind,
            Species = nearest.Species,
            Thickness = rounded,
            HasGrain = nearest.HasGrain,
            ColorHex = nearest.ColorHex,
            GrainColorHex = nearest.GrainColorHex,
            GrainScale = nearest.GrainScale,
            TexturePath = nearest.TexturePath,
            Supplier = nearest.Supplier,
            BuySizes = nearest.BuySizes.Select(s => new BuySize { Label = s.Label, Length = s.Length, Width = s.Width }).ToList(),
        };
        library.Add(copy);
        family.Members.Add(copy);
        created = true;
        return copy;
    }
}
