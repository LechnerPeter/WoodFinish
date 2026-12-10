using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using WoodFinish.Core;
using WoodFinish.Model;

namespace WoodFinish.UI;

/// <summary>
/// "Workshop" tab: what the user already owns (tools, boards in stock, supplies) and the material library
/// with the sizes each material can be bought in. Works without an open project.
/// Edits App.Inventory or App.Materials and calls the matching App.Notify... after each change.
/// </summary>
public partial class InventoryTab : MarginContainer
{
    private static readonly string[] KindNames = Enum.GetNames<MaterialKind>();

    private DataGrid<ToolItem> _tools = null!;
    private DataGrid<StockBoard> _boards = null!;
    private DataGrid<SupplyItem> _supplies = null!;
    private DataGrid<MaterialDef> _materials = null!;

    // Right side of the Materials page: the material being edited and its controls.
    private MaterialDef? _material;
    private bool _refreshing;
    private Label _panelEmpty = null!;
    private Control _panelContent = null!;
    private OptionButton _species = null!;
    private ColorPickerButton _baseColor = null!;
    private ColorPickerButton _grainColor = null!;
    private SpinBox _grainScale = null!;
    private Label _texturePath = null!;
    private LineEdit _supplier = null!;
    private TextEdit _notes = null!;
    private DataGrid<BuySize> _buySizes = null!;

    public override void _Ready()
    {
        var tabs = new TabContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        tabs.AddChild(BuildToolsPage());
        tabs.AddChild(BuildBoardsPage());
        tabs.AddChild(BuildSuppliesPage());
        tabs.AddChild(BuildMaterialsPage());
        AddChild(Ui.Pad(tabs));

        App.InventoryChanged += OnInventoryChanged;
        App.MaterialsChanged += OnMaterialsChanged;
        OnInventoryChanged();
        OnMaterialsChanged();
    }

    // ---- pages --------------------------------------------------------------------------------

    private static VBoxContainer Page(string name, string hint, Control buttons, Control grid)
    {
        VBoxContainer page = Ui.Column(Ui.Hint(hint), buttons, grid);
        page.Name = name;
        return page;
    }

    private VBoxContainer BuildToolsPage()
    {
        _tools = new DataGrid<ToolItem>(new[]
        {
            new GridColumn<ToolItem> { Title = "Name", Expand = true, Width = 200, Text = t => t.Name, SetText = (t, v) => t.Name = v },
            new GridColumn<ToolItem> { Title = "Category", Width = 150, Text = t => t.Category, SetText = (t, v) => t.Category = v },
            new GridColumn<ToolItem> { Title = "Notes", Width = 300, Text = t => t.Notes, SetText = (t, v) => t.Notes = v },
        })
        {
            EmptyText = "No tools yet. Press Add and type the name of a tool you own.",
        };
        _tools.RowEdited += _ => App.NotifyInventoryChanged();

        return Page("Tools", "Claude plans the work around the tools listed here.",
            Ui.Row(Ui.Button("Add", AddTool), Ui.Button("Remove", RemoveTool), Ui.Spacer()),
            _tools.Root);
    }

    private VBoxContainer BuildBoardsPage()
    {
        _boards = new DataGrid<StockBoard>(new[]
        {
            new GridColumn<StockBoard>
            {
                Title = "Material", Kind = GridCol.Choice, Width = 170,
                Text = b => App.MaterialName(b.MaterialId),
                Choices = _ => MaterialNames(),
                SetText = (b, v) => b.MaterialId = App.Materials.FirstOrDefault(m => m.Name == v)?.Id,
            },
            new GridColumn<StockBoard> { Title = "Label", Expand = true, Width = 160, Text = b => b.Label, SetText = (b, v) => b.Label = v },
            NumberColumn<StockBoard>("Length", b => b.Length, (b, v) => b.Length = (float)v, 90, MmText),
            NumberColumn<StockBoard>("Width", b => b.Width, (b, v) => b.Width = (float)v, 90, MmText),
            NumberColumn<StockBoard>("Thickness", b => b.Thickness, (b, v) => b.Thickness = (float)v, 90, MmText),
            NumberColumn<StockBoard>("Qty", b => b.Quantity, (b, v) => b.Quantity = (int)Math.Round(v), 60, WholeText),
            new GridColumn<StockBoard> { Title = "Location", Width = 130, Text = b => b.Location, SetText = (b, v) => b.Location = v },
            new GridColumn<StockBoard> { Title = "Notes", Width = 220, Text = b => b.Notes, SetText = (b, v) => b.Notes = v },
            new GridColumn<StockBoard> { Title = "Photo", Kind = GridCol.ReadOnly, Width = 60, Text = b => string.IsNullOrEmpty(b.PhotoPath) ? "" : "yes" },
        })
        {
            EmptyText = "No boards in stock. Press Add to record a board, offcut or sheet you have.",
        };
        _boards.RowEdited += _ => App.NotifyInventoryChanged();

        return Page("Boards in stock", "The cut plan uses these boards before buying new ones.",
            Ui.Row(
                Ui.Button("Add", AddBoard),
                Ui.Button("Duplicate", DuplicateBoard),
                Ui.Button("Remove", RemoveBoard),
                Ui.Button("Photo of the board…", ChangeBoardPhoto, "Attach a photo of the board face"),
                Ui.Button("Remove photo", ClearBoardPhoto),
                Ui.Spacer()),
            _boards.Root);
    }

