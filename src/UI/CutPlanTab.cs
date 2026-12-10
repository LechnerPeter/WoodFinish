using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WoodFinish.Core;
using WoodFinish.CutPlanning;
using WoodFinish.Model;

namespace WoodFinish.UI;

/// <summary>Cut plan: plans the board parts onto boards and shows a scale drawing of every board.</summary>
public partial class CutPlanTab : MarginContainer
{
    private const float FitStep = 10f;

    private Label _hint = null!;
    private Control _content = null!;
    private Label _summary = null!;
    private Label _problems = null!;
    private Button _planButton = null!;
    private Button _shoppingButton = null!;
    private VBoxContainer _cards = null!;
    private ScrollContainer _scroll = null!;

    private Label _pieceLabel = null!;
    private Button _turnButton = null!;
    private OptionButton _moveTarget = null!;
    private Button _moveButton = null!;

    private readonly List<Action> _settingRefreshers = new();
    private readonly List<BoardDiagram> _diagrams = new();
    private List<BoardLayout> _moveBoards = new();

    private Button _sizesToggle = null!;
    private VBoxContainer _sizesBox = null!;
    private bool _sizesOpen;
    private bool _editingSizes;

    private BoardLayout? _selBoard;
    private Placement? _selPlacement;

    public CutPlanTab()
    {
    }

    public override void _Ready()
    {
        _hint = Ui.Hint("");

        _summary = Ui.Label("", true);
        _problems = Ui.Label("", true);
        _problems.AddThemeColorOverride("font_color", Ui.Warn);

        _planButton = Ui.Button("Plan boards", OnPlanPressed,
            "Work out which parts to cut from which board: your own stock first, then boards to buy");
        _planButton.AddThemeColorOverride("font_color", Colors.White);
        _shoppingButton = Ui.Button("Put boards to buy on the shopping list", OnShoppingPressed,
            "Replace the wood entries of the shopping list that came from the cut plan with the boards of this plan");

        _pieceLabel = Ui.Label("");
        _turnButton = Ui.Button("Turn 90°", OnTurnPressed, "Turn the selected piece by 90°. Only possible when the grain allows it.");
        _moveTarget = new OptionButton { CustomMinimumSize = new Vector2(220, 0) };
        _moveButton = Ui.Button("Move to board", OnMovePressed,
            "Move the selected piece to the board chosen in the list. It is put at the first free spot.");

        _cards = new VBoxContainer();
        _cards.AddThemeConstantOverride("separation", Ui.Gap * 2);
        _scroll = Ui.Scroll(_cards);

        var settings = new HFlowContainer();
        settings.AddThemeConstantOverride("h_separation", Ui.Gap * 2);
        settings.AddThemeConstantOverride("v_separation", Ui.Gap);
        settings.AddChild(NumberSetting("Saw cut", "Width of the saw blade cut. This much space is kept free between neighbouring parts.",
            c => c.Kerf, (c, v) => c.Kerf = v));
        settings.AddChild(NumberSetting("Edge trim", "Unusable strip along every edge of a board (rough, cracked or damaged edges).",
            c => c.EdgeTrim, (c, v) => c.EdgeTrim = v));
        settings.AddChild(NumberSetting("Extra length", "Added to the length of every part when cutting. You trim it off later.",
            c => c.OversizeLength, (c, v) => c.OversizeLength = v));
        settings.AddChild(NumberSetting("Extra width", "Added to the width of every part when cutting. You trim it off later.",
            c => c.OversizeWidth, (c, v) => c.OversizeWidth = v));
        settings.AddChild(NumberSetting("Glue-up allowance", "Extra width of every strip of a glued-up panel, lost when jointing the edges.",
            c => c.GlueUpAllowance, (c, v) => c.GlueUpAllowance = v));
        settings.AddChild(BoolSetting("Use my stock first", "Use boards and offcuts you already have before buying new ones.",
            c => c.UseStockFirst, (c, v) => c.UseStockFirst = v));
        settings.AddChild(BoolSetting("Allow turning parts without grain",
            "Parts whose material has no grain (for example MDF) may be turned by 90° on the board to save material.",
            c => c.AllowRotation, (c, v) => c.AllowRotation = v));

        var pieceRow = new HFlowContainer();
        pieceRow.AddThemeConstantOverride("h_separation", Ui.Gap);
        pieceRow.AddChild(_pieceLabel);
        pieceRow.AddChild(_turnButton);
        pieceRow.AddChild(_moveTarget);
        pieceRow.AddChild(_moveButton);

        _sizesToggle = Ui.Button("", () =>
        {
            _sizesOpen = !_sizesOpen;
            RebuildSizes();
        }, "The board sizes the plan may buy for each material of this project. Change, add or remove sizes here, then plan again.");
        _sizesToggle.Alignment = HorizontalAlignment.Left;
        _sizesBox = new VBoxContainer();
        _sizesBox.AddThemeConstantOverride("separation", Ui.Gap);

        _content = Ui.Expand(Ui.Column(
            settings,
            _sizesToggle,
            _sizesBox,
            Ui.Row(_planButton, _shoppingButton),
            _summary,
            _problems,
            pieceRow,
            _scroll));

        AddChild(Ui.Pad(Ui.Column(_hint, _content)));

        App.ProjectChanged += Refresh;
        App.CutPlanChanged += Refresh;
        App.PartsChanged += Refresh;
        App.MaterialsChanged += Refresh;
        App.SelectionChanged += OnSelectionChanged;
        Refresh();
    }

