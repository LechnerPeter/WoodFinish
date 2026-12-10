using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WoodFinish.Core;
using WoodFinish.Model;
using WoodFinish.Viewer;

namespace WoodFinish.UI;

/// <summary>
/// The Model tab: the imported model in 3D next to the table of its parts. Select parts, give them a
/// material, fix the grain direction and mark parts that are bought instead of cut.
/// </summary>
public partial class ModelTab : MarginContainer
{
    private const string NoMaterial = "No material";
    private static readonly string[] KindLabels = { "Cut from a board", "Bought ready-made", "Ignored" };
    private static readonly string[] RotationLabels = { "Decide by material", "Yes, either way round", "No, keep the grain direction" };

    // Left side
    // The parts as a list of names; pressing one unfolds its properties right below it.
    private VBoxContainer _list = null!;
    private Control _inspector = null!;
    private readonly List<Part> _rowParts = new();
    private readonly List<Button> _rowButtons = new();
    private string? _primaryId;
    private Control _nameRow = null!;
    private LineEdit _nameEdit = null!;
    private Label _summary = null!;
    private Label _inspectorTitle = null!;
    private Label _inspectorHint = null!;
    private Control _inspectorBody = null!;
    private OptionButton _typeOption = null!;
    private OptionButton _materialOption = null!;
    private List<MaterialFamily> _families = new();
    private OptionButton _kindOption = null!;
    private SpinBox _stripsSpin = null!;
    private SpinBox _thicknessSpin = null!;
    private OptionButton _rotationOption = null!;
    private Control _notesRow = null!;
    private LineEdit _notesEdit = null!;
    private Label _info = null!;

    // Right side
    private ModelViewport _viewport = null!;
    private Label _viewHint = null!;
    private OptionButton _upOption = null!;

    // Labels offered for materials, index 0 is "No material"; _materialLabels[i + 1] belongs to _materialIds[i].
    private List<string> _materialLabels = new() { NoMaterial };
    private List<MaterialDef> _materialList = new();

    // True while controls are set from code.
    private bool _refreshing;

    // True while a selection change that came from the table is being passed on, so the table is not reset.
    private bool _selectionFromGrid;

    public ModelTab()
    {
    }

    public override void _Ready()
    {
        AddChild(Ui.Pad(BuildLayout()));

        ProjectOps.RenderProvider = () => _viewport.Capture();

        App.ProjectChanged += OnProjectChanged;
        App.PartsChanged += OnPartsChanged;
        App.MaterialsChanged += OnMaterialsChanged;
        App.CutPlanChanged += RebuildViewport;
        App.SelectionChanged += OnSelectionChanged;

        OnProjectChanged();
    }

    // ---------------------------------------------------------------- layout

    private Control BuildLayout()
    {
        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        split.AddChild(BuildLeft());
        split.AddChild(BuildRight());
        return split;
    }

