using System;
using System.Collections.Generic;
using System.Linq;
using WoodFinish.Core;
using WoodFinish.Model;

namespace WoodFinish.CutPlanning;

/// <summary>
/// Plans the parts of a project onto boards.
/// Approach: per material, a deterministic multi-start search. Each start orders the pieces differently and
/// prefers a different buy size; a MaxRects packer places the pieces; complete results are compared by
/// (unplaced pieces, buy cost or buy area, number of boards, largest free rectangle left).
/// </summary>
public static class CutOptimizer
{
    private const float Eps = 0.01f;

    /// <summary>
    /// Lays out every part of kind Board that has a material onto boards of that material.
    /// Pure function: does not modify its arguments. Safe to call from a worker thread.
    ///
    /// Pieces: a part with GlueUpStrips n > 1 becomes n pieces of (Length) × (Width / n + GlueUpAllowance);
    /// otherwise one piece of Length × Width. OversizeLength and OversizeWidth are added to every piece.
    /// A piece may be turned 90° only when settings.AllowRotation is true and the part allows it
    /// (part.AllowRotation, or when that is null: the material has no grain).
    ///
    /// Boards: stock boards of the same material whose thickness is at least the part thickness
    /// (each usable Quantity times), then boards bought in the material's BuySizes. With
    /// settings.UseStockFirst, stock is used up before anything is bought. EdgeTrim is kept free along
    /// every board edge and Kerf between neighbouring pieces.
    ///
    /// Goal, in this order: place every piece, spend as little as possible on bought boards
    /// (by price where prices are known, else by area), use few boards, leave large usable offcuts.
    ///
    /// Parts that cannot be placed (no material, unknown material, no stock and no buy size large
    /// enough) are listed in UnplacedPartIds with an explanation in Warnings. Warnings also mention parts
    /// thicker than their material.
    /// </summary>
    public static CutPlan Run(IReadOnlyList<Part> parts, IReadOnlyList<MaterialDef> materials,
        IReadOnlyList<StockBoard> stock, CutSettings settings, int copies = 1)
    {
        settings ??= new CutSettings();
        parts ??= Array.Empty<Part>();
        materials ??= Array.Empty<MaterialDef>();
        stock ??= Array.Empty<StockBoard>();

        var plan = new CutPlan { GeneratedUtc = Ids.NowUtc() };
        float kerf = Math.Max(0f, settings.Kerf);
        float trim = Math.Max(0f, settings.EdgeTrim);

        var mats = new Dictionary<string, MaterialDef>();
        foreach (MaterialDef m in materials)
        {
            if (m != null && !string.IsNullOrEmpty(m.Id) && !mats.ContainsKey(m.Id)) mats[m.Id] = m;
        }

        var failed = new HashSet<string>();
        var piecesByMat = new Dictionary<string, List<Piece>>();
        var matOrder = new List<string>();

        foreach (Part part in parts)
        {
            if (part == null || part.Kind != PartKind.Board) continue;
            string name = PartLabel(part);

            if (string.IsNullOrEmpty(part.MaterialId))
            {
                failed.Add(part.Id);
                plan.Warnings.Add($"{name} has no material assigned, so it is not on the cut plan.");
                continue;
            }
            if (!mats.TryGetValue(part.MaterialId, out MaterialDef? mat))
            {
                failed.Add(part.Id);
                plan.Warnings.Add($"{name} uses a material that is not in the material library, so it is not on the cut plan.");
                continue;
            }
            if (!(part.Length > 0f) || !(part.Width > 0f))
            {
                failed.Add(part.Id);
                plan.Warnings.Add($"{name} has no usable length or width, so it is not on the cut plan.");
                continue;
            }

            if (part.Thickness > mat.Thickness + 0.5f)
            {
                plan.Warnings.Add($"{name} is {Fmt.Mm(part.Thickness)} mm thick but {mat.Name} is only "
                    + $"{Fmt.Mm(mat.Thickness)} mm thick. It is planned anyway; choose a thicker material or glue up layers.");
            }
            else if (part.Thickness > 0f && part.Thickness < mat.Thickness - 1f)
            {
                plan.Warnings.Add($"Note: {name} is {Fmt.Mm(part.Thickness)} mm thick and {mat.Name} is "
                    + $"{Fmt.Mm(mat.Thickness)} mm thick, so it needs planing down.");
            }

            bool canRotate = settings.AllowRotation && (part.AllowRotation ?? !mat.HasGrain);
            int n = Math.Max(1, part.GlueUpStrips);
            float w = part.Length + settings.OversizeLength;
            float h = part.Width / n + (n > 1 ? settings.GlueUpAllowance : 0f) + settings.OversizeWidth;

            if (!piecesByMat.TryGetValue(mat.Id, out List<Piece>? list))
            {
                list = new List<Piece>();
                piecesByMat[mat.Id] = list;
                matOrder.Add(mat.Id);
            }
            // One set of pieces per copy: the part's own count times the number of finished pieces.
            int total = Math.Clamp(copies, 1, 2000);
            for (int c = 0; c < total; c++)
            {
                for (int s = 0; s < n; s++)
                {
                    list.Add(new Piece
                    {
                        PartId = part.Id, PartName = name, Strip = s, StripCount = n, W = w, H = h,
                        CanRotate = canRotate, PartThickness = part.Thickness, Seq = list.Count,
                    });
                }
            }
        }

        var results = new List<BoardResult>();
        foreach (string matId in matOrder)
        {
            MaterialDef mat = mats[matId];
            var ctx = new Ctx(mat, settings, kerf, trim, stock, piecesByMat[matId].Count);
            PlanMaterial(ctx, piecesByMat[matId], failed, plan.Warnings, results);
        }

        // Board order: material name, stock before bought, then larger boards first.
        int seq = 0;
        foreach (BoardResult r in results) r.Seq = seq++;
        IEnumerable<BoardResult> sortedBoards = results
            .OrderBy(x => x.MaterialName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Layout.Source == BoardSource.Stock ? 0 : 1)
            .ThenByDescending(x => x.Layout.Length)
            .ThenByDescending(x => x.Layout.Width)
            .ThenBy(x => x.Seq);
        foreach (BoardResult br in sortedBoards) plan.Boards.Add(br.Layout);

        foreach (Part part in parts)
        {
            if (part != null && part.Kind == PartKind.Board && failed.Contains(part.Id)
                && !plan.UnplacedPartIds.Contains(part.Id))
                plan.UnplacedPartIds.Add(part.Id);
        }
        return plan;
    }