    // ---- settings -----------------------------------------------------------------------------

    private Control NumberSetting(string label, string tooltip, Func<CutSettings, float> get, Action<CutSettings, float> set)
    {
        SpinBox spin = Ui.Number(0, 0, 500, 0.5, v =>
        {
            if (App.Project == null) return;
            set(App.Project.Cut, (float)v);
            App.MarkDirty();
        }, " mm");
        spin.TooltipText = tooltip;
        spin.CustomMinimumSize = new Vector2(110, 0);
        _settingRefreshers.Add(() => spin.SetValueNoSignal(get(App.Project?.Cut ?? new CutSettings())));

        var text = new Label { Text = label, TooltipText = tooltip, MouseFilter = MouseFilterEnum.Pass, VerticalAlignment = VerticalAlignment.Center };
        return Ui.Row(text, spin);
    }

    private Control BoolSetting(string label, string tooltip, Func<CutSettings, bool> get, Action<CutSettings, bool> set)
    {
        CheckBox box = Ui.Check(label, false, on =>
        {
            if (App.Project == null) return;
            set(App.Project.Cut, on);
            App.MarkDirty();
            RefreshPieceActions();
        });
        box.TooltipText = tooltip;
        _settingRefreshers.Add(() => box.SetPressedNoSignal(get(App.Project?.Cut ?? new CutSettings())));
        return box;
    }

    // ---- board sizes --------------------------------------------------------------------------

    /// <summary>The materials the board parts of the project use, in library order.</summary>
    private static List<MaterialDef> UsedMaterials(Project project)
    {
        var ids = new HashSet<string>(project.Parts
            .Where(p => p.Kind == PartKind.Board && !string.IsNullOrEmpty(p.MaterialId))
            .Select(p => p.MaterialId!));
        return App.Materials.Where(m => ids.Contains(m.Id)).ToList();
    }

    /// <summary>Saves the library after a change made in this section without rebuilding the fields being edited.</summary>
    private void SizesEdited(bool rebuild)
    {
        _editingSizes = !rebuild;
        try { App.NotifyMaterialsChanged(); }
        finally { _editingSizes = false; }
        App.Status("Board sizes changed. Press \"Plan boards\" to plan with them.");
    }

    private void RebuildSizes()
    {
        Ui.Clear(_sizesBox);
        Project? project = App.Project;
        List<MaterialDef> used = project == null ? new List<MaterialDef>() : UsedMaterials(project);
        _sizesToggle.Text = (_sizesOpen ? "▾ " : "▸ ") + "Boards to cut from";
        _sizesToggle.Visible = used.Count > 0;
        _sizesBox.Visible = _sizesOpen && used.Count > 0;
        if (!_sizesBox.Visible) return;

        foreach (MaterialDef material in used)
        {
            var column = new VBoxContainer();
            int own = App.Inventory.Boards.Where(b => b.MaterialId == material.Id).Sum(b => Math.Max(0, b.Quantity));
            string stock = own == 0 ? "none in your stock" : own == 1 ? "1 board in your stock" : $"{own} boards in your stock";
            column.AddChild(Ui.Label($"{material.Name} ({stock}; stock is edited on the Workshop tab). Sizes to buy:", true));

            if (material.BuySizes.Count == 0)
                column.AddChild(Ui.Hint("No size to buy yet, so only your stock can be used."));

            foreach (BuySize size in material.BuySizes.ToList())
            {
                SpinBox length = Ui.Number(size.Length, 0, 10000, 1, v => { size.Length = (float)v; SizesEdited(false); }, " mm");
                SpinBox width = Ui.Number(size.Width, 0, 10000, 1, v => { size.Width = (float)v; SizesEdited(false); }, " mm");
                SpinBox price = Ui.Number(size.Price, 0, 100000, 0.01, v => { size.Price = v; SizesEdited(false); }, " €");
                length.CustomMinimumSize = new Vector2(120, 0);
                width.CustomMinimumSize = new Vector2(120, 0);
                price.CustomMinimumSize = new Vector2(120, 0);
                price.TooltipText = "Price of one board. 0 means unknown; the plan then goes by area.";
                Button remove = Ui.Button("Remove", () => { material.BuySizes.Remove(size); SizesEdited(true); },
                    "The plan no longer buys this size");
                column.AddChild(Ui.Row(Ui.Label("Length"), length, Ui.Label("Width"), width, Ui.Label("Price"), price, remove, Ui.Spacer()));
            }

            column.AddChild(Ui.Row(Ui.Button("Add size", () =>
            {
                BuySize? last = material.BuySizes.LastOrDefault();
                material.BuySizes.Add(new BuySize { Length = last?.Length ?? 2000, Width = last?.Width ?? 600 });
                SizesEdited(true);
            }, "Another size this material can be bought in"), Ui.Spacer()));

            _sizesBox.AddChild(Ui.Panel(Ui.Pad(column)));
        }
    }

