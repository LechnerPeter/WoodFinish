using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using WoodFinish.Model;

namespace WoodFinish.AI;

/// <summary>
/// Turns the project data into the JSON document of facts that goes into the user message.
/// All numbers are written with the invariant culture (System.Text.Json does that), lengths in mm.
/// </summary>
internal static class ClaudeFacts
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string ToJson(object facts) => JsonSerializer.Serialize(facts, Options);

    // ---- parts --------------------------------------------------------------------------------

    private sealed class PartGroup
    {
        public string Name = "";
        public List<string> Ids = new();
        public Part Sample = new();
    }

    /// <summary>Trailing counters such as " 2", "_3", "(4)" or ".001" that only distinguish identical parts.</summary>
    private static readonly Regex CounterSuffix = new(@"[\s_\-\.]*\(?\d+\)?\s*$", RegexOptions.Compiled);

    private static string Stem(string name)
    {
        string stem = CounterSuffix.Replace(name ?? "", "").Trim();
        return stem.Length == 0 ? (name ?? "").Trim() : stem;
    }

    private static string R1(float v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Groups parts whose name stem, size, material and kind are equal.</summary>
    private static List<PartGroup> Group(IEnumerable<Part> parts)
    {
        var groups = new Dictionary<string, PartGroup>();
        var order = new List<PartGroup>();
        foreach (Part p in parts)
        {
            string stem = Stem(p.Name);
            string key = string.Join("|", stem.ToLowerInvariant(), p.Kind, p.MaterialId ?? "",
                R1(p.Length), R1(p.Width), R1(p.Thickness), p.GlueUpStrips, p.IsIrregular);
            if (!groups.TryGetValue(key, out PartGroup? g))
            {
                g = new PartGroup { Name = stem, Sample = p };
                groups[key] = g;
                order.Add(g);
            }
            g.Ids.Add(p.Id);
        }
        foreach (PartGroup g in order)
        {
            // A single part keeps the name the user gave it.
            if (g.Ids.Count == 1) g.Name = g.Sample.Name;
        }
        return order;
    }

    private static MaterialDef? FindMaterial(IReadOnlyList<MaterialDef> materials, string? id) =>
        string.IsNullOrEmpty(id) ? null : materials.FirstOrDefault(m => m.Id == id);

    private static List<object> BoardParts(Project project, IReadOnlyList<MaterialDef> materials)
    {
        var list = new List<object>();
        foreach (PartGroup g in Group(project.Parts.Where(p => p.Kind == PartKind.Board)))
        {
            Part p = g.Sample;
            MaterialDef? m = FindMaterial(materials, p.MaterialId);
            list.Add(new
            {
                partIds = g.Ids,
                name = g.Name,
                quantity = g.Ids.Count,
                lengthMm = Math.Round(p.Length, 1),
                widthMm = Math.Round(p.Width, 1),
                thicknessMm = Math.Round(p.Thickness, 1),
                lengthIsAlongGrain = true,
                material = m?.Name ?? "(no material assigned)",
                materialKind = m?.Kind.ToString() ?? "",
                materialHasGrain = m?.HasGrain,
                irregularShape = p.IsIrregular,
                glueUpStrips = p.GlueUpStrips,
                notes = p.Notes ?? "",
            });
        }
        return list;
    }

    private static List<object> PurchasedParts(Project project)
    {
        var list = new List<object>();
        foreach (PartGroup g in Group(project.Parts.Where(p => p.Kind == PartKind.Purchased)))
        {
            Part p = g.Sample;
            list.Add(new
            {
                partIds = g.Ids,
                name = g.Name,
                quantity = g.Ids.Count,
                lengthMm = Math.Round(p.Length, 1),
                widthMm = Math.Round(p.Width, 1),
                thicknessMm = Math.Round(p.Thickness, 1),
                notes = p.Notes ?? "",
            });
        }
        return list;
    }

    private static List<object> UsedMaterials(Project project, IReadOnlyList<MaterialDef> materials)
    {
        var list = new List<object>();
        foreach (string id in project.Parts.Where(p => p.Kind == PartKind.Board && !string.IsNullOrEmpty(p.MaterialId))
                     .Select(p => p.MaterialId!).Distinct())
        {
            MaterialDef? m = FindMaterial(materials, id);
            if (m == null) continue;
            list.Add(new
            {
                name = m.Name,
                kind = m.Kind.ToString(),
                species = m.Species,
                thicknessMm = Math.Round(m.Thickness, 1),
                hasGrain = m.HasGrain,
                notes = m.Notes ?? "",
            });
        }
        return list;
    }

    private static object? CutPlanFacts(Project project, IReadOnlyList<MaterialDef> materials)
    {
        CutPlan? plan = project.CutPlan;
        if (plan == null) return null;

        List<object> Boards(BoardSource source) => plan.Boards
            .Where(b => b.Source == source)
            .GroupBy(b => (b.MaterialId, L: R1(b.Length), W: R1(b.Width), T: R1(b.Thickness)))
            .Select(g => (object)new
            {
                material = FindMaterial(materials, g.Key.MaterialId)?.Name ?? "(unknown material)",
                lengthMm = Math.Round(g.First().Length, 1),
                widthMm = Math.Round(g.First().Width, 1),
                thicknessMm = Math.Round(g.First().Thickness, 1),
                count = g.Count(),
            }).ToList();

        return new
        {
            sawKerfMm = Math.Round(project.Cut.Kerf, 1),
            boardsFromStock = plan.Boards.Count(b => b.Source == BoardSource.Stock),
            boardsFromStockDetail = Boards(BoardSource.Stock),
            boardsToBuy = plan.Boards.Count(b => b.Source == BoardSource.Buy),
            boardsToBuyDetail = Boards(BoardSource.Buy),
            unplacedParts = plan.UnplacedPartIds
                .Select(id => project.Parts.FirstOrDefault(p => p.Id == id)?.Name ?? id).ToList(),
            warnings = plan.Warnings,
        };
    }

    private static string PartNames(Project project, IEnumerable<string> ids) =>
        string.Join(", ", ids.Select(id => project.Parts.FirstOrDefault(p => p.Id == id)?.Name).Where(n => n != null));

    // ---- documents ----------------------------------------------------------------------------

    public static string PlanFacts(Project project, IReadOnlyList<MaterialDef> materials, Inventory inventory,
        string extraInstructions)
    {
        return ToJson(new
        {
            project = new { name = project.Name, goals = project.Goals ?? "", notes = project.Notes ?? "", piecesToBuild = Math.Max(1, project.Quantity), piecesToBuildMeans = "this many identical finished pieces are built; part quantities below are per piece" },
            extraInstructionsFromUser = extraInstructions ?? "",
            parts = BoardParts(project, materials),
            purchasedParts = PurchasedParts(project),
            materialsUsed = UsedMaterials(project, materials),
            cutPlan = CutPlanFacts(project, materials),
            ownedTools = inventory.Tools.Select(t => new
            {
                id = t.Id,
                name = t.Name,
                category = t.Category ?? "",
                notes = t.Notes ?? "",
            }).ToList(),
            suppliesInStock = inventory.Supplies.Select(s => new
            {
                name = s.Name,
                category = s.Category ?? "",
                quantity = s.Quantity,
                unit = s.Unit ?? "",
                notes = s.Notes ?? "",
            }).ToList(),
        });
    }

    public static string WebFacts(WebPageRequest r)
    {
        Project project = r.Project;
        var materials = r.Materials;

        double knownTotal = project.Shopping.Where(s => s.UnitPrice > 0).Sum(s => s.Total);
        return ToJson(new
        {
            project = new { name = project.Name, goals = project.Goals ?? "", notes = project.Notes ?? "", piecesToBuild = Math.Max(1, project.Quantity), piecesToBuildMeans = "this many identical finished pieces are built; part quantities below are per piece" },
            extraNotesFromUser = project.Web.ExtraNotes ?? "",
            parts = BoardParts(project, materials),
            purchasedParts = PurchasedParts(project),
            materialsUsed = UsedMaterials(project, materials),
            cutPlan = CutPlanFacts(project, materials),
            tasks = project.Tasks.Select(t => new
            {
                title = t.Title,
                phase = t.Phase ?? "",
                description = t.Description ?? "",
                estimatedMinutes = t.EstimatedMinutes,
                tools = t.Tools,
                parts = PartNames(project, t.PartIds),
                done = t.Done,
                doneDate = t.DoneDate,
                userNotes = t.Notes ?? "",
            }).ToList(),
            costs = new
            {
                currency = "EUR",
                note = "unitPrice 0 means the price is unknown. knownTotal only adds up entries with a known price.",
                knownTotal = Math.Round(knownTotal, 2),
                items = project.Shopping.Select(s => new
                {
                    name = s.Name,
                    category = s.Category,
                    quantity = s.Quantity,
                    unit = s.Unit,
                    spec = s.Spec ?? "",
                    unitPrice = s.UnitPrice,
                    bought = s.Bought,
                    notes = s.Notes ?? "",
                }).ToList(),
            },
            renderWebPath = r.RenderWebPath ?? "",
            photos = r.Photos.Select(p => new
            {
                webPath = p.WebPath,
                caption = p.Caption ?? "",
                taskTitle = p.TaskTitle ?? "",
            }).ToList(),
        });
    }

    /// <summary>True when the file exists, for deciding which photos can be attached.</summary>
    public static bool Exists(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);
}