    private VBoxContainer BuildSuppliesPage()
    {
        _supplies = new DataGrid<SupplyItem>(new[]
        {
            new GridColumn<SupplyItem> { Title = "Name", Expand = true, Width = 200, Text = s => s.Name, SetText = (s, v) => s.Name = v },
            new GridColumn<SupplyItem> { Title = "Category", Width = 150, Text = s => s.Category, SetText = (s, v) => s.Category = v },
            NumberColumn<SupplyItem>("Quantity", s => s.Quantity, (s, v) => s.Quantity = v, 90),
            new GridColumn<SupplyItem> { Title = "Unit", Width = 80, Text = s => s.Unit, SetText = (s, v) => s.Unit = v },
            new GridColumn<SupplyItem> { Title = "Notes", Width = 260, Text = s => s.Notes, SetText = (s, v) => s.Notes = v },
        })
        {
            EmptyText = "No supplies yet. Press Add to record glue, screws, finish or sandpaper.",
        };
        _supplies.RowEdited += _ => App.NotifyInventoryChanged();

        return Page("Supplies", "Glue, screws, finishes, sandpaper: Claude leaves these off the shopping list when you have enough.",
            Ui.Row(Ui.Button("Add", AddSupply), Ui.Button("Remove", RemoveSupply), Ui.Spacer()),
            _supplies.Root);
    }

    private Control BuildMaterialsPage()
    {
        _materials = new DataGrid<MaterialDef>(new[]
        {
            new GridColumn<MaterialDef> { Title = "Name", Expand = true, Width = 180, Text = m => m.Name, SetText = (m, v) => m.Name = v },
            new GridColumn<MaterialDef>
            {
                Title = "Kind", Kind = GridCol.Choice, Width = 110,
                Text = m => m.Kind.ToString(),
                Choices = _ => KindNames,
                SetText = (m, v) =>
                {
                    if (Enum.TryParse<MaterialKind>(v, out MaterialKind kind)) m.Kind = kind;
                },
            },
            NumberColumn<MaterialDef>("Thickness", m => m.Thickness, (m, v) => m.Thickness = (float)v, 90, MmText),
            new GridColumn<MaterialDef> { Title = "Grain", Kind = GridCol.Check, Width = 60, Check = m => m.HasGrain, SetCheck = (m, v) => m.HasGrain = v },
        })
        {
            EmptyText = "No materials yet. Press Add to create one.",
        };
        _materials.RowEdited += _ => App.NotifyMaterialsChanged();
        _materials.SelectionChanged += () => LoadPanel(_materials.Selected);

        var left = Ui.Column(
            Ui.Hint("The materials you buy. Pick one to edit its look, surface photo, supplier and buy sizes."),
            Ui.Row(
                Ui.Button("Add", AddMaterial),
                Ui.Button("Duplicate", DuplicateMaterial),
                Ui.Button("Remove", RemoveMaterial),
                Ui.Spacer()),
            _materials.Root);
        left.CustomMinimumSize = new Vector2(480, 0);

        BuildMaterialPanel();
        var right = Ui.Column(_panelEmpty, Ui.Scroll(_panelContent));

        var split = new HSplitContainer
        {
            Name = "Materials",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SplitOffset = 480,
        };
        split.AddChild(left);
        split.AddChild(right);
        return split;
    }