    // ---- refresh ------------------------------------------------------------------------------

    private static bool HasPlannableParts(Project project)
    {
        return project.Parts.Any(p => p.Kind == PartKind.Board && !string.IsNullOrEmpty(p.MaterialId));
    }

    private void Refresh()
    {
        Project? project = App.Project;
        if (project == null)
        {
            _hint.Text = "Create or open a project with the Project menu.";
            _hint.Visible = true;
            _content.Visible = false;
            ClearCards();
            return;
        }

        CutPlan? plan = project.CutPlan;
        bool plannable = HasPlannableParts(project);
        bool hasBoards = plan != null && plan.Boards.Count > 0;
        _content.Visible = plannable || hasBoards;
        _hint.Visible = !plannable;
        _hint.Text = project.Parts.Any(p => p.Kind == PartKind.Board)
            ? "Give the parts a material on the Model tab first."
            : "This project has no parts to cut yet. Import a model and give its parts a material on the Model tab first.";
        if (!_content.Visible)
        {
            ClearCards();
            return;
        }

        foreach (Action refresh in _settingRefreshers) refresh();
        _planButton.Disabled = !plannable;
        _shoppingButton.Disabled = plan == null || !plan.Boards.Any(b => b.Source == BoardSource.Buy);

        if (!_editingSizes) RebuildSizes();
        RefreshSummary(plan);
        RebuildCards(plan);
        RefreshPieceActions();
    }

    private void RefreshSummary(CutPlan? plan)
    {
        if (plan == null)
        {
            _summary.Text = "Not planned yet. Press \"Plan boards\".";
            _problems.Visible = false;
            return;
        }

        CutPlanSummary s = CutPlanStats.Summarize(plan);
        string cost = s.BoardsToBuy == 0
            ? ""
            : s.HasUnknownPrices
                ? (s.BuyCost > 0 ? $"{Fmt.Eur(s.BuyCost)} (some prices are unknown)" : "price unknown")
                : Fmt.Eur(s.BuyCost);
        var parts = new List<string>
        {
            $"Boards from stock: {s.BoardsFromStock}",
            $"Boards to buy: {s.BoardsToBuy}",
        };
        if (cost.Length > 0) parts.Add($"Cost: {cost}");
        parts.Add($"Waste: {Fmt.Percent(s.WastePercent)}");
        _summary.Text = string.Join("   |   ", parts);

        var lines = new List<string>(plan.Warnings);
        if (plan.UnplacedPartIds.Count > 0)
            lines.Add("Not placed on any board: " + string.Join(", ", plan.UnplacedPartIds.Select(App.PartName)) + ".");
        _problems.Text = string.Join("\n", lines);
        _problems.Visible = lines.Count > 0;
    }

    private void ClearCards()
    {
        _diagrams.Clear();
        Ui.Clear(_cards);
    }