    // ---------------------------------------------------------------- data

    private sealed class Piece
    {
        public string PartId = "";
        public string PartName = "";
        public int Strip, StripCount, Seq;
        public float W, H, PartThickness;
        public bool CanRotate;
    }

    private sealed class BoardSpec
    {
        public bool IsStock;
        public StockBoard? Stock;
        public float Length, Width, Thickness;
        public double Price;
        public float Area => Length * Width;
    }

    private sealed class BuyOption
    {
        public float Length, Width;
        public double Price;
        public float Area => Length * Width;
    }

    private sealed class Ctx
    {
        public readonly MaterialDef Mat;
        public readonly CutSettings Settings;
        public readonly float Kerf, Trim;
        public readonly List<BoardSpec> Units = new();
        public readonly List<BuyOption> Buys = new();
        public readonly bool PriceKnown;

        public Ctx(MaterialDef mat, CutSettings settings, float kerf, float trim, IReadOnlyList<StockBoard> stock, int pieceCount)
        {
            Mat = mat;
            Settings = settings;
            Kerf = kerf;
            Trim = trim;

            foreach (StockBoard sb in stock)
            {
                if (sb == null || sb.MaterialId != mat.Id) continue;
                if (!(sb.Length > 0f) || !(sb.Width > 0f) || sb.Quantity <= 0) continue;
                // No more boards of one kind can be needed than there are pieces.
                int count = Math.Min(sb.Quantity, Math.Max(1, pieceCount));
                for (int i = 0; i < count; i++)
                {
                    Units.Add(new BoardSpec
                    {
                        IsStock = true, Stock = sb, Length = sb.Length, Width = sb.Width,
                        Thickness = sb.Thickness > 0f ? sb.Thickness : mat.Thickness, Price = 0,
                    });
                }
            }

            foreach (BuySize bs in mat.BuySizes ?? new List<BuySize>())
            {
                if (bs == null || !(bs.Length > 0f) || !(bs.Width > 0f)) continue;
                Buys.Add(new BuyOption { Length = bs.Length, Width = bs.Width, Price = Math.Max(0, bs.Price) });
            }
            PriceKnown = Buys.Count > 0 && Buys.All(b => b.Price > 0);
        }

        public double Metric(double price, float area) => PriceKnown ? price : area;
    }

    private sealed class Placed
    {
        public Piece Piece = null!;
        public float X, Y;
        public bool Rotated;
    }

    private sealed class OpenBoard
    {
        public BoardSpec Spec = null!;
        public MaxRectsBin Bin = null!;
        public readonly List<Placed> Placed = new();
        public bool Shrunk;
    }