    /// <summary>Creates the editor for the selected material (shown on the right of the Materials page).</summary>
    private void BuildMaterialPanel()
    {
        _panelEmpty = Ui.Hint("Select a material on the left to edit its colour, surface photo, supplier and buy sizes.");

        _species = Ui.Options(WoodSpecies.All.Select(s => s.DisplayName).ToList(), 0, OnSpeciesPicked);

        _baseColor = new ColorPickerButton { CustomMinimumSize = new Vector2(120, 28) };
        _baseColor.ColorChanged += (Color c) =>
        {
            if (_refreshing || _material == null) return;
            _material.ColorHex = HexOf(c);
            App.NotifyMaterialsChanged();
        };

        _grainColor = new ColorPickerButton { CustomMinimumSize = new Vector2(120, 28) };
        _grainColor.ColorChanged += (Color c) =>
        {
            if (_refreshing || _material == null) return;
            _material.GrainColorHex = HexOf(c);
            App.NotifyMaterialsChanged();
        };

        _grainScale = Ui.Number(1.0, 0.2, 5.0, 0.1, v =>
        {
            if (_refreshing || _material == null) return;
            _material.GrainScale = (float)v;
            App.NotifyMaterialsChanged();
        });

        _texturePath = Ui.Label("", true);
        _supplier = Ui.Line("", v =>
        {
            if (_refreshing || _material == null) return;
            _material.Supplier = v;
            App.NotifyMaterialsChanged();
        }, "Shop or supplier");
        _notes = Ui.TextArea("", v =>
        {
            if (_refreshing || _material == null) return;
            _material.Notes = v;
            App.NotifyMaterialsChanged();
        }, 100);

        _buySizes = new DataGrid<BuySize>(new[]
        {
            new GridColumn<BuySize> { Title = "Label", Expand = true, Width = 140, Text = s => s.Label, SetText = (s, v) => s.Label = v },
            NumberColumn<BuySize>("Length", s => s.Length, (s, v) => s.Length = (float)v, 90, MmText),
            NumberColumn<BuySize>("Width", s => s.Width, (s, v) => s.Width = (float)v, 90, MmText),
            NumberColumn<BuySize>("Price", s => s.Price, (s, v) => s.Price = v, 90, EuroText),
        })
        {
            EmptyText = "No sizes yet. The cut plan can only buy the sizes listed here.",
        };
        _buySizes.Root.CustomMinimumSize = new Vector2(0, 180);
        _buySizes.RowEdited += _ => App.NotifyMaterialsChanged();

        _panelContent = Ui.Column(
            Ui.Field("Species", _species),
            Ui.Field("Base colour", _baseColor),
            Ui.Field("Grain colour", _grainColor),
            Ui.Field("Grain scale", _grainScale),
            Ui.Hint("Species sets the colours and the grain scale. Change them afterwards if you like."),
            Ui.Field("Surface photo", _texturePath),
            Ui.Row(
                Ui.Button("Choose…", ChooseSurfacePhoto, "A photo of the surface, tiled along the grain"),
                Ui.Button("Clear", ClearSurfacePhoto),
                Ui.Spacer()),
            Ui.Field("Supplier", _supplier),
            Ui.Heading("Notes"),
            _notes,
            Ui.Heading("Buy sizes"),
            Ui.Hint("When stock runs out, the cut plan buys boards in these sizes."),
            _buySizes.Root,
            Ui.Row(Ui.Button("Add size", AddBuySize), Ui.Button("Remove size", RemoveBuySize), Ui.Spacer()));

        LoadPanel(null);
    }

    // ---- inventory pages: actions -------------------------------------------------------------

    private void AddTool()
    {
        var tool = new ToolItem { Id = Ids.New("tool"), Name = "New tool" };
        App.Inventory.Tools.Add(tool);
        App.NotifyInventoryChanged();
        _tools.Select(new[] { tool });
    }

    private void RemoveTool()
    {
        ToolItem? tool = _tools.Selected;
        if (tool == null) { App.Status("Select a tool first."); return; }
        App.Inventory.Tools.Remove(tool);
        App.NotifyInventoryChanged();
    }

    private void AddBoard()
    {
        MaterialDef? first = App.Materials.FirstOrDefault();
        BuySize? size = first?.BuySizes.FirstOrDefault();
        var board = new StockBoard
        {
            Id = Ids.New("board"),
            MaterialId = first?.Id,
            Thickness = first?.Thickness ?? 18f,
            Length = size?.Length ?? 2000f,
            Width = size?.Width ?? 600f,
            Quantity = 1,
        };
        App.Inventory.Boards.Add(board);
        App.NotifyInventoryChanged();
        _boards.Select(new[] { board });
    }

    private void DuplicateBoard()
    {
        StockBoard? src = _boards.Selected;
        if (src == null) { App.Status("Select a board first."); return; }
        var copy = new StockBoard
        {
            Id = Ids.New("board"),
            MaterialId = src.MaterialId,
            Label = src.Label,
            Length = src.Length,
            Width = src.Width,
            Thickness = src.Thickness,
            Quantity = src.Quantity,
            Location = src.Location,
            Notes = src.Notes,
            PhotoPath = src.PhotoPath,
        };
        App.Inventory.Boards.Add(copy);
        App.NotifyInventoryChanged();
        _boards.Select(new[] { copy });
    }