    private void RebuildCards(CutPlan? plan)
    {
        int scrollPosition = _scroll.ScrollVertical;
        ClearCards();
        Project? project = App.Project;
        if (plan == null || project == null) return;

        // The selected piece must still be on a board of this plan.
        if (_selPlacement != null && !plan.Boards.Any(b => b.Placements.Contains(_selPlacement)))
        {
            _selBoard = null;
            _selPlacement = null;
        }

        for (int i = 0; i < plan.Boards.Count; i++)
        {
            BoardLayout board = plan.Boards[i];
            var column = new VBoxContainer();
            column.AddThemeConstantOverride("separation", 4);

            string header = $"Board {i + 1}: {board.Label}  |  {Fmt.Dims(board.Length, board.Width, board.Thickness)} mm"
                + $"  |  waste {Fmt.Percent(CutPlanStats.WastePercent(board))}";
            header += board.Source == BoardSource.Buy ? $"  |  to buy, {Fmt.Eur(board.Price)}" : "  |  from stock";
            column.AddChild(Ui.Label(header, true));

            foreach (string problem in CutPlanStats.Validate(board, project.Cut, App.PartName))
            {
                Label label = Ui.Label(problem, true);
                label.AddThemeColorOverride("font_color", Ui.Bad);
                column.AddChild(label);
            }

            var diagram = new BoardDiagram();
            diagram.SetBoard(board);
            diagram.PieceSelected += OnPieceSelected;
            _diagrams.Add(diagram);
            column.AddChild(diagram);

            _cards.AddChild(Ui.Panel(Ui.Pad(column)));
        }

        // Rebuilding resets the scroll position; put it back once the new layout exists.
        Callable.From(() => { _scroll.ScrollVertical = scrollPosition; }).CallDeferred();
    }

    private void OnSelectionChanged()
    {
        foreach (BoardDiagram diagram in _diagrams) diagram.QueueRedraw();
        if (_selPlacement != null && !App.SelectedPartIds.Contains(_selPlacement.PartId))
        {
            _selBoard = null;
            _selPlacement = null;
        }
        RefreshPieceActions();
    }

    // ---- piece actions ------------------------------------------------------------------------

    private void OnPieceSelected(BoardLayout board, Placement? piece)
    {
        _selBoard = piece == null ? null : board;
        _selPlacement = piece;
        RefreshPieceActions();
    }

    private static bool CanTurn(Placement piece)
    {
        CutSettings? cut = App.Project?.Cut;
        if (cut == null || !cut.AllowRotation) return false;
        Part? part = App.FindPart(piece.PartId);
        if (part == null) return false;
        if (part.AllowRotation.HasValue) return part.AllowRotation.Value;
        MaterialDef? material = App.FindMaterial(part.MaterialId);
        return material != null && !material.HasGrain;
    }

    private void RefreshPieceActions()
    {
        CutPlan? plan = App.Project?.CutPlan;
        Placement? piece = _selPlacement;
        BoardLayout? board = _selBoard;

        _moveTarget.Clear();
        _moveBoards = new List<BoardLayout>();

        if (piece == null || board == null || plan == null)
        {
            _pieceLabel.Text = "Piece: click one on a board to select it.";
            _turnButton.Disabled = true;
            _moveTarget.Disabled = true;
            _moveButton.Disabled = true;
            return;
        }

        string name = App.PartName(piece.PartId);
        if (piece.StripCount > 1) name += $" (strip {piece.Strip + 1}/{piece.StripCount})";
        _pieceLabel.Text = $"Piece: {name}, {Fmt.Dims(piece.SizeX, piece.SizeY)} mm";
        _turnButton.Disabled = !CanTurn(piece);

        for (int i = 0; i < plan.Boards.Count; i++)
        {
            BoardLayout other = plan.Boards[i];
            if (other == board || other.MaterialId != board.MaterialId) continue;
            _moveBoards.Add(other);
            _moveTarget.AddItem($"Board {i + 1}: {other.Label}");
        }
        bool any = _moveBoards.Count > 0;
        _moveTarget.Disabled = !any;
        _moveButton.Disabled = !any;
        if (any) _moveTarget.Select(0);
    }

    private void OnTurnPressed()
    {
        Placement? piece = _selPlacement;
        if (piece == null || !CanTurn(piece)) return;
        (piece.SizeX, piece.SizeY) = (piece.SizeY, piece.SizeX);
        piece.Rotated = !piece.Rotated;
        piece.Manual = true;
        App.NotifyCutPlanChanged();
    }

    private void OnMovePressed()
    {
        Placement? piece = _selPlacement;
        BoardLayout? from = _selBoard;
        int index = _moveTarget.Selected;
        if (piece == null || from == null || index < 0 || index >= _moveBoards.Count) return;

        BoardLayout target = _moveBoards[index];
        CutSettings cut = App.Project?.Cut ?? new CutSettings();
        float trim = Math.Max(0f, cut.EdgeTrim);

        bool fits = TryFindSpot(target, piece, cut, out float x, out float y);
        if (fits)
        {
            piece.X = x;
            piece.Y = y;
        }
        else
        {
            piece.X = trim;
            piece.Y = trim;
        }
        piece.Manual = true;
        from.Placements.Remove(piece);
        target.Placements.Add(piece);
        _selBoard = target;
        App.NotifyCutPlanChanged();
        App.Status(fits
            ? "Piece moved to the other board."
            : "Piece moved, but there is no free spot for it. Drag it to where it fits.");
    }

