using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WoodFinish.Core;
using WoodFinish.Model;

namespace WoodFinish.AI;

/// <summary>Turns the structured JSON answers into model objects, dropping or repairing what does not fit.</summary>
internal static class ClaudeMapping
{
    private static JsonElement Parse(string json, string what)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("not an object");
            return root;
        }
        catch (JsonException e)
        {
            throw new AiException($"Claude's {what} could not be read (it was not valid JSON). Please try again.", e);
        }
    }

    private static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    private static double Num(JsonElement o, string name)
    {
        if (o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)
            && !double.IsNaN(d) && !double.IsInfinity(d))
            return d;
        return 0;
    }

    private static bool Bool(JsonElement o, string name, bool fallback) =>
        o.TryGetProperty(name, out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : fallback;

    private static List<string> Strings(JsonElement o, string name)
    {
        var list = new List<string>();
        if (o.TryGetProperty(name, out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                string s = (item.GetString() ?? "").Trim();
                if (s.Length > 0) list.Add(s);
            }
        }
        return list;
    }

    private static IEnumerable<JsonElement> Items(JsonElement o, string name)
    {
        if (o.TryGetProperty(name, out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object) yield return item;
            }
        }
    }

    public static PlanResult ToPlan(string json, Project project, Inventory inventory, AiUsage usage)
    {
        JsonElement root = Parse(json, "plan");
        var partIds = new HashSet<string>(project.Parts.Select(p => p.Id), StringComparer.Ordinal);
        var toolIds = new HashSet<string>(inventory.Tools.Select(t => t.Id), StringComparer.Ordinal);

        var result = new PlanResult { Summary = Str(root, "summary"), Usage = usage };

        foreach (JsonElement t in Items(root, "tasks"))
        {
            string title = Str(t, "title");
            if (title.Length == 0) continue;
            result.Tasks.Add(new WorkTask
            {
                Id = Ids.New("t"),
                Title = title,
                Description = Str(t, "description"),
                Phase = Str(t, "phase"),
                EstimatedMinutes = (int)Math.Clamp(Math.Round(Num(t, "estimatedMinutes")), 0, 100000),
                Tools = Strings(t, "tools"),
                PartIds = Strings(t, "partIds").Where(partIds.Contains).Distinct().ToList(),
                Source = PlanSource.Ai,
            });
        }

        foreach (JsonElement s in Items(root, "shopping"))
        {
            string name = Str(s, "name");
            if (name.Length == 0) continue;
            double quantity = Num(s, "quantity");
            string unit = Str(s, "unit");
            result.Shopping.Add(new ShoppingItem
            {
                Id = Ids.New("s"),
                Name = name,
                Category = NormalizeCategory(Str(s, "category")),
                Quantity = quantity > 0 ? quantity : 1,
                Unit = unit.Length > 0 ? unit : "pcs",
                Spec = Str(s, "spec"),
                UnitPrice = Math.Max(0, Num(s, "unitPriceEur")),
                Notes = Str(s, "notes"),
                Source = PlanSource.Ai,
            });
        }

        foreach (JsonElement n in Items(root, "tools"))
        {
            string name = Str(n, "name");
            if (name.Length == 0) continue;
            string toolId = Str(n, "inventoryToolId");
            bool owned = toolId.Length > 0 && toolIds.Contains(toolId);
            result.Tools.Add(new ToolNeed
            {
                Id = Ids.New("n"),
                Name = name,
                Purpose = Str(n, "purpose"),
                Essential = Bool(n, "essential", true),
                Owned = owned,
                InventoryToolId = owned ? toolId : null,
                Alternative = owned ? "" : Str(n, "alternative"),
                Source = PlanSource.Ai,
            });
        }

        if (result.Tasks.Count == 0)
            throw new AiException("Claude's plan contained no tasks. Please try again, or add more detail to the project notes.");
        return result;
    }

    private static string NormalizeCategory(string category)
    {
        string? match = ClaudeSchemas.ShoppingCategories
            .FirstOrDefault(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase));
        return match ?? "Other";
    }

    public static WebPageResult ToWebPage(string json, AiUsage usage)
    {
        JsonElement root = Parse(json, "page text");
        var result = new WebPageResult
        {
            TitleEn = Str(root, "titleEn"),
            TitleDe = Str(root, "titleDe"),
            MarkdownEn = Str(root, "markdownEn"),
            MarkdownDe = Str(root, "markdownDe"),
            Usage = usage,
        };
        if (result.MarkdownEn.Length == 0 || result.MarkdownDe.Length == 0)
            throw new AiException("Claude's page text was incomplete (the English or German body is empty). Please try again.");
        return result;
    }
}