    private void RemoveBoard()
    {
        StockBoard? board = _boards.Selected;
        if (board == null) { App.Status("Select a board first."); return; }
        App.Inventory.Boards.Remove(board);
        App.NotifyInventoryChanged();
    }

    private void ChangeBoardPhoto()
    {
        StockBoard? board = _boards.Selected;
        if (board == null) { App.Status("Select a board first."); return; }
        Dialogs.OpenFile("Photo of the board", ImageUtil.PhotoFilters, path =>
        {
            board.PhotoPath = path;
            App.NotifyInventoryChanged();
        });
    }

    private void ClearBoardPhoto()
    {
        StockBoard? board = _boards.Selected;
        if (board == null) { App.Status("Select a board first."); return; }
        board.PhotoPath = "";
        App.NotifyInventoryChanged();
    }

    private void AddSupply()
    {
        var supply = new SupplyItem { Id = Ids.New("sup"), Name = "New supply" };
        App.Inventory.Supplies.Add(supply);
        App.NotifyInventoryChanged();
        _supplies.Select(new[] { supply });
    }

    private void RemoveSupply()
    {
        SupplyItem? supply = _supplies.Selected;
        if (supply == null) { App.Status("Select a supply first."); return; }
        App.Inventory.Supplies.Remove(supply);
        App.NotifyInventoryChanged();
    }

    // ---- materials: actions -------------------------------------------------------------------

    private void AddMaterial()
    {
        // The MaterialDef defaults are the oak look, so a new material starts with oak colours.
        var material = new MaterialDef { Id = Ids.New("mat"), Name = "New material" };
        App.Materials.Add(material);
        App.NotifyMaterialsChanged();
        _materials.Select(new[] { material });
        LoadPanel(material);
    }

    private void DuplicateMaterial()
    {
        MaterialDef? src = _materials.Selected;
        if (src == null) { App.Status("Select a material first."); return; }
        var copy = new MaterialDef
        {
            Id = Ids.New("mat"),
            Name = src.Name + " (copy)",
            Kind = src.Kind,
            Species = src.Species,
            Thickness = src.Thickness,
            HasGrain = src.HasGrain,
            ColorHex = src.ColorHex,
            GrainColorHex = src.GrainColorHex,
            GrainScale = src.GrainScale,
            TexturePath = src.TexturePath,
            Supplier = src.Supplier,
            Notes = src.Notes,
            BuySizes = src.BuySizes
                .Select(s => new BuySize { Label = s.Label, Length = s.Length, Width = s.Width, Price = s.Price })
                .ToList(),
        };
        App.Materials.Add(copy);
        App.NotifyMaterialsChanged();
        _materials.Select(new[] { copy });
        LoadPanel(copy);
    }

    private void RemoveMaterial()
    {
        MaterialDef? material = _materials.Selected;
        if (material == null) { App.Status("Select a material first."); return; }

        int parts = App.Project?.Parts.Count(p => p.MaterialId == material.Id) ?? 0;
        int boards = App.Inventory.Boards.Count(b => b.MaterialId == material.Id);
        string message = $"Remove the material \"{material.Name}\"?";
        if (parts > 0 || boards > 0)
        {
            var uses = new List<string>();
            if (parts > 0) uses.Add($"{parts} part(s) of the open project use it.");
            if (boards > 0) uses.Add($"{boards} board(s) in stock are made of it.");
            message += "\n\n" + string.Join("\n", uses) + "\nThose will show no material until you choose another one.";
        }

        Dialogs.Confirm("Remove material", message, () =>
        {
            App.Materials.Remove(material);
            App.NotifyMaterialsChanged();
        }, "Remove");
    }

    private void OnSpeciesPicked(int index)
    {
        if (_refreshing || _material == null || index < 0 || index >= WoodSpecies.All.Count) return;
        WoodSpeciesInfo info = WoodSpecies.All[index];
        _material.Species = info.Key;
        _material.ColorHex = info.ColorHex;
        _material.GrainColorHex = info.GrainColorHex;
        _material.GrainScale = info.GrainScale;
        ShowLooks(_material);
        App.NotifyMaterialsChanged();
    }

