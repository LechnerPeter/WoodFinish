using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WoodFinish.Model;

namespace WoodFinish.Core;

/// <summary>One project inside another one, as listed on the Project tab.</summary>
public sealed class SubProjectEntry
{
    public string Dir = "";
    public string Name = "";
    public int Quantity = 1;
    public int PartCount;
}

/// <summary>One line of the combined shopping list.</summary>
public sealed class CombinedItem
{
    public string Name = "";
    public string Category = "";
    public string Unit = "";
    public string Spec = "";
    public double Quantity;
    public double Cost;
    public bool PriceUnknown;
    public List<string> From = new();
}

/// <summary>What a project and all projects inside it need together.</summary>
public sealed class CombinedPlan
{
    public List<string> Projects = new();
    public List<CombinedItem> ToBuy = new();
    public double CostToBuy;
    public double CostBought;
    public bool HasUnknownPrices;
    public List<string> ToolsMissing = new();
    public int ToolsNeeded;
    public int TasksDone;
    public int TasksTotal;
    public int MinutesLeft;
    public int BoardsToBuy;
}

/// <summary>
/// Sub-projects are ordinary projects kept in the "sub" folder of their parent (a kitchen with a
/// project per cabinet). Each has its own model, cut plan, tasks and web page. This class finds
/// them and adds up what the whole job needs.
/// </summary>
public static class SubProjects
{
    public const string Folder = "sub";

    /// <summary>Folder of the project this one belongs to, or null for a top-level project.</summary>
    public static string? ParentDir(string projectDir)
    {
        if (string.IsNullOrEmpty(projectDir)) return null;
        DirectoryInfo? sub = Directory.GetParent(projectDir.TrimEnd('/', '\\'));
        if (sub == null || !string.Equals(sub.Name, Folder, StringComparison.OrdinalIgnoreCase)) return null;
        DirectoryInfo? parent = sub.Parent;
        return parent != null && File.Exists(Path.Combine(parent.FullName, AppPaths.ProjectFileName)) ? parent.FullName : null;
    }

    public static List<SubProjectEntry> List(string projectDir)
    {
        var list = new List<SubProjectEntry>();
        string root = Path.Combine(projectDir, Folder);
        if (string.IsNullOrEmpty(projectDir) || !Directory.Exists(root)) return list;
        foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            Project? p = TryLoad(dir);
            if (p == null) continue;
            list.Add(new SubProjectEntry { Dir = dir, Name = p.Name, Quantity = Math.Max(1, p.Quantity), PartCount = p.Parts?.Count ?? 0 });
        }
        return list;
    }

    /// <summary>Creates an empty project inside the given one and returns its folder. Does not open it.</summary>
    public static string Create(string parentDir, string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Sub-project" : name.Trim();
        string dir = AppPaths.Unique(Path.Combine(parentDir, Folder, AppPaths.SafeName(name)));
        Directory.CreateDirectory(dir);
        var project = new Project { Id = Ids.New("prj"), Name = name, CreatedUtc = Ids.NowUtc(), ModifiedUtc = Ids.NowUtc() };
        project.Web.TitleEn = name;
        project.Web.TitleDe = name;
        Json.Save(Path.Combine(dir, AppPaths.ProjectFileName), project);
        return dir;
    }

    /// <summary>
    /// Adds up the project in <paramref name="projectDir"/> and everything inside it, however deep.
    /// <paramref name="open"/> is used instead of the file for the project that is open right now.
    /// Shopping entries with the same name, spec and unit are merged and their quantities added;
    /// a tool counts as missing only when no project marks it as owned.
    /// </summary>
    public static CombinedPlan Combine(string projectDir, Project? open, string openDir)
    {
        var plan = new CombinedPlan();
        var items = new Dictionary<string, CombinedItem>(StringComparer.OrdinalIgnoreCase);
        var tools = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        Add(projectDir, open, openDir, plan, items, tools, 0);

        plan.ToBuy = items.Values.OrderBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        plan.ToolsNeeded = tools.Count;
        plan.ToolsMissing = tools.Where(t => !t.Value).Select(t => t.Key).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return plan;
    }

    private static void Add(string dir, Project? open, string openDir, CombinedPlan plan,
        Dictionary<string, CombinedItem> items, Dictionary<string, bool> tools, int depth)
    {
        if (depth > 8) return;
        bool isOpen = open != null && SamePath(dir, openDir);
        Project? p = isOpen ? open : TryLoad(dir);
        if (p == null) return;
        plan.Projects.Add(p.Name);

        foreach (ShoppingItem s in p.Shopping ?? new List<ShoppingItem>())
        {
            if (s.Bought)
            {
                plan.CostBought += s.Total;
                continue;
            }
            string key = $"{s.Name?.Trim()}|{s.Spec?.Trim()}|{s.Unit?.Trim()}";
            if (!items.TryGetValue(key, out CombinedItem? item))
            {
                item = new CombinedItem { Name = s.Name ?? "", Category = s.Category ?? "", Unit = s.Unit ?? "", Spec = s.Spec ?? "" };
                items[key] = item;
            }
            item.Quantity += s.Quantity;
            item.Cost += s.Total;
            if (s.UnitPrice <= 0) { item.PriceUnknown = true; plan.HasUnknownPrices = true; }
            if (!item.From.Contains(p.Name)) item.From.Add(p.Name);
            plan.CostToBuy += s.Total;
        }

        foreach (ToolNeed t in p.Tools ?? new List<ToolNeed>())
        {
            string name = (t.Name ?? "").Trim();
            if (name.Length == 0) continue;
            tools[name] = (tools.TryGetValue(name, out bool owned) && owned) || t.Owned;
        }

        foreach (WorkTask t in p.Tasks ?? new List<WorkTask>())
        {
            plan.TasksTotal++;
            if (t.Done) plan.TasksDone++;
            else plan.MinutesLeft += Math.Max(0, t.EstimatedMinutes);
        }

        if (p.CutPlan?.Boards != null) plan.BoardsToBuy += p.CutPlan.Boards.Count(b => b.Source == BoardSource.Buy);

        foreach (SubProjectEntry sub in List(dir)) Add(sub.Dir, open, openDir, plan, items, tools, depth + 1);
    }

    /// <summary>The combined list as plain text, grouped by category, for the clipboard.</summary>
    public static string ShoppingText(CombinedPlan plan)
    {
        var sb = new StringBuilder();
        foreach (IGrouping<string, CombinedItem> group in plan.ToBuy.GroupBy(i => i.Category.Length == 0 ? "Other" : i.Category))
        {
            sb.AppendLine(group.Key);
            foreach (CombinedItem i in group)
            {
                sb.Append("  ").Append(Fmt.Num(i.Quantity)).Append(' ').Append(i.Unit).Append("  ").Append(i.Name);
                if (i.Spec.Length > 0) sb.Append(" (").Append(i.Spec).Append(')');
                sb.AppendLine();
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static Project? TryLoad(string dir)
    {
        try { return Json.Load<Project>(Path.Combine(dir, AppPaths.ProjectFileName)); }
        catch (Exception) { return null; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b.Length == 0 ? "." : b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
