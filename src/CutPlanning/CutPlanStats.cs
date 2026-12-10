using System;
using System.Collections.Generic;
using System.Linq;
using WoodFinish.Core;
using WoodFinish.Model;

namespace WoodFinish.CutPlanning;

/// <summary>Numbers shown above the cut plan.</summary>
public sealed class CutPlanSummary
{
    public int BoardsFromStock;
    public int BoardsToBuy;

    /// <summary>Sum of the prices of the boards to buy, EUR. Boards with unknown price count as 0.</summary>
    public double BuyCost;

    /// <summary>True when at least one board to buy has no price, so BuyCost is incomplete.</summary>
    public bool HasUnknownPrices;

    public int PlacedPieces;
    public int UnplacedParts;

    /// <summary>Area of all placed pieces in mm².</summary>
    public float UsedArea;

    /// <summary>Area of all boards in mm².</summary>
    public float BoardArea;

    /// <summary>Share of the board area not covered by pieces, 0..100.</summary>
    public float WastePercent;
}

/// <summary>
/// Figures and checks on an existing cut plan. All functions work on any layout, including hand-edited ones.
/// </summary>
public static class CutPlanStats
{
    private const float Eps = 0.01f;

    public static CutPlanSummary Summarize(CutPlan plan)
    {
        var s = new CutPlanSummary();
        if (plan == null) return s;

        foreach (BoardLayout b in plan.Boards)
        {
            if (b.Source == BoardSource.Stock)
            {
                s.BoardsFromStock++;
            }
            else
            {
                s.BoardsToBuy++;
                s.BuyCost += Math.Max(0, b.Price);
                if (!(b.Price > 0)) s.HasUnknownPrices = true;
            }
            s.PlacedPieces += b.Placements.Count;
            s.UsedArea += UsedArea(b);
            s.BoardArea += b.Area;
        }
        s.UnplacedParts = plan.UnplacedPartIds.Count;
        s.WastePercent = s.BoardArea > 0f ? Math.Clamp(100f * (1f - s.UsedArea / s.BoardArea), 0f, 100f) : 0f;
        return s;
    }

    /// <summary>Area covered by pieces on one board, mm².</summary>
    public static float UsedArea(BoardLayout board)
    {
        float sum = 0f;
        foreach (Placement p in board.Placements) sum += Math.Max(0f, p.SizeX) * Math.Max(0f, p.SizeY);
        return sum;
    }

    /// <summary>Share of one board not covered by pieces, 0..100.</summary>
    public static float WastePercent(BoardLayout board)
    {
        float area = board.Area;
        if (!(area > 0f)) return 0f;
        return Math.Clamp(100f * (1f - UsedArea(board) / area), 0f, 100f);
    }

    /// <summary>
    /// Shopping entries for the boards that have to be bought, grouped by material and size:
    /// Name = material name, Category "Wood", Quantity = number of boards, Unit "pcs",
    /// Spec = "L × W × T mm", UnitPrice = board price, Source = PlanSource.CutPlan, MaterialId set.
    /// </summary>
    public static List<ShoppingItem> BoardsToBuy(CutPlan plan, IReadOnlyList<MaterialDef> materials)
    {
        var items = new List<ShoppingItem>();
        if (plan == null) return items;

        var names = new Dictionary<string, string>();
        if (materials != null)
        {
            foreach (MaterialDef m in materials)
            {
                if (m != null && !string.IsNullOrEmpty(m.Id) && !names.ContainsKey(m.Id)) names[m.Id] = m.Name;
            }
        }

        var groups = plan.Boards
            .Where(b => b.Source == BoardSource.Buy)
            .GroupBy(b => (b.MaterialId, b.Length, b.Width, b.Thickness, b.Price))
            .Select(g =>
            {
                string name = names.TryGetValue(g.Key.MaterialId, out string? n) && !string.IsNullOrEmpty(n)
                    ? n
                    : (string.IsNullOrEmpty(g.Key.MaterialId) ? "Board" : g.Key.MaterialId);
                return (Name: name, Key: g.Key, Count: g.Count());
            })
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(g => g.Key.Length)
            .ThenByDescending(g => g.Key.Width)
            .ThenBy(g => g.Key.Thickness)
            .ThenBy(g => g.Key.Price);

        foreach (var g in groups)
        {
            items.Add(new ShoppingItem
            {
                Id = Ids.New("s"),
                Name = g.Name,
                Category = "Wood",
                Quantity = g.Count,
                Unit = "pcs",
                Spec = Fmt.Dims(g.Key.Length, g.Key.Width, g.Key.Thickness) + " mm",
                UnitPrice = Math.Max(0, g.Key.Price),
                Source = PlanSource.CutPlan,
                MaterialId = string.IsNullOrEmpty(g.Key.MaterialId) ? null : g.Key.MaterialId,
            });
        }
        return items;
    }

