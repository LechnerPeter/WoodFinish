using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WoodFinish.AI;

/// <summary>
/// JSON schemas for the structured answers. Structured output requires every object to set
/// additionalProperties to false and to list all of its properties as required, and it does not
/// support numeric or length limits, so ranges are explained in the descriptions instead.
/// </summary>
internal static class ClaudeSchemas
{
    public static readonly string[] ShoppingCategories = { "Wood", "Hardware", "Glue", "Finish", "Abrasives", "Tool", "Other" };

    public static Dictionary<string, JsonElement> Plan()
    {
        var root = Obj(new (string, object)[]
        {
            ("summary", Str("Two or three sentences on the approach and anything the user should check first.")),
            ("tasks", Arr(Obj(new (string, object)[]
            {
                ("title", Str("Short imperative title, e.g. \"Glue up the top panel\".")),
                ("description", Str("Concrete instructions: sequence, settings, what to watch for. Plain text, two to six sentences.")),
                ("phase", Str("Stage of the build, e.g. Preparation, Milling, Joinery, Assembly, Finishing. Keep names consistent.")),
                ("estimatedMinutes", Int("Working minutes for a careful hobbyist, excluding drying time. Whole number, 0 or more.")),
                ("tools", Arr(Str("Tool name, exactly as in the inventory when the user owns it."))),
                ("partIds", Arr(Str("Part id copied exactly from the facts. Empty list when the task concerns the whole piece."))),
            }))),
            ("shopping", Arr(Obj(new (string, object)[]
            {
                ("name", Str("What to buy.")),
                ("category", Enum(ShoppingCategories)),
                ("quantity", Num("How many units to buy, greater than 0.")),
                ("unit", Str("pcs, ml, l, g, kg, m, sheets, packs, ...")),
                ("spec", Str("Size, grade or type precise enough to buy. Empty string when not needed.")),
                ("unitPriceEur", Num("Estimated price per unit in EUR, 0 when unsure.")),
                ("notes", Str("Why it is needed, and how much of the need the user's stock covers. Empty string when nothing to add.")),
            }))),
            ("tools", Arr(Obj(new (string, object)[]
            {
                ("name", Str("Tool name.")),
                ("purpose", Str("What it is used for in this build.")),
                ("essential", Bool("True when the job cannot reasonably be done without it.")),
                ("inventoryToolId", Str("Id of the matching tool in the user's inventory, copied exactly. Empty string when the user does not own it.")),
                ("alternative", Str("What to use instead when the tool is not owned. Empty string when owned.")),
            }))),
        });
        return ToSchema(root);
    }

    public static Dictionary<string, JsonElement> WebPage()
    {
        var root = Obj(new (string, object)[]
        {
            ("titleEn", Str("English page title, short, no quotes.")),
            ("titleDe", Str("German page title, short, no quotes.")),
            ("markdownEn", Str("English page body in Markdown, no front matter, no top-level heading.")),
            ("markdownDe", Str("German page body in Markdown, no front matter, no top-level heading.")),
        });
        return ToSchema(root);
    }

    // ---- node builders ----------------------------------------------------------------------

    private static Dictionary<string, object> Str(string description) =>
        new() { ["type"] = "string", ["description"] = description };

    private static Dictionary<string, object> Int(string description) =>
        new() { ["type"] = "integer", ["description"] = description };

    private static Dictionary<string, object> Num(string description) =>
        new() { ["type"] = "number", ["description"] = description };

    private static Dictionary<string, object> Bool(string description) =>
        new() { ["type"] = "boolean", ["description"] = description };

    private static Dictionary<string, object> Enum(IEnumerable<string> values) =>
        new() { ["type"] = "string", ["enum"] = values.ToArray() };

    private static Dictionary<string, object> Arr(object items) =>
        new() { ["type"] = "array", ["items"] = items };

    private static Dictionary<string, object> Obj(IEnumerable<(string Name, object Schema)> properties)
    {
        var props = new Dictionary<string, object>();
        foreach ((string name, object schema) in properties) props[name] = schema;
        return new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = props.Keys.ToArray(),
            ["additionalProperties"] = false,
        };
    }

    /// <summary>The top-level schema as the dictionary the SDK expects.</summary>
    private static Dictionary<string, JsonElement> ToSchema(Dictionary<string, object> root)
    {
        var result = new Dictionary<string, JsonElement>();
        foreach (KeyValuePair<string, object> pair in root)
            result[pair.Key] = JsonSerializer.SerializeToElement(pair.Value);
        return result;
    }
}