    private Control BuildLeft()
    {
        _list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", 2);
        ScrollContainer listScroll = Ui.Scroll(_list);

        _summary = Ui.Label("", true);

        // Inspector
        _inspectorTitle = Ui.Heading("");
        _inspectorHint = Ui.Hint("Press a part in the list or in the 3D view to unfold its properties. Ctrl or Shift adds parts, and the properties then apply to all of them.");

        _typeOption = Ui.Options(MaterialPicker.TypeLabels, 0, OnTypePicked);
        _typeOption.TooltipText = "Choose the type first, then the exact material below.";
        _materialOption = Ui.Options(new[] { NoMaterial }, 0, OnMaterialPicked);
        _materialOption.TooltipText = "The thickness is taken from each part. When the library has no entry of that thickness yet, one is added.";
        _kindOption = Ui.Options(KindLabels, 0, OnKindPicked);
        _stripsSpin = Ui.Number(1, 1, 20, 1, OnStripsChanged);
        _thicknessSpin = Ui.Number(18, 0.1, 300, 0.1, OnMaterialThicknessChanged, "mm");
        _rotationOption = Ui.Options(RotationLabels, 0, OnRotationPicked);
        _notesEdit = Ui.Line("", OnNotesCommitted, "Notes for this part");
        _nameEdit = Ui.Line("", OnNameCommitted, "Name of the part");
        _nameRow = Ui.Field("Name", _nameEdit, 190);
        _info = Ui.Label("", true);

        Button turn = Ui.Button("Turn grain 90°", OnTurnGrain,
            "Length is the grain direction. This swaps length and width so the grain runs the other way across the face.");
        Button next = Ui.Button("Use next face", OnNextFace,
            "For square stock, where the program cannot tell which side is the face: picks another side as face, so length, width and thickness shift by one. Press up to three times.");

        _notesRow = Ui.Field("Notes", _notesEdit, 190);

        _inspectorBody = Ui.Column(
            _nameRow,
            Ui.Field("Material type", _typeOption, 190),
            Ui.Field("Material", _materialOption, 190),
            Ui.Field("Material thickness", _thicknessSpin, 190, "How thick the material is as you buy it. It starts at the thickness of the part. Change it when you use something else, for example a 2.5 mm veneer or a thicker board that you plane down. A thickness your materials do not have yet is added to them."),
            Ui.Field("This part is", _kindOption, 190, "Cut from a board: goes on the cut plan and needs a material. Bought ready-made: hinges, legs, handles and the like; left off the cut plan and put on the shopping list by Claude. Ignored: left out of everything, for helper shapes in the model."),
            Ui.Row(turn, next),
            Ui.Field("Glue up from strips", _stripsSpin, 190, "1 means the part is cut in one piece. More strips are glued together side by side for a panel wider than any board."),
            Ui.Field("May lie crosswise", _rotationOption, 190, "On the cut plan a part normally lies with its length along the grain of the board. Allowing it to lie crosswise can save material, but the grain then runs across the part. \"Decide by material\" allows it only for materials without grain, such as MDF."),
            _notesRow,
            _info);

        _inspector = Ui.Panel(Ui.Pad(Ui.Column(_inspectorTitle, _inspectorBody)));

        var column = Ui.Column(
            Ui.Row(
                Ui.Button("Import CAD model…", ImportFlow.Start, "Read a SolidCraft design (.sc) or a 3MF, STL, OBJ, glTF or STEP export into this project"),
                Ui.Button("Assign materials by thickness", OnAssignByThickness,
                    "Gives every board part without a material the one material whose thickness matches (within 0.3 mm)")),
            _inspectorHint,
            listScroll,
            _summary);
        column.CustomMinimumSize = new Vector2(570, 0);
        column.SizeFlagsVertical = SizeFlags.ExpandFill;
        return column;
    }

    private Control BuildRight()
    {
        _viewport = new ModelViewport
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(240, 240),
        };
        _viewport.PartClicked += OnPartClicked;

        _viewHint = new Label
        {
            Text = "Import a CAD model to see it here: a SolidCraft design (.sc), or 3MF, STL, OBJ, glTF or STEP.",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _viewHint.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _viewHint.AddThemeColorOverride("font_color", Ui.Dim);

        var stack = new MarginContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        stack.AddChild(_viewport);
        stack.AddChild(_viewHint);

        _upOption = Ui.Options(new[] { "Z", "Y" }, 0, OnUpAxisPicked);
        _upOption.TooltipText = "Which model axis points up. Most CAD programs use Z.";

        var toolbar = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        toolbar.AddThemeConstantOverride("h_separation", Ui.Gap);
        toolbar.AddThemeConstantOverride("v_separation", Ui.Gap);
        toolbar.AddChild(Ui.Button("Iso", () => _viewport.SetView(ViewPreset.Iso)));
        toolbar.AddChild(Ui.Button("Front", () => _viewport.SetView(ViewPreset.Front)));
        toolbar.AddChild(Ui.Button("Right", () => _viewport.SetView(ViewPreset.Right)));
        toolbar.AddChild(Ui.Button("Top", () => _viewport.SetView(ViewPreset.Top)));
        toolbar.AddChild(Ui.Button("Fit", () => _viewport.FrameAll(), "Show the whole model (double-click in the view does the same)"));
        toolbar.AddChild(Ui.Label("Explode"));
        toolbar.AddChild(Ui.MinSize(Ui.Slider(0, 0, 1, 0.01, v => _viewport.SetExplode((float)v)), 120, 0));
        toolbar.AddChild(Ui.Label("Up axis"));
        toolbar.AddChild(_upOption);
        toolbar.AddChild(Ui.Button("Save picture for the web page", OnSavePicture,
            "Saves the current 3D view as the picture of this project on the web page"));

        var right = Ui.Column(toolbar, stack);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.SizeFlagsVertical = SizeFlags.ExpandFill;
        return right;
    }