    /// <summary>
    /// True when two pieces on the same board are closer than the kerf (or overlap).
    /// Two pieces are far enough apart when the gap along either axis is at least the kerf.
    /// </summary>
    public static bool TooClose(Placement a, Placement b, float kerf)
    {
        float gapX = Math.Max(b.X - (a.X + a.SizeX), a.X - (b.X + b.SizeX));
        float gapY = Math.Max(b.Y - (a.Y + a.SizeY), a.Y - (b.Y + b.SizeY));
        float need = Math.Max(0f, kerf) - Eps;
        return gapX < need && gapY < need;
    }

    /// <summary>
    /// Checks a layout after the user moved pieces by hand. Returns one readable line per problem:
    /// pieces overlapping or closer than the kerf, pieces outside the board or inside the edge trim.
    /// Empty when the layout can be cut as drawn.
    /// </summary>
    public static List<string> Validate(BoardLayout board, CutSettings settings, Func<string, string> partName)
    {
        var problems = new List<string>();
        if (board == null) return problems;
        float kerf = Math.Max(0f, settings?.Kerf ?? 0f);
        float trim = Math.Max(0f, settings?.EdgeTrim ?? 0f);

        string Name(Placement p)
        {
            string n = partName?.Invoke(p.PartId) ?? "";
            if (string.IsNullOrWhiteSpace(n)) n = "A piece";
            return p.StripCount > 1 ? $"{n} (strip {p.Strip + 1} of {p.StripCount})" : n;
        }

        foreach (Placement p in board.Placements)
        {
            bool outsideBoard = p.X < -Eps || p.Y < -Eps
                || p.X + p.SizeX > board.Length + Eps || p.Y + p.SizeY > board.Width + Eps;
            if (outsideBoard)
            {
                problems.Add($"{Name(p)} sticks out past the board edge.");
                continue;
            }
            bool insideTrim = trim > 0f && (p.X < trim - Eps || p.Y < trim - Eps
                || p.X + p.SizeX > board.Length - trim + Eps || p.Y + p.SizeY > board.Width - trim + Eps);
            if (insideTrim) problems.Add($"{Name(p)} reaches into the {Fmt.Mm(trim)} mm edge trim.");
        }

        for (int i = 0; i < board.Placements.Count; i++)
        {
            for (int j = i + 1; j < board.Placements.Count; j++)
            {
                Placement a = board.Placements[i], b = board.Placements[j];
                if (!TooClose(a, b, kerf)) continue;

                float gapX = Math.Max(b.X - (a.X + a.SizeX), a.X - (b.X + b.SizeX));
                float gapY = Math.Max(b.Y - (a.Y + a.SizeY), a.Y - (b.Y + b.SizeY));
                bool overlap = gapX < -Eps && gapY < -Eps;
                problems.Add(overlap
                    ? $"{Name(a)} and {Name(b)} overlap."
                    : $"{Name(a)} and {Name(b)} are closer than the {Fmt.Mm(kerf)} mm saw cut.");
            }
        }
        return problems;
    }
}