    private sealed class RunResult
    {
        public List<OpenBoard> Boards = new();
        public List<Piece> Unplaced = new();
        public double Cost;
        public float Free;
    }

    private sealed class BoardResult
    {
        public string MaterialName = "";
        public BoardLayout Layout = null!;
        public int Seq;
    }

    // ---------------------------------------------------------------- planning

    private static void PlanMaterial(Ctx c, List<Piece> allPieces, HashSet<string> failed, List<string> warnings,
        List<BoardResult> results)
    {
        // Parts with a piece that fits nowhere are rejected up front.
        var bad = new HashSet<string>();
        foreach (Piece p in allPieces)
        {
            if (bad.Contains(p.PartId) || Feasible(c, p)) continue;
            bad.Add(p.PartId);
            failed.Add(p.PartId);
            string size = Fmt.Dims(p.W, p.H);
            warnings.Add(c.Buys.Count == 0
                ? $"{p.PartName} ({size} mm) does not fit on any stock board of {c.Mat.Name}, and {c.Mat.Name} has no board sizes to buy."
                : $"{p.PartName} ({size} mm) is larger than every stock board and every purchasable size of {c.Mat.Name}.");
        }

        List<Piece> pieces = allPieces.Where(p => !bad.Contains(p.PartId)).ToList();
        if (pieces.Count == 0) return;

        var orders = new List<List<Piece>>
        {
            Sorted(pieces, (a, b) => (b.W * b.H).CompareTo(a.W * a.H)),
            Sorted(pieces, (a, b) => Math.Max(b.W, b.H).CompareTo(Math.Max(a.W, a.H))),
            Sorted(pieces, (a, b) => b.H.CompareTo(a.H)),
            Sorted(pieces, (a, b) => b.W.CompareTo(a.W)),
        };

        // buyPref: -1 cheapest fitting size, -2 best price per area, 0..n-1 a size tried first.
        var buyPrefs = new List<int>();
        if (c.Buys.Count > 0)
        {
            buyPrefs.Add(-1);
            buyPrefs.Add(-2);
            for (int i = 0; i < c.Buys.Count; i++) buyPrefs.Add(i);
        }
        else buyPrefs.Add(-1);

        var tieredModes = c.Settings.UseStockFirst ? new[] { true } : new[] { true, false };
        var stockPrefs = c.Units.Count > 0 ? new[] { 0, 1 } : new[] { 0 };

        RunResult? best = null;
        foreach (List<Piece> order in orders)
        foreach (int bp in buyPrefs)
        foreach (int sp in stockPrefs)
        foreach (bool tiered in tieredModes)
        {
            RunResult r = Attempt(c, order, bp, sp, tiered);
            if (best == null || Better(r, best)) best = r;
        }
        if (best == null) return;

        // Pieces the best run could not place: drop their whole parts.
        var dropped = new HashSet<string>();
        foreach (Piece p in best.Unplaced)
        {
            if (!dropped.Add(p.PartId)) continue;
            failed.Add(p.PartId);
            warnings.Add($"{p.PartName} could not be placed: the stock boards are used up and no purchasable size of {c.Mat.Name} has room left for it.");
        }

        foreach (OpenBoard ob in best.Boards)
        {
            List<Placed> kept = ob.Placed.Where(pl => !dropped.Contains(pl.Piece.PartId)).ToList();
            if (kept.Count == 0) continue;
            results.Add(new BoardResult { MaterialName = c.Mat.Name, Layout = ToLayout(c, ob, kept) });
        }
    }

    private static List<Piece> Sorted(List<Piece> pieces, Comparison<Piece> cmp)
    {
        // List.Sort is unstable, so break ties with the original sequence.
        var copy = new List<Piece>(pieces);
        copy.Sort((a, b) =>
        {
            int r = cmp(a, b);
            return r != 0 ? r : a.Seq.CompareTo(b.Seq);
        });
        return copy;
    }

    private static bool Better(RunResult a, RunResult b)
    {
        if (a.Unplaced.Count != b.Unplaced.Count) return a.Unplaced.Count < b.Unplaced.Count;
        if (Math.Abs(a.Cost - b.Cost) > 1e-6) return a.Cost < b.Cost;
        if (a.Boards.Count != b.Boards.Count) return a.Boards.Count < b.Boards.Count;
        return a.Free > b.Free + 0.5f;
    }

    private static bool Fits(Piece p, float boardLength, float boardWidth, float trim)
    {
        float uw = boardLength - 2 * trim, uh = boardWidth - 2 * trim;
        if (uw <= 0 || uh <= 0) return false;
        if (p.W <= uw + Eps && p.H <= uh + Eps) return true;
        return p.CanRotate && p.H <= uw + Eps && p.W <= uh + Eps;
    }