    // ---------------------------------------------------------------- material label helpers

    private static string MaterialLabel(MaterialDef m) => (string.IsNullOrWhiteSpace(m.Name) ? m.Id : m.Name).Replace(',', ' ');

    private string MaterialLabelOf(Part p)
    {
        MaterialDef? m = App.FindMaterial(p.MaterialId);
        return m == null ? NoMaterial : MaterialLabel(m);
    }

    private MaterialDef? MaterialOfLabel(string label)
    {
        int i = _materialLabels.IndexOf(label);
        return i <= 0 ? null : _materialList[i - 1];
    }

    private void RefillMaterialLists()
    {
        _materialList = App.Materials.ToList();
        _materialLabels = new List<string> { NoMaterial };
        _materialLabels.AddRange(_materialList.Select(MaterialLabel));

        RefillFamilies();
    }

    /// <summary>The exact-material drop-down lists the materials of the chosen type, one entry per material whatever its thickness.</summary>
    private void RefillFamilies()
    {
        var type = (MaterialType)Math.Max(0, _typeOption.Selected);
        _families = MaterialPicker.Families(App.Materials, type);
        bool was = _refreshing;
        _refreshing = true;
        _materialOption.Clear();
        _materialOption.AddItem(NoMaterial);
        foreach (MaterialFamily family in _families) _materialOption.AddItem(family.Name);
        _refreshing = was;
    }

    private static Color? SizeColor(Part p)
    {
        if (p.IsIrregular) return Ui.Warn;
        return ThicknessMismatch(p) ? Ui.Warn : null;
    }

    private static bool ThicknessMismatch(Part p)
    {
        MaterialDef? m = App.FindMaterial(p.MaterialId);
        return m != null && p.Kind == PartKind.Board && Math.Abs(m.Thickness - p.Thickness) > 0.5f;
    }

    // ---------------------------------------------------------------- App events

    private void OnProjectChanged()
    {
        RefillMaterialLists();

        Project? project = App.Project;
        _refreshing = true;
        _upOption.Selected = project != null && project.UpAxis == UpAxis.Y ? 1 : 0;
        _refreshing = false;
        if (project != null) _viewport.SetUpAxis(project.UpAxis);

        RebuildViewport();
        RebuildTable();
        RefreshAll();
    }

    private void OnPartsChanged()
    {
        RebuildViewport();

        Project? project = App.Project;
        bool same = project != null
            && project.Parts.Count == _rowParts.Count
            && project.Parts.Select((p, i) => ReferenceEquals(p, _rowParts[i])).All(b => b);
        if (!same) RebuildTable();

        RefreshAll();
    }

    private void OnMaterialsChanged()
    {
        RefillMaterialLists();
        RebuildViewport();
        RefreshAll();
    }

    private void OnSelectionChanged()
    {
        _viewport.SetSelection(App.SelectedPartIds);
        RefreshRows();
        RefreshInspector();
    }

    private void RefreshAll()
    {
        _viewport.SetSelection(App.SelectedPartIds);
        RefreshRows();
        RefreshSummary();
        RefreshInspector();
        RefreshViewHint();
    }

    private static List<Part> PartsOfIds(IReadOnlyList<string> ids)
    {
        Project? project = App.Project;
        if (project == null) return new List<Part>();
        var set = new HashSet<string>(ids);
        return project.Parts.Where(p => set.Contains(p.Id)).ToList();
    }

    private void RebuildViewport()
    {
        Project? project = App.Project;
        _viewport.SetParts(project == null
            ? new List<PartVisual>()
            : PartVisuals.Build(project, App.Materials, App.GetMesh));
        _viewport.SetSelection(App.SelectedPartIds);
    }