    /// <summary>First position (scanning the usable area row by row) where the piece keeps the saw cut distance to all others.</summary>
    private static bool TryFindSpot(BoardLayout target, Placement piece, CutSettings cut, out float x, out float y)
    {
        float kerf = Math.Max(0f, cut.Kerf);
        float trim = Math.Max(0f, cut.EdgeTrim);
        float maxX = target.Length - trim - piece.SizeX;
        float maxY = target.Width - trim - piece.SizeY;
        x = trim;
        y = trim;
        if (maxX < trim - 0.01f || maxY < trim - 0.01f) return false;

        var probe = new Placement { SizeX = piece.SizeX, SizeY = piece.SizeY };
        for (float py = trim; py <= maxY + 0.01f; py += FitStep)
        {
            for (float px = trim; px <= maxX + 0.01f; px += FitStep)
            {
                probe.X = px;
                probe.Y = py;
                if (target.Placements.Any(o => CutPlanStats.TooClose(probe, o, kerf))) continue;
                x = px;
                y = py;
                return true;
            }
        }
        return false;
    }

    // ---- planning -----------------------------------------------------------------------------

    private void OnPlanPressed()
    {
        Project? project = App.Project;
        if (project == null) return;

        bool hasManual = project.CutPlan != null
            && project.CutPlan.Boards.Any(b => b.Placements.Any(p => p.Manual));
        if (hasManual)
        {
            Dialogs.Confirm("Plan the boards again?",
                "Some pieces were moved or turned by hand. Planning again throws those changes away.",
                PlanBoards, "Plan again");
            return;
        }
        PlanBoards();
    }

    private async void PlanBoards()
    {
        try
        {
            Project? project = App.Project;
            if (project == null) return;

            // Copies are taken here on the main thread; the worker never sees the live lists.
            List<Part> parts = project.Parts.ToList();
            List<MaterialDef> materials = App.Materials.ToList();
            List<StockBoard> stock = App.Inventory.Boards.ToList();
            CutSettings c = project.Cut;
            var settings = new CutSettings
            {
                Kerf = c.Kerf,
                EdgeTrim = c.EdgeTrim,
                OversizeLength = c.OversizeLength,
                OversizeWidth = c.OversizeWidth,
                GlueUpAllowance = c.GlueUpAllowance,
                UseStockFirst = c.UseStockFirst,
                AllowRotation = c.AllowRotation,
            };

            int copies = Math.Max(1, project.Quantity);
            CutPlan? plan = null;
            bool ok = await App.RunBusyAsync("Planning boards…", "Planning failed", async () =>
            {
                plan = await Task.Run(() => CutOptimizer.Run(parts, materials, stock, settings, copies));
            });
            if (!ok || plan == null || App.Project != project) return;

            _selBoard = null;
            _selPlacement = null;
            project.CutPlan = plan;
            App.NotifyCutPlanChanged();

            CutPlanSummary s = CutPlanStats.Summarize(plan);
            App.Status($"Cut plan ready: {s.BoardsFromStock} boards from stock, {s.BoardsToBuy} to buy.");
        }
        catch (Exception e)
        {
            App.ReportError("Planning failed", e);
        }
    }

    private void OnShoppingPressed()
    {
        Project? project = App.Project;
        CutPlan? plan = project?.CutPlan;
        if (project == null || plan == null) return;

        List<ShoppingItem> old = project.Shopping.Where(s => s.Source == PlanSource.CutPlan).ToList();
        List<ShoppingItem> fresh = CutPlanStats.BoardsToBuy(plan, App.Materials);
        foreach (ShoppingItem item in fresh)
        {
            item.Id = Ids.New("s");
            item.Source = PlanSource.CutPlan;
            ShoppingItem? previous = old.FirstOrDefault(o => o.Name == item.Name && o.Spec == item.Spec);
            if (previous != null) item.Bought = previous.Bought;
        }

        project.Shopping.RemoveAll(s => s.Source == PlanSource.CutPlan);
        project.Shopping.AddRange(fresh);
        App.NotifyPlanChanged();

        App.Status(fresh.Count == 0
            ? "No boards to buy: the shopping list entries from the cut plan were removed."
            : $"Put {fresh.Count} board entries from the cut plan on the shopping list.");
    }
}