    private static bool ThicknessOk(BoardSpec spec, Piece p) => !spec.IsStock || spec.Thickness >= p.PartThickness - 0.5f;

    private static bool Feasible(Ctx c, Piece p)
    {
        foreach (BoardSpec u in c.Units)
            if (ThicknessOk(u, p) && Fits(p, u.Length, u.Width, c.Trim)) return true;
        foreach (BuyOption b in c.Buys)
            if (Fits(p, b.Length, b.Width, c.Trim)) return true;
        return false;
    }

    // ---------------------------------------------------------------- one packing run

    private static RunResult Attempt(Ctx c, List<Piece> order, int buyPref, int stockPref, bool tiered)
    {
        var open = new List<OpenBoard>();
        var used = new bool[c.Units.Count];
        var result = new RunResult();

        foreach (Piece p in order)
        {
            bool done;
            if (tiered)
                done = PlaceInOpen(c, open, p, 1) || OpenStock(c, open, used, p, stockPref)
                    || PlaceInOpen(c, open, p, 2) || OpenBuy(c, open, p, buyPref);
            else
                done = PlaceInOpen(c, open, p, 0) || OpenStock(c, open, used, p, stockPref)
                    || OpenBuy(c, open, p, buyPref);
            if (!done) result.Unplaced.Add(p);
        }

        foreach (OpenBoard ob in open) Shrink(c, ob);

        result.Boards = open;
        foreach (OpenBoard ob in open)
        {
            if (!ob.Spec.IsStock) result.Cost += c.Metric(ob.Spec.Price, ob.Spec.Area);
            if (!ob.Shrunk) result.Free = Math.Max(result.Free, ob.Bin.LargestFreeArea());
        }
        return result;
    }

    /// <summary>mode 0: any open board, 1: open stock boards only, 2: open bought boards only.</summary>
    private static bool PlaceInOpen(Ctx c, List<OpenBoard> open, Piece p, int mode)
    {
        OpenBoard? bestBoard = null;
        float bx = 0, by = 0, bs = 0, bl = 0;
        bool brot = false;

        foreach (OpenBoard ob in open)
        {
            if (mode == 1 && !ob.Spec.IsStock) continue;
            if (mode == 2 && ob.Spec.IsStock) continue;
            if (!ThicknessOk(ob.Spec, p)) continue;
            if (!ob.Bin.TryFind(p.W + c.Kerf, p.H + c.Kerf, p.CanRotate, out float x, out float y, out bool rot,
                    out float s, out float l)) continue;
            if (bestBoard == null || s < bs - Eps || (Math.Abs(s - bs) <= Eps && l < bl - Eps))
            {
                bestBoard = ob; bx = x; by = y; brot = rot; bs = s; bl = l;
            }
        }
        if (bestBoard == null) return false;
        Commit(c, bestBoard, p, bx, by, brot);
        return true;
    }

    private static bool OpenStock(Ctx c, List<OpenBoard> open, bool[] used, Piece p, int stockPref)
    {
        int pick = -1;
        for (int i = 0; i < c.Units.Count; i++)
        {
            if (used[i]) continue;
            BoardSpec u = c.Units[i];
            if (!ThicknessOk(u, p) || !Fits(p, u.Length, u.Width, c.Trim)) continue;
            if (pick < 0) { pick = i; continue; }
            float a = u.Area, b = c.Units[pick].Area;
            if (stockPref == 0 ? a < b - Eps : a > b + Eps) pick = i;
        }
        if (pick < 0) return false;

        OpenBoard ob = NewBoard(c, c.Units[pick]);
        if (!TryPlace(c, ob, p)) return false;
        used[pick] = true;
        open.Add(ob);
        return true;
    }

    private static bool OpenBuy(Ctx c, List<OpenBoard> open, Piece p, int buyPref)
    {
        BuyOption? pick = null;
        if (buyPref >= 0 && buyPref < c.Buys.Count && Fits(p, c.Buys[buyPref].Length, c.Buys[buyPref].Width, c.Trim))
        {
            pick = c.Buys[buyPref];
        }
        else
        {
            double bestKey = 0;
            foreach (BuyOption b in c.Buys)
            {
                if (!Fits(p, b.Length, b.Width, c.Trim)) continue;
                double metric = c.Metric(b.Price, b.Area);
                double key = buyPref == -2 ? metric / b.Area : metric;
                if (pick == null || key < bestKey - 1e-9 || (Math.Abs(key - bestKey) <= 1e-9 && b.Area < pick.Area))
                {
                    pick = b;
                    bestKey = key;
                }
            }
        }
        if (pick == null) return false;

        var spec = new BoardSpec
        {
            IsStock = false, Length = pick.Length, Width = pick.Width, Thickness = c.Mat.Thickness, Price = pick.Price,
        };
        OpenBoard ob = NewBoard(c, spec);
        if (!TryPlace(c, ob, p)) return false;
        open.Add(ob);
        return true;
    }