    private void RebuildTable()
    {
        // The property panel is shared between the rows: take it out before the rows are freed.
        _inspector.GetParent()?.RemoveChild(_inspector);
        Ui.Clear(_list);
        _rowParts.Clear();
        _rowButtons.Clear();
        foreach (Part part in App.Project?.Parts ?? new List<Part>())
        {
            Part captured = part;
            var button = new Button
            {
                Alignment = HorizontalAlignment.Left,
                ToggleMode = true,
                ClipText = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            button.Pressed += () => OnRowPressed(captured);
            _list.AddChild(button);
            _rowParts.Add(part);
            _rowButtons.Add(button);
        }
    }

    /// <summary>Names, marks and pressed state of the rows, and the property panel right under the unfolded row.</summary>
    private void RefreshRows()
    {
        var selected = new HashSet<string>(App.SelectedPartIds);
        if (_primaryId == null || !selected.Contains(_primaryId)) _primaryId = App.SelectedPartIds.FirstOrDefault();

        int openAt = -1;
        for (int i = 0; i < _rowParts.Count; i++)
        {
            Part part = _rowParts[i];
            Button button = _rowButtons[i];
            bool open = part.Id == _primaryId;
            if (open) openAt = i;
            button.Text = (open ? "▾  " : "▸  ") + part.Name;
            button.SetPressedNoSignal(selected.Contains(part.Id));

            bool needsMaterial = part.Kind == PartKind.Board && App.FindMaterial(part.MaterialId) == null;
            if (needsMaterial || SizeColor(part) != null) button.AddThemeColorOverride("font_color", Ui.Warn);
            else button.RemoveThemeColorOverride("font_color");
            button.TooltipText = needsMaterial ? "No material yet" : "";
        }

        Node? parent = _inspector.GetParent();
        if (openAt < 0)
        {
            parent?.RemoveChild(_inspector);
            return;
        }
        if (parent == null) _list.AddChild(_inspector);
        _list.MoveChild(_inspector, _rowButtons[openAt].GetIndex() + 1);
    }

    private void OnRowPressed(Part part)
    {
        var ids = App.SelectedPartIds.ToList();
        bool additive = Input.IsKeyPressed(Key.Ctrl) || Input.IsKeyPressed(Key.Shift);
        if (additive)
        {
            if (!ids.Remove(part.Id))
            {
                ids.Add(part.Id);
                _primaryId = part.Id;
            }
        }
        else if (ids.Count == 1 && ids[0] == part.Id)
        {
            ids.Clear();   // pressing the unfolded row folds it again
        }
        else
        {
            ids = new List<string> { part.Id };
            _primaryId = part.Id;
        }
        App.SetSelection(ids);
        // SetSelection does nothing when the set is unchanged; the pressed state must still be put right.
        RefreshRows();
    }

    private void OnNameCommitted(string text)
    {
        if (_refreshing || string.IsNullOrWhiteSpace(text)) return;
        List<Part> sel = App.SelectedParts();
        if (sel.Count != 1 || sel[0].Name == text.Trim()) return;
        sel[0].Name = text.Trim();
        App.NotifyPartsChanged();
    }

    private void RefreshViewHint()
    {
        Project? project = App.Project;
        _viewHint.Visible = project == null || project.Parts.Count == 0;
        _viewHint.Text = project == null
            ? "Create or open a project with the Project menu, then import a CAD model: a SolidCraft design (.sc), or 3MF, STL, OBJ, glTF or STEP."
            : "Import a CAD model to see it here: a SolidCraft design (.sc), or 3MF, STL, OBJ, glTF or STEP.";
    }

    private void RefreshSummary()
    {
        Project? project = App.Project;
        if (project == null)
        {
            _summary.Text = "No project is open.";
            return;
        }
        int missing = project.Parts.Count(p => p.Kind == PartKind.Board && App.FindMaterial(p.MaterialId) == null);
        string text = $"{project.Parts.Count} parts";
        if (missing > 0) text += $", {missing} board parts still need a material";
        else if (project.Parts.Count > 0) text += ", every board part has a material";
        _summary.Text = text + ".";
        _summary.AddThemeColorOverride("font_color", missing > 0 ? Ui.Warn : Ui.Dim);
    }

    // ---------------------------------------------------------------- selection

    private void OnPartClicked(string? id, bool additive)
    {
        if (id == null)
        {
            if (!additive) App.SetSelection(Array.Empty<string>());
            return;
        }
        if (!additive)
        {
            App.SetSelection(new[] { id });
            return;
        }
        var ids = App.SelectedPartIds.ToList();
        if (!ids.Remove(id)) ids.Add(id);
        App.SetSelection(ids);
    }

    // ---------------------------------------------------------------- inspector

    private void RefreshInspector()
    {
        List<Part> sel = App.SelectedParts();
        _inspectorHint.Visible = sel.Count == 0;
        _inspectorBody.Visible = sel.Count > 0;
        _inspectorTitle.Visible = sel.Count > 1;
        _inspectorTitle.Text = $"{sel.Count} parts selected: changes apply to all of them";
        if (sel.Count == 0) return;

        _refreshing = true;
        try
        {
            // Mixed values show an empty drop-down instead of pretending they are equal.
            // The type follows the first part that has a material; without one it stays where the user left it.
            MaterialDef? first = sel.Select(p => App.FindMaterial(p.MaterialId)).FirstOrDefault(m => m != null);
            if (first != null && _typeOption.Selected != (int)first.Type)
            {
                _typeOption.Selected = (int)first.Type;
                RefillFamilies();
            }
            _materialOption.Selected = CommonIndex(sel, p =>
            {
                MaterialDef? m = App.FindMaterial(p.MaterialId);
                return m == null ? 0 : _families.FindIndex(f => f.Members.Contains(m)) + 1;
            });
            _kindOption.Selected = CommonIndex(sel, p => (int)p.Kind);
            _rotationOption.Selected = CommonIndex(sel, p => p.AllowRotation == null ? 0 : p.AllowRotation.Value ? 1 : 2);
            _stripsSpin.SetValueNoSignal(Math.Clamp(sel[0].GlueUpStrips, 1, 20));
            _thicknessSpin.SetValueNoSignal(Math.Clamp(first != null ? first.Thickness : sel[0].Thickness, 0.1, 300));
            _thicknessSpin.Editable = first != null;

            _nameRow.Visible = sel.Count == 1;
            if (sel.Count == 1 && _nameEdit.Text != sel[0].Name && !_nameEdit.HasFocus()) _nameEdit.Text = sel[0].Name;
            _notesRow.Visible = sel.Count == 1;
            _info.Visible = sel.Count == 1;
            if (sel.Count == 1)
            {
                Part p = sel[0];
                if (_notesEdit.Text != p.Notes) _notesEdit.Text = p.Notes;
                _info.Text = InfoText(p);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static int CommonIndex(List<Part> parts, Func<Part, int> index)
    {
        int first = index(parts[0]);
        return parts.All(p => index(p) == first) ? first : -1;
    }

    private static string InfoText(Part p)
    {
        var lines = new List<string> { "Size: " + Fmt.Dims(p.Length, p.Width, p.Thickness) + " mm (length × width × thickness)" };

        if (p.Volume <= 0f)
        {
            lines.Add("Volume: unknown (the shape is not closed).");
        }
        else
        {
            double cm3 = p.Volume / 1000.0;
            lines.Add(cm3 >= 1000 ? $"Volume: {Fmt.Num(cm3 / 1000.0)} dm³" : $"Volume: {Fmt.Num(cm3)} cm³");
        }

        if (p.IsIrregular)
            lines.Add("Not a plain rectangular board: the cut plan uses its bounding box.");

        MaterialDef? m = App.FindMaterial(p.MaterialId);
        if (ThicknessMismatch(p) && m != null)
            lines.Add($"The part is {Fmt.Mm(p.Thickness)} mm thick but {m.Name} is {Fmt.Mm(m.Thickness)} mm: the thickness does not match the material.");

        return string.Join("\n", lines);
    }

    private void OnMaterialPicked(int index)
    {
        if (_refreshing || index < 0) return;
        MaterialFamily? family = index == 0 ? null : _families[index - 1];
        var added = new List<string>();
        foreach (Part p in App.SelectedParts())
        {
            if (family == null)
            {
                p.MaterialId = null;
                continue;
            }
            // The thickness comes from the part itself.
            MaterialDef material = MaterialPicker.ForThickness(family, p.Thickness, App.Materials, out bool created);
            if (created) added.Add(material.Name);
            p.MaterialId = material.Id;
        }
        if (added.Count > 0)
        {
            App.NotifyMaterialsChanged();
            App.Status($"Added to your materials: {string.Join(", ", added)}. Set buy sizes and prices on the Workshop tab.");
        }
        App.NotifyPartsChanged();
    }

    private void OnMaterialThicknessChanged(double value)
    {
        if (_refreshing) return;
        float thickness = (float)Math.Round(value, 1);
        var added = new List<string>();
        foreach (Part p in App.SelectedParts())
        {
            MaterialDef? current = App.FindMaterial(p.MaterialId);
            if (current == null) continue;
            MaterialFamily? family = MaterialPicker.Families(App.Materials, current.Type).FirstOrDefault(f => f.Members.Contains(current));
            if (family == null) continue;
            // Chosen by hand, so only an entry of exactly this thickness counts.
            MaterialDef material = MaterialPicker.ForThickness(family, thickness, App.Materials, out bool created, 0.05f);
            if (created) added.Add(material.Name);
            p.MaterialId = material.Id;
        }
        if (added.Count > 0)
        {
            App.NotifyMaterialsChanged();
            App.Status($"Added to your materials: {string.Join(", ", added)}. Set buy sizes and prices on the Workshop tab.");
        }
        App.NotifyPartsChanged();
    }

    private void OnTypePicked(int index)
    {
        if (_refreshing || index < 0) return;
        RefillFamilies();
        RefreshInspector();
    }

    private void OnKindPicked(int index)
    {
        if (_refreshing || index < 0 || index >= KindLabels.Length) return;
        foreach (Part p in App.SelectedParts()) p.Kind = (PartKind)index;
        App.NotifyPartsChanged();
    }

    private void OnRotationPicked(int index)
    {
        if (_refreshing || index < 0) return;
        bool? value = index == 0 ? null : index == 1;
        foreach (Part p in App.SelectedParts()) p.AllowRotation = value;
        App.NotifyPartsChanged();
    }

    private void OnStripsChanged(double value)
    {
        if (_refreshing) return;
        int strips = Math.Clamp((int)Math.Round(value), 1, 20);
        foreach (Part p in App.SelectedParts()) p.GlueUpStrips = strips;
        App.NotifyPartsChanged();
    }


    private void OnNotesCommitted(string text)
    {
        if (_refreshing) return;
        List<Part> sel = App.SelectedParts();
        if (sel.Count != 1) return;
        sel[0].Notes = text;
        App.NotifyPartsChanged();
    }

    private void OnTurnGrain()
    {
        List<Part> sel = App.SelectedParts();
        if (sel.Count == 0) return;
        foreach (Part p in sel) p.SwapLengthWidth();
        App.NotifyPartsChanged();
    }

    private void OnNextFace()
    {
        List<Part> sel = App.SelectedParts();
        if (sel.Count == 0) return;
        foreach (Part p in sel) p.CycleAxes();
        App.NotifyPartsChanged();
    }

    // ---------------------------------------------------------------- toolbar and buttons

    private void OnAssignByThickness()
    {
        Project? project = App.Project;
        if (project == null || project.Parts.Count == 0)
        {
            App.Status("There are no parts to assign materials to.");
            return;
        }

        int assigned = 0, remaining = 0;
        foreach (Part p in project.Parts)
        {
            if (p.Kind != PartKind.Board || App.FindMaterial(p.MaterialId) != null) continue;
            List<MaterialDef> fits = App.Materials.Where(m => Math.Abs(m.Thickness - p.Thickness) <= 0.3f).ToList();
            if (fits.Count == 1)
            {
                p.MaterialId = fits[0].Id;
                assigned++;
            }
            else
            {
                remaining++;
            }
        }

        if (assigned > 0) App.NotifyPartsChanged();
        App.Status($"Assigned a material to {assigned} parts by thickness; {remaining} board parts still have none.");
    }

    private void OnUpAxisPicked(int index)
    {
        if (_refreshing) return;
        Project? project = App.Project;
        if (project == null) return;
        project.UpAxis = index == 1 ? UpAxis.Y : UpAxis.Z;
        App.MarkDirty();
        _viewport.SetUpAxis(project.UpAxis);
    }

    private void OnSavePicture()
    {
        string? path;
        try
        {
            path = ProjectOps.SaveRender();
        }
        catch (Exception e)
        {
            App.ReportError("The picture could not be saved", e);
            return;
        }
        App.Status(path == null
            ? "There is nothing to capture yet: import a model and wait until it is shown."
            : $"Picture saved as {path}");
    }
}
