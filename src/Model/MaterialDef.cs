using System;
using System.Collections.Generic;
using System.Linq;

namespace WoodFinish.Model;

public enum MaterialKind
{
    /// <summary>Solid wood boards and glued solid-wood panels. Has grain.</summary>
    SolidWood,

    /// <summary>Plywood: veneer faces, visible plies on the edges.</summary>
    Plywood,

    Mdf,

    /// <summary>Chipboard, including melamine-faced.</summary>
    Chipboard,

    /// <summary>Anything else that comes as a sheet or board (acrylic, aluminium sheet).</summary>
    Other,

    /// <summary>Veneer: thin sheets of real wood glued onto a board. Looks like solid wood on the face.</summary>
    Veneer,
}

/// <summary>The broad group a material belongs to; the first choice when picking a material for a part.</summary>
public enum MaterialType
{
    /// <summary>Massivholz.</summary>
    SolidWood,

    /// <summary>Factory-made boards: plywood (Sperrholz), MDF, chipboard (Spanplatte).</summary>
    Board,

    /// <summary>Furnier.</summary>
    Veneer,

    Other,
}

/// <summary>A board or sheet size this material can be bought in.</summary>
public sealed class BuySize
{
    public string Label { get; set; } = "";
    public float Length { get; set; }
    public float Width { get; set; }

    /// <summary>Price of one piece in EUR. 0 means unknown.</summary>
    public double Price { get; set; }
}

/// <summary>
/// A material in the user's library ("Oak 20 mm", "Birch plywood 18 mm"). Parts point to it by id.
/// Named MaterialDef because Godot already has a class called Material.
/// </summary>
public sealed class MaterialDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public MaterialKind Kind { get; set; } = MaterialKind.SolidWood;

    /// <summary>The group the kind belongs to.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public MaterialType Type => Kind switch
    {
        MaterialKind.SolidWood => MaterialType.SolidWood,
        MaterialKind.Plywood or MaterialKind.Mdf or MaterialKind.Chipboard => MaterialType.Board,
        MaterialKind.Veneer => MaterialType.Veneer,
        _ => MaterialType.Other,
    };

    /// <summary>Key into <see cref="WoodSpecies"/>, used for the default look.</summary>
    public string Species { get; set; } = "oak";

    /// <summary>Thickness in mm of the boards or sheets as bought.</summary>
    public float Thickness { get; set; } = 18f;

    /// <summary>True when grain direction matters, so parts must not be turned 90° on the board.</summary>
    public bool HasGrain { get; set; } = true;

    /// <summary>Base colour "#rrggbb".</summary>
    public string ColorHex { get; set; } = "#c9a46c";

    /// <summary>Colour of the darker grain lines "#rrggbb".</summary>
    public string GrainColorHex { get; set; } = "#8f6b3a";

    /// <summary>Visual scale of the grain figure. 1 is natural size.</summary>
    public float GrainScale { get; set; } = 1f;

    /// <summary>Optional photo of the surface (absolute path), tiled along the grain. Empty means procedural wood.</summary>
    public string TexturePath { get; set; } = "";

    /// <summary>Sizes this material can be bought in. The cut planner buys from these when stock runs out.</summary>
    public List<BuySize> BuySizes { get; set; } = new();

    public string Supplier { get; set; } = "";
    public string Notes { get; set; } = "";

    /// <summary>Starter library with sizes common in Central European DIY stores. Prices are left at 0.</summary>
    public static List<MaterialDef> Defaults()
    {
        return new List<MaterialDef>
        {
            Make("mat-oak-20", "Oak panel 20 mm", MaterialKind.SolidWood, "oak", 20, true, (2000, 600), (1200, 600)),
            Make("mat-oak-27", "Oak panel 27 mm", MaterialKind.SolidWood, "oak", 27, true, (2000, 600)),
            Make("mat-walnut-20", "Walnut panel 20 mm", MaterialKind.SolidWood, "walnut", 20, true, (2000, 600)),
            Make("mat-beech-18", "Beech panel 18 mm", MaterialKind.SolidWood, "beech", 18, true, (2000, 600), (1200, 400)),
            Make("mat-spruce-18", "Spruce panel 18 mm", MaterialKind.SolidWood, "spruce", 18, true, (2000, 600), (2500, 600)),
            Make("mat-birchply-18", "Birch plywood 18 mm", MaterialKind.Plywood, "birch", 18, true, (2500, 1250), (1250, 1250)),
            Make("mat-birchply-12", "Birch plywood 12 mm", MaterialKind.Plywood, "birch", 12, true, (2500, 1250), (1250, 1250)),
            Make("mat-mdf-19", "MDF 19 mm", MaterialKind.Mdf, "mdf", 19, false, (2800, 2070), (1400, 1035)),
        }.Concat(Veneers()).ToList();
    }

    /// <summary>Starter veneers. Sheet sizes vary a lot between suppliers, so these are only typical.</summary>
    public static List<MaterialDef> Veneers()
    {
        (string Species, string Name)[] kinds =
        {
            ("oak", "Oak"), ("walnut", "Walnut"), ("beech", "Beech"), ("maple", "Maple"), ("ash", "Ash"),
            ("cherry", "Cherry"), ("birch", "Birch"), ("spruce", "Spruce"), ("larch", "Larch"),
        };
        return kinds
            .Select(k => Make("mat-" + k.Species + "-veneer", k.Name + " veneer 0.6 mm", MaterialKind.Veneer, k.Species, 0.6f, true, (2500, 300)))
            .ToList();
    }

    private static MaterialDef Make(string id, string name, MaterialKind kind, string species, float thickness,
        bool hasGrain, params (float Length, float Width)[] sizes)
    {
        WoodSpeciesInfo look = WoodSpecies.Find(species);
        return new MaterialDef
        {
            Id = id,
            Name = name,
            Kind = kind,
            Species = species,
            Thickness = thickness,
            HasGrain = hasGrain,
            ColorHex = look.ColorHex,
            GrainColorHex = look.GrainColorHex,
            GrainScale = look.GrainScale,
            BuySizes = sizes.Select(s => new BuySize { Label = "", Length = s.Length, Width = s.Width }).ToList(),
        };
    }
}