    private static OpenBoard NewBoard(Ctx c, BoardSpec spec) => new()
    {
        Spec = spec,
        Bin = new MaxRectsBin(spec.Length - 2 * c.Trim + c.Kerf, spec.Width - 2 * c.Trim + c.Kerf, c.Kerf),
    };

    private static bool TryPlace(Ctx c, OpenBoard ob, Piece p)
    {
        if (!ob.Bin.TryFind(p.W + c.Kerf, p.H + c.Kerf, p.CanRotate, out float x, out float y, out bool rot, out _, out _))
            return false;
        Commit(c, ob, p, x, y, rot);
        return true;
    }

    private static void Commit(Ctx c, OpenBoard ob, Piece p, float x, float y, bool rotated)
    {
        float w = rotated ? p.H : p.W, h = rotated ? p.W : p.H;
        ob.Bin.Place(x, y, w + c.Kerf, h + c.Kerf);
        ob.Placed.Add(new Placed { Piece = p, X = x, Y = y, Rotated = rotated });
    }

    /// <summary>Swaps a bought board for a cheaper size when the finished layout still fits inside it.</summary>
    private static void Shrink(Ctx c, OpenBoard ob)
    {
        if (ob.Spec.IsStock || ob.Placed.Count == 0) return;

        float right = 0, bottom = 0;
        foreach (Placed pl in ob.Placed)
        {
            right = Math.Max(right, pl.X + (pl.Rotated ? pl.Piece.H : pl.Piece.W));
            bottom = Math.Max(bottom, pl.Y + (pl.Rotated ? pl.Piece.W : pl.Piece.H));
        }

        double current = c.Metric(ob.Spec.Price, ob.Spec.Area);
        BuyOption? pick = null;
        double pickMetric = current;
        foreach (BuyOption b in c.Buys)
        {
            if (right > b.Length - 2 * c.Trim + Eps || bottom > b.Width - 2 * c.Trim + Eps) continue;
            double m = c.Metric(b.Price, b.Area);
            if (m < pickMetric - 1e-9 || (pick != null && Math.Abs(m - pickMetric) <= 1e-9 && b.Area < pick.Area))
            {
                pick = b;
                pickMetric = m;
            }
        }
        if (pick == null) return;

        ob.Spec = new BoardSpec
        {
            IsStock = false, Length = pick.Length, Width = pick.Width, Thickness = ob.Spec.Thickness, Price = pick.Price,
        };
        ob.Shrunk = true;
    }

    // ---------------------------------------------------------------- output

    private static BoardLayout ToLayout(Ctx c, OpenBoard ob, List<Placed> placed)
    {
        BoardSpec s = ob.Spec;
        var layout = new BoardLayout
        {
            Id = Ids.New("b"),
            MaterialId = c.Mat.Id,
            Source = s.IsStock ? BoardSource.Stock : BoardSource.Buy,
            StockBoardId = s.IsStock ? s.Stock?.Id : null,
            Length = s.Length,
            Width = s.Width,
            Thickness = s.Thickness,
            Price = s.IsStock ? 0 : s.Price,
        };
        if (s.IsStock)
        {
            string what = string.IsNullOrWhiteSpace(s.Stock?.Label) ? Fmt.Dims(s.Length, s.Width) : s.Stock!.Label;
            layout.Label = $"{c.Mat.Name}, from stock: {what}";
        }
        else
        {
            layout.Label = $"{c.Mat.Name}, buy {Fmt.Dims(s.Length, s.Width)}";
        }

        foreach (Placed pl in placed)
        {
            layout.Placements.Add(new Placement
            {
                PartId = pl.Piece.PartId,
                Strip = pl.Piece.Strip,
                StripCount = pl.Piece.StripCount,
                X = c.Trim + pl.X,
                Y = c.Trim + pl.Y,
                SizeX = pl.Rotated ? pl.Piece.H : pl.Piece.W,
                SizeY = pl.Rotated ? pl.Piece.W : pl.Piece.H,
                Rotated = pl.Rotated,
            });
        }
        return layout;
    }

    private static string PartLabel(Part p) => !string.IsNullOrWhiteSpace(p.Name) ? p.Name : p.Id;
}