    private void ChooseSurfacePhoto()
    {
        MaterialDef? material = _material;
        if (material == null) return;
        Dialogs.OpenFile("Surface photo of the material", ImageUtil.PhotoFilters, path =>
        {
            material.TexturePath = path;
            if (_material == material) _texturePath.Text = path;
            App.NotifyMaterialsChanged();
        });
    }

    private void ClearSurfacePhoto()
    {
        if (_material == null) return;
        _material.TexturePath = "";
        _texturePath.Text = "None (the drawn wood look is used)";
        App.NotifyMaterialsChanged();
    }

    private void AddBuySize()
    {
        if (_material == null) { App.Status("Select a material first."); return; }
        var size = new BuySize { Length = 2000f, Width = 600f };
        _material.BuySizes.Add(size);
        _buySizes.SetRows(_material.BuySizes);
        _buySizes.Select(new[] { size });
        App.NotifyMaterialsChanged();
    }

    private void RemoveBuySize()
    {
        BuySize? size = _buySizes.Selected;
        if (_material == null || size == null) { App.Status("Select a size first."); return; }
        _material.BuySizes.Remove(size);
        _buySizes.SetRows(_material.BuySizes);
        App.NotifyMaterialsChanged();
    }

    // ---- materials: the right-hand editor -----------------------------------------------------

    /// <summary>Shows a material in the editor. Null hides it. Only called when the selection changes.</summary>
    private void LoadPanel(MaterialDef? material)
    {
        _material = material;
        _panelEmpty.Visible = material == null;
        _panelContent.Visible = material != null;
        if (material == null) return;

        bool was = _refreshing;
        _refreshing = true;
        try
        {
            _species.Selected = SpeciesIndex(material.Species);
            ShowLooks(material);
            _texturePath.Text = string.IsNullOrEmpty(material.TexturePath)
                ? "None (the drawn wood look is used)"
                : material.TexturePath;
            _supplier.Text = material.Supplier;
            _notes.Text = material.Notes;
            _buySizes.SetRows(material.BuySizes);
        }
        finally
        {
            _refreshing = was;
        }
    }

    /// <summary>Copies the colours and grain scale of a material into the editor controls without reporting a change.</summary>
    private void ShowLooks(MaterialDef material)
    {
        bool was = _refreshing;
        _refreshing = true;
        try
        {
            _baseColor.Color = new Color(material.ColorHex);
            _grainColor.Color = new Color(material.GrainColorHex);
            _grainScale.SetValueNoSignal(material.GrainScale);
        }
        finally
        {
            _refreshing = was;
        }
    }

    private static int SpeciesIndex(string key)
    {
        for (int i = 0; i < WoodSpecies.All.Count; i++)
        {
            if (string.Equals(WoodSpecies.All[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return 0;
    }

    private static string HexOf(Color color) => "#" + color.ToHtml(false);

    // ---- refresh ------------------------------------------------------------------------------

    private void OnInventoryChanged()
    {
        SyncRows(_tools, App.Inventory.Tools);
        SyncRows(_boards, App.Inventory.Boards);
        SyncRows(_supplies, App.Inventory.Supplies);
    }

    private void OnMaterialsChanged()
    {
        SyncRows(_materials, App.Materials);
        // Board rows show material names, so they change with the library too.
        SyncRows(_boards, App.Inventory.Boards);

        // The editor is only reloaded when the selected material changes (or the library was replaced).
        // Reloading on every change would take the text out of the field the user is typing in.
        MaterialDef? selected = _materials.Selected;
        if (!ReferenceEquals(selected, _material)) LoadPanel(selected);
    }

    /// <summary>
    /// Shows the rows. When they are the same objects as before, only the cell texts are refreshed,
    /// so a cell being edited is not lost; otherwise the rows are rebuilt.
    /// </summary>
    private static void SyncRows<T>(DataGrid<T> grid, IReadOnlyList<T> rows) where T : class
    {
        if (grid.Rows.SequenceEqual(rows, ReferenceEqualityComparer.Instance)) grid.Refresh();
        else grid.SetRows(rows);
    }

    private static List<string> MaterialNames() => App.Materials.Select(m => m.Name).ToList();

    // ---- column helpers -----------------------------------------------------------------------

    private static GridColumn<T> NumberColumn<T>(string title, Func<T, double> get, Action<T, double> set, int width,
        Func<double, string>? format = null) where T : class
    {
        return new GridColumn<T>
        {
            Title = title,
            Kind = GridCol.Number,
            Width = width,
            Number = get,
            SetNumber = set,
            Format = format,
            Min = 0,
        };
    }

    private static string MmText(double v) => Fmt.Mm((float)v);
    private static string WholeText(double v) => Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
    private static string EuroText(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
}