/// <summary>Default look of a wood species or sheet material.</summary>
public sealed record WoodSpeciesInfo(string Key, string DisplayName, string ColorHex, string GrainColorHex, float GrainScale);

/// <summary>Built-in looks. Choosing a species in the material editor copies these colours into the material.</summary>
public static class WoodSpecies
{
    public static readonly IReadOnlyList<WoodSpeciesInfo> All = new List<WoodSpeciesInfo>
    {
        new("oak", "Oak (Eiche)", "#c9a46c", "#8f6b3a", 1.0f),
        new("walnut", "Walnut (Nuss)", "#6b4a2e", "#3e2a19", 1.0f),
        new("beech", "Beech (Buche)", "#d9b48a", "#b98f62", 0.7f),
        new("maple", "Maple (Ahorn)", "#e6d2ae", "#c9ae82", 0.8f),
        new("ash", "Ash (Esche)", "#dcc9a2", "#a88f62", 1.2f),
        new("cherry", "Cherry (Kirsche)", "#b5713f", "#7e4a27", 0.9f),
        new("birch", "Birch (Birke)", "#e3cfa5", "#c2a878", 0.8f),
        new("spruce", "Spruce (Fichte)", "#e2c690", "#b8935a", 1.3f),
        new("pine", "Pine (Kiefer)", "#e0be7e", "#b5823f", 1.4f),
        new("larch", "Larch (Lärche)", "#d09a5a", "#9a5f2c", 1.3f),
        new("stonepine", "Swiss stone pine (Zirbe)", "#ddb884", "#a8743e", 1.2f),
        new("mdf", "MDF", "#b59873", "#a08462", 1.0f),
        new("chipboard", "Chipboard", "#c8b48c", "#8e7a56", 1.0f),
        new("white", "White melamine", "#ededea", "#d8d8d4", 1.0f),
    };

    /// <summary>Looks a species up by key; unknown keys give oak.</summary>
    public static WoodSpeciesInfo Find(string? key)
    {
        foreach (WoodSpeciesInfo info in All)
        {
            if (string.Equals(info.Key, key, StringComparison.OrdinalIgnoreCase)) return info;
        }
        return All[0];
    }
}
