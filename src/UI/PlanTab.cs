using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Godot;
using WoodFinish.AI;
using WoodFinish.Core;
using WoodFinish.CutPlanning;
using WoodFinish.Model;

namespace WoodFinish.UI;

/// <summary>
/// Tasks and lists: Claude plans the build, the user works through the steps, keeps the shopping
/// list and the tools list, and writes the build diary (notes and photos per step).
/// </summary>
public partial class PlanTab : MarginContainer
{
    private static readonly string[] Categories = { "Wood", "Hardware", "Glue", "Finish", "Abrasives", "Tool", "Other" };

    private Godot.Label _noProjectHint = null!;
    private VBoxContainer _content = null!;
    private LineEdit _extraEdit = null!;
    private Godot.Label _summaryLabel = null!;

    private DataGrid<WorkTask> _taskGrid = null!;
    private Godot.Label _taskSummary = null!;
    private DataGrid<ShoppingItem> _shopGrid = null!;
    private Godot.Label _shopTotals = null!;
    private DataGrid<ToolNeed> _toolGrid = null!;
    private Godot.Label _toolSummary = null!;

    // Task details.
    private VBoxContainer _detailBox = null!;
    private Godot.Label _detailHint = null!;
    private LineEdit _titleEdit = null!;
    private TextEdit _descEdit = null!;
    private LineEdit _toolsEdit = null!;
    private Godot.Label _partsLabel = null!;
    private Button _selectPartsButton = null!;
    private TextEdit _notesEdit = null!;
    private LineEdit _dateEdit = null!;
    private PhotosPanel _photos = null!;

    private WorkTask? _shownTask;
    private bool _photosInitialized;

    public PlanTab()
    {
    }

    public override void _Ready()
    {
        Name = "Tasks and lists";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("margin_left", Ui.Gap);
        AddThemeConstantOverride("margin_top", Ui.Gap);
        AddThemeConstantOverride("margin_right", Ui.Gap);
        AddThemeConstantOverride("margin_bottom", Ui.Gap);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.Expand(root);
        AddChild(root);

        _noProjectHint = Ui.Hint("Create or open a project with the Project menu.");
        root.AddChild(_noProjectHint);

        _content = new VBoxContainer();
        _content.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.Expand(_content);
        root.AddChild(_content);

        // Top: planning controls and Claude's summary.
        _extraEdit = new LineEdit
        {
            PlaceholderText = "Anything special to consider?",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        Button planButton = Ui.Button("Plan with Claude", StartPlanning,
            "Claude writes the steps, the shopping list and the tools list for this piece and your workshop.");
        _content.AddChild(Ui.Row(planButton, _extraEdit));

        _summaryLabel = Ui.Label("", true);
        _content.AddChild(_summaryLabel);

        var tabs = new TabContainer();
        Ui.Expand(tabs);
        _content.AddChild(tabs);
        tabs.AddChild(BuildTasksPage());
        tabs.AddChild(BuildShoppingPage());
        tabs.AddChild(BuildToolsPage());

        App.ProjectChanged += RefreshAll;
        App.PlanChanged += RefreshAll;
        App.PartsChanged += RefreshAll;
        App.PhotosChanged += RefreshAll;

        RefreshAll();
    }

    // ---- tasks page ---------------------------------------------------------------------------

    private Control BuildTasksPage()
    {
        var split = new HSplitContainer { Name = "Tasks" };
        Ui.Expand(split);

        _taskGrid = new DataGrid<WorkTask>(new[]
        {
            new GridColumn<WorkTask>
            {
                Title = "Done", Kind = GridCol.Check, Width = 50,
                Check = t => t.Done,
                SetCheck = (t, on) =>
                {
                    t.Done = on;
                    t.DoneDate = on ? Ids.Today() : null;
                },
            },
            new GridColumn<WorkTask>
            {
                Title = "Title", Kind = GridCol.Text, Width = 200, Expand = true,
                Text = t => t.Title, SetText = (t, v) => t.Title = v,
            },
            new GridColumn<WorkTask>
            {
                Title = "Phase", Kind = GridCol.Text, Width = 110,
                Text = t => t.Phase, SetText = (t, v) => t.Phase = v,
            },
            new GridColumn<WorkTask>
            {
                Title = "Min", Kind = GridCol.Number, Width = 60, Min = 0, Max = 100000,
                Number = t => t.EstimatedMinutes,
                SetNumber = (t, v) => t.EstimatedMinutes = (int)Math.Round(v),
                Format = v => ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture),
                Tooltip = "Estimated minutes",
            },
        });
        _taskGrid.EmptyText = "No steps yet. Let Claude plan the build, or add steps yourself.";
        _taskGrid.RowEdited += _ => Changed();
        _taskGrid.SelectionChanged += UpdateDetails;

        _taskSummary = Ui.Label("");
        var left = new VBoxContainer();
        left.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.Expand(left);
        left.CustomMinimumSize = new Vector2(560, 0);
        left.AddChild(_taskGrid.Root);
        left.AddChild(Ui.Row(
            Ui.Button("Add", AddTask),
            Ui.Button("Remove", RemoveTask),
            Ui.Button("Up", () => MoveTask(-1), "Move the step earlier"),
            Ui.Button("Down", () => MoveTask(1), "Move the step later")));
        left.AddChild(_taskSummary);
        split.AddChild(left);

        // Details of the selected task.
        _detailHint = Ui.Hint("Select a step to see its details, write down how it went and attach photos.");

        _titleEdit = Ui.Line("", v => EditTask(t => t.Title = v));
        _descEdit = Ui.TextArea("", v => EditTask(t => t.Description = v), 110);
        _toolsEdit = Ui.Line("", v => EditTask(t => t.Tools = SplitList(v)), "Tool names, separated by commas");
        _partsLabel = Ui.Label("", true);
        _selectPartsButton = Ui.Button("Select these parts", () =>
        {
            if (_shownTask != null) App.SetSelection(_shownTask.PartIds);
        }, "Select the parts of this step in the model and the parts list");
        _notesEdit = Ui.TextArea("", v => EditTask(t => t.Notes = v), 130);
        _dateEdit = Ui.Line("", CommitDoneDate, "yyyy-MM-dd");
        _photos = new PhotosPanel();

        _detailBox = new VBoxContainer();
        _detailBox.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.ExpandH(_detailBox);
        _detailBox.AddChild(Ui.Field("Title", _titleEdit, 100));
        _detailBox.AddChild(Ui.Label("Description"));
        _detailBox.AddChild(_descEdit);
        _detailBox.AddChild(Ui.Field("Tools", _toolsEdit, 100));
        _detailBox.AddChild(Ui.Label("Parts"));
        _detailBox.AddChild(_partsLabel);
        _detailBox.AddChild(_selectPartsButton);
        _detailBox.AddChild(Ui.Label("How it went"));
        _detailBox.AddChild(Ui.Hint("Your notes go into the web page about this build."));
        _detailBox.AddChild(_notesEdit);
        _detailBox.AddChild(Ui.Field("Done on", _dateEdit, 100));
        _detailBox.AddChild(Ui.Label("Photos of this step"));
        _detailBox.AddChild(_photos);

        var right = new VBoxContainer();
        right.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.Expand(right);
        right.CustomMinimumSize = new Vector2(380, 0);
        right.AddChild(_detailHint);
        right.AddChild(_detailBox);
        split.AddChild(Ui.Scroll(right));
        return split;
    }

    private void AddTask()
    {
        Project? p = App.Project;
        if (p == null) return;
        var task = new WorkTask { Id = Ids.New("t"), Title = "New step", Source = PlanSource.Manual };
        WorkTask? sel = _taskGrid.Selected;
        int at = sel == null ? -1 : p.Tasks.IndexOf(sel);
        if (at >= 0) p.Tasks.Insert(at + 1, task);
        else p.Tasks.Add(task);
        Changed();
        _taskGrid.Select(new[] { task });
        UpdateDetails();
    }

    private void RemoveTask()
    {
        Project? p = App.Project;
        WorkTask? task = _taskGrid.Selected;
        if (p == null || task == null) return;

        int photoCount = p.Photos.Count(ph => ph.TaskId == task.Id);
        bool hasNotes = !string.IsNullOrWhiteSpace(task.Notes);
        void Remove()
        {
            bool photosMoved = false;
            foreach (Photo photo in p.Photos.Where(x => x.TaskId == task.Id).ToList())
            {
                photo.TaskId = null;
                photosMoved = true;
            }
            p.Tasks.Remove(task);
            Changed();
            if (photosMoved) App.NotifyPhotosChanged();
        }

        if (photoCount == 0 && !hasNotes)
        {
            Remove();
            return;
        }
        string what = hasNotes && photoCount > 0 ? "notes and photos"
            : hasNotes ? "notes" : "photos";
        string extra = photoCount > 0 ? "\n\nThe photos are kept and move to the general photos of the project." : "";
        Dialogs.Confirm("Remove this step?",
            $"\"{task.Title}\" has {what}. The step and its notes will be deleted.{extra}", Remove, "Remove");
    }

    private void MoveTask(int direction)
    {
        Project? p = App.Project;
        WorkTask? task = _taskGrid.Selected;
        if (p == null || task == null) return;
        int i = p.Tasks.IndexOf(task);
        int j = i + direction;
        if (i < 0 || j < 0 || j >= p.Tasks.Count) return;
        (p.Tasks[i], p.Tasks[j]) = (p.Tasks[j], p.Tasks[i]);
        Changed();
        _taskGrid.Select(new[] { task });
    }

    /// <summary>Applies an edit from a detail field to the shown task.</summary>
    private void EditTask(Action<WorkTask> edit)
    {
        if (_shownTask == null) return;
        edit(_shownTask);
        Changed();
    }

    private void CommitDoneDate(string text)
    {
        WorkTask? task = _shownTask;
        if (task == null) return;
        text = text.Trim();
        if (text.Length == 0)
        {
            task.Done = false;
            task.DoneDate = null;
        }
        else if (DateTime.TryParseExact(text, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
        {
            task.Done = true;
            task.DoneDate = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        else
        {
            App.Status("Please write the date as year-month-day, for example 2026-12-10.");
        }
        Changed();
        // Show the normalised value even when nothing else changed.
        _dateEdit.Text = task.DoneDate ?? "";
    }

    private static List<string> SplitList(string text) =>
        text.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    private void UpdateDetails()
    {
        WorkTask? task = _taskGrid.Selected;
        bool changedTask = !ReferenceEquals(task, _shownTask);
        _shownTask = task;

        _detailBox.Visible = task != null;
        _detailHint.Visible = task == null;

        if (task == null)
        {
            if (changedTask || !_photosInitialized) _photos.ShowTask(null);
            _photosInitialized = true;
            return;
        }

        // Do not overwrite a field the user is typing in.
        if (changedTask || !_titleEdit.HasFocus()) _titleEdit.Text = task.Title;
        if (changedTask || !_descEdit.HasFocus()) _descEdit.Text = task.Description;
        if (changedTask || !_toolsEdit.HasFocus()) _toolsEdit.Text = string.Join(", ", task.Tools);
        if (changedTask || !_notesEdit.HasFocus()) _notesEdit.Text = task.Notes;
        if (changedTask || !_dateEdit.HasFocus()) _dateEdit.Text = task.DoneDate ?? "";

        List<string> names = task.PartIds.Select(App.PartName).ToList();
        _partsLabel.Text = names.Count == 0 ? "The whole piece (no particular parts)." : string.Join(", ", names);
        _selectPartsButton.Disabled = names.Count == 0;

        if (changedTask || !_photosInitialized) _photos.ShowTask(task.Id);
        _photosInitialized = true;
    }

    private void UpdateTaskSummary(Project p)
    {
        int done = p.Tasks.Count(t => t.Done);
        int minutes = p.Tasks.Where(t => !t.Done).Sum(t => t.EstimatedMinutes);
        string left = minutes > 0 ? $", about {Fmt.Duration(minutes)} left" : "";
        _taskSummary.Text = p.Tasks.Count == 0 ? "" : $"{done} of {p.Tasks.Count} done{left}";
    }

    // ---- shopping page ------------------------------------------------------------------------

    private Control BuildShoppingPage()
    {
        var page = new VBoxContainer { Name = "Shopping list" };
        page.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.Expand(page);

        _shopGrid = new DataGrid<ShoppingItem>(new[]
        {
            new GridColumn<ShoppingItem>
            {
                Title = "Bought", Kind = GridCol.Check, Width = 60,
                Check = s => s.Bought, SetCheck = (s, v) => s.Bought = v,
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Name", Kind = GridCol.Text, Width = 200, Expand = true,
                Text = s => s.Name, SetText = (s, v) => s.Name = v,
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Category", Kind = GridCol.Choice, Width = 100,
                Text = s => s.Category, SetText = (s, v) => s.Category = v,
                Choices = _ => Categories,
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Qty", Kind = GridCol.Number, Width = 60, Min = 0, Max = 100000,
                Number = s => s.Quantity, SetNumber = (s, v) => s.Quantity = v,
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Unit", Kind = GridCol.Text, Width = 60,
                Text = s => s.Unit, SetText = (s, v) => s.Unit = v,
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Spec", Kind = GridCol.Text, Width = 200,
                Text = s => s.Spec, SetText = (s, v) => s.Spec = v,
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Unit price", Kind = GridCol.Number, Width = 90, Min = 0, Max = 1_000_000,
                Number = s => s.UnitPrice, SetNumber = (s, v) => s.UnitPrice = v,
                Format = Fmt.Eur, Tooltip = "Price per unit in EUR. Leave at 0 when unknown.",
            },
            new GridColumn<ShoppingItem>
            {
                Title = "Total", Kind = GridCol.ReadOnly, Width = 90,
                Text = s => Fmt.Eur(s.Total),
            },
            new GridColumn<ShoppingItem>
            {
                Title = "From", Kind = GridCol.ReadOnly, Width = 80,
                Text = s => SourceName(s.Source),
            },
        }, true);
        _shopGrid.EmptyText = "Nothing to buy yet.";
        _shopGrid.RowEdited += _ => Changed();

        _shopTotals = Ui.Label("");
        page.AddChild(_shopGrid.Root);
        page.AddChild(Ui.Row(
            Ui.Button("Add", AddShoppingItem),
            Ui.Button("Remove", RemoveShoppingItems),
            Ui.Button("Update boards from cut plan", UpdateBoardsClicked,
                "Replace the board entries with the boards the cut plan says you still have to buy."),
            Ui.Button("Copy as text", CopyShoppingText, "Copy what is not yet bought to the clipboard.")));
        page.AddChild(_shopTotals);
        return page;
    }

    private static string SourceName(string source) => source switch
    {
        PlanSource.CutPlan => "cut plan",
        PlanSource.Ai => "Claude",
        _ => "me",
    };

    private void AddShoppingItem()
    {
        Project? p = App.Project;
        if (p == null) return;
        var item = new ShoppingItem { Id = Ids.New("s"), Name = "New item", Source = PlanSource.Manual };
        p.Shopping.Add(item);
        Changed();
        _shopGrid.Select(new[] { item });
    }

    private void RemoveShoppingItems()
    {
        Project? p = App.Project;
        if (p == null) return;
        List<ShoppingItem> rows = _shopGrid.SelectedRows;
        if (rows.Count == 0) return;
        foreach (ShoppingItem s in rows) p.Shopping.Remove(s);
        Changed();
    }

    private void UpdateBoardsClicked()
    {
        Project? p = App.Project;
        if (p == null) return;
        if (p.CutPlan == null)
        {
            Dialogs.Info("No cut plan yet", "Plan the parts on boards in the Cut plan tab first. Then the boards you have to buy appear here.");
            return;
        }
        int count = RefreshBoardEntries(p);
        Changed();
        App.Status(count == 0
            ? "The cut plan needs no boards from the shop."
            : $"Board entries updated from the cut plan: {count}.");
    }

    /// <summary>
    /// Replaces the shopping entries that come from the cut plan with the current boards to buy.
    /// Entries with the same name and spec keep their Bought mark. Returns the number of new entries.
    /// </summary>
    private static int RefreshBoardEntries(Project p)
    {
        if (p.CutPlan == null) return 0;
        List<ShoppingItem> fresh = CutPlanStats.BoardsToBuy(p.CutPlan, App.Materials);
        List<ShoppingItem> old = p.Shopping.Where(s => s.Source == PlanSource.CutPlan).ToList();
        foreach (ShoppingItem item in fresh)
        {
            if (string.IsNullOrEmpty(item.Id)) item.Id = Ids.New("s");
            item.Source = PlanSource.CutPlan;
            ShoppingItem? same = old.FirstOrDefault(o => o.Bought
                && string.Equals(o.Name, item.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(o.Spec, item.Spec, StringComparison.OrdinalIgnoreCase));
            if (same != null) item.Bought = true;
        }
        p.Shopping.RemoveAll(s => s.Source == PlanSource.CutPlan);
        p.Shopping.AddRange(fresh);
        return fresh.Count;
    }

    private void CopyShoppingText()
    {
        Project? p = App.Project;
        if (p == null) return;
        List<ShoppingItem> open = p.Shopping.Where(s => !s.Bought).ToList();
        if (open.Count == 0)
        {
            App.Status("There is nothing left to buy.");
            return;
        }

        var sb = new StringBuilder();
        var cats = Categories.Concat(open.Select(s => s.Category).Where(c => !Categories.Contains(c)).Distinct());
        foreach (string cat in cats)
        {
            List<ShoppingItem> group = open.Where(s => s.Category == cat).ToList();
            if (group.Count == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(cat).Append('\n');
            foreach (ShoppingItem s in group)
            {
                sb.Append("- ").Append(Fmt.Num(s.Quantity));
                if (s.Unit.Length > 0) sb.Append(' ').Append(s.Unit);
                sb.Append(' ').Append(s.Name);
                if (s.Spec.Length > 0) sb.Append(", ").Append(s.Spec);
                sb.Append('\n');
            }
        }
        DisplayServer.ClipboardSet(sb.ToString());
        App.Status($"Copied {open.Count} entries to the clipboard.");
    }

    private void UpdateShopTotals(Project p)
    {
        double toBuy = p.Shopping.Where(s => !s.Bought).Sum(s => s.Total);
        double bought = p.Shopping.Where(s => s.Bought).Sum(s => s.Total);
        int unknown = p.Shopping.Count(s => !s.Bought && !(s.UnitPrice > 0));
        string text = $"Still to buy: {Fmt.Eur(toBuy)}    Already bought: {Fmt.Eur(bought)}";
        if (unknown > 0) text += $"    ({unknown} without a price, not counted)";
        _shopTotals.Text = p.Shopping.Count == 0 ? "" : text;
    }

    // ---- tools page ---------------------------------------------------------------------------

    private Control BuildToolsPage()
    {
        var page = new VBoxContainer { Name = "Tools" };
        page.AddThemeConstantOverride("separation", Ui.Gap);
        Ui.Expand(page);

        _toolGrid = new DataGrid<ToolNeed>(new[]
        {
            new GridColumn<ToolNeed>
            {
                Title = "I have it", Kind = GridCol.Check, Width = 70,
                Check = t => t.Owned, SetCheck = (t, v) => t.Owned = v,
            },
            new GridColumn<ToolNeed>
            {
                Title = "Name", Kind = GridCol.Text, Width = 180,
                Text = t => t.Name, SetText = (t, v) => t.Name = v,
            },
            new GridColumn<ToolNeed>
            {
                Title = "Used for", Kind = GridCol.Text, Width = 200, Expand = true,
                Text = t => t.Purpose, SetText = (t, v) => t.Purpose = v,
            },
            new GridColumn<ToolNeed>
            {
                Title = "Essential", Kind = GridCol.Check, Width = 70,
                Check = t => t.Essential, SetCheck = (t, v) => t.Essential = v,
            },
            new GridColumn<ToolNeed>
            {
                Title = "Instead", Kind = GridCol.Text, Width = 200,
                Text = t => t.Alternative, SetText = (t, v) => t.Alternative = v,
                Tooltip = "What to use when you do not have the tool",
            },
        }, true);
        _toolGrid.EmptyText = "No tools listed yet.";
        _toolGrid.RowEdited += _ => Changed();

        _toolSummary = Ui.Label("");
        page.AddChild(_toolGrid.Root);
        page.AddChild(Ui.Row(
            Ui.Button("Add", AddToolNeed),
            Ui.Button("Remove", RemoveToolNeeds),
            Ui.Button("Put missing tools on the shopping list", MissingToolsToShopping,
                "Essential tools you do not have are added to the shopping list."),
            Ui.Button("Add to my workshop", AddToWorkshop,
                "Mark the selected tools as owned and add them to your tool inventory.")));
        page.AddChild(_toolSummary);
        return page;
    }

    private void AddToolNeed()
    {
        Project? p = App.Project;
        if (p == null) return;
        var tool = new ToolNeed { Id = Ids.New("tn"), Name = "New tool", Source = PlanSource.Manual };
        p.Tools.Add(tool);
        Changed();
        _toolGrid.Select(new[] { tool });
    }

    private void RemoveToolNeeds()
    {
        Project? p = App.Project;
        if (p == null) return;
        List<ToolNeed> rows = _toolGrid.SelectedRows;
        if (rows.Count == 0) return;
        foreach (ToolNeed t in rows) p.Tools.Remove(t);
        Changed();
    }

    private void MissingToolsToShopping()
    {
        Project? p = App.Project;
        if (p == null) return;
        int added = 0;
        foreach (ToolNeed t in p.Tools.Where(t => t.Essential && !t.Owned))
        {
            bool listed = p.Shopping.Any(s => string.Equals(s.Name, t.Name, StringComparison.OrdinalIgnoreCase));
            if (listed) continue;
            p.Shopping.Add(new ShoppingItem
            {
                Id = Ids.New("s"),
                Name = t.Name,
                Category = "Tool",
                Quantity = 1,
                Unit = "pcs",
                Notes = t.Purpose,
                Source = PlanSource.Manual,
            });
            added++;
        }
        if (added == 0)
        {
            App.Status("No missing essential tools to add: they are all owned or already on the shopping list.");
            return;
        }
        Changed();
        App.Status($"Put {added} missing tools on the shopping list.");
    }

    private void AddToWorkshop()
    {
        Project? p = App.Project;
        if (p == null) return;
        List<ToolNeed> rows = _toolGrid.SelectedRows;
        if (rows.Count == 0)
        {
            App.Status("Select the tools you want to add to your workshop first.");
            return;
        }

        int created = 0;
        foreach (ToolNeed need in rows)
        {
            if (string.IsNullOrWhiteSpace(need.Name)) continue;
            ToolItem? item = App.Inventory.Tools.FirstOrDefault(
                t => string.Equals(t.Name, need.Name, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                item = new ToolItem { Id = Ids.New("tool"), Name = need.Name.Trim(), Notes = need.Purpose };
                App.Inventory.Tools.Add(item);
                created++;
            }
            need.Owned = true;
            need.InventoryToolId = item.Id;
        }
        App.NotifyInventoryChanged();
        App.NotifyPlanChanged();
        App.Status(created == 0
            ? "Those tools are already in your workshop; marked as owned."
            : $"Added {created} tools to your workshop.");
    }

    private void UpdateToolSummary(Project p)
    {
        int missing = p.Tools.Count(t => !t.Owned);
        int essentialMissing = p.Tools.Count(t => !t.Owned && t.Essential);
        if (p.Tools.Count == 0)
        {
            _toolSummary.Text = "";
            return;
        }
        _toolSummary.Text = $"{missing} of {p.Tools.Count} tools are missing"
            + (missing > 0 ? $" ({essentialMissing} essential)" : "");
    }

    // ---- planning with Claude -----------------------------------------------------------------

    private void StartPlanning()
    {
        Project? p = App.Project;
        if (p == null) return;
        if (!p.Parts.Any(x => x.Kind != PartKind.Ignored))
        {
            Dialogs.Info("No parts yet", "Claude plans from the parts of the model. Import a model first, then ask for a plan.");
            return;
        }

        bool hasAi = p.Tasks.Any(t => t.Source == PlanSource.Ai)
            || p.Shopping.Any(s => s.Source == PlanSource.Ai)
            || p.Tools.Any(t => t.Source == PlanSource.Ai);
        if (!hasAi)
        {
            RunPlanning();
            return;
        }
        Dialogs.Confirm("Plan again?",
            "Claude's earlier plan will be replaced.\n\nWhat you added yourself is kept, and so are steps that are done or have notes or photos, and shopping entries you marked as bought.",
            RunPlanning, "Plan again");
    }

    private async void RunPlanning()
    {
        try
        {
            Project? project = App.Project;
            if (project == null) return;
            string extra = _extraEdit.Text.Trim();

            PlanResult? result = null;
            bool ok = await App.RunBusyAsync("Claude is planning the build…", "Claude could not plan the build",
                async () => { result = await ClaudeService.GeneratePlanAsync(project, App.Materials, App.Inventory, extra); });
            if (!ok || result == null) return;
            if (!ReferenceEquals(App.Project, project)) return;

            ApplyPlan(project, result);
        }
        catch (Exception e)
        {
            App.ReportError("Claude could not plan the build", e);
        }
    }

    private static void ApplyPlan(Project project, PlanResult result)
    {
        var photoTasks = new HashSet<string>(project.Photos.Where(ph => ph.TaskId != null).Select(ph => ph.TaskId!));

        // Drop Claude's earlier entries unless the user has worked with them.
        project.Tasks.RemoveAll(t => t.Source == PlanSource.Ai && !t.Done
            && string.IsNullOrWhiteSpace(t.Notes) && !photoTasks.Contains(t.Id));
        project.Shopping.RemoveAll(s => s.Source == PlanSource.Ai && !s.Bought);
        project.Tools.RemoveAll(t => t.Source == PlanSource.Ai);

        foreach (WorkTask t in result.Tasks)
        {
            if (string.IsNullOrEmpty(t.Id)) t.Id = Ids.New("t");
            t.Source = PlanSource.Ai;
            t.Tools ??= new List<string>();
            t.PartIds ??= new List<string>();
            project.Tasks.Add(t);
        }

        int shopAdded = 0;
        foreach (ShoppingItem s in result.Shopping)
        {
            // A kept, already bought entry of the same name stands for this one.
            bool boughtAlready = project.Shopping.Any(o => o.Bought
                && string.Equals(o.Name, s.Name, StringComparison.OrdinalIgnoreCase));
            if (boughtAlready) continue;
            if (string.IsNullOrEmpty(s.Id)) s.Id = Ids.New("s");
            s.Source = PlanSource.Ai;
            project.Shopping.Add(s);
            shopAdded++;
        }

        foreach (ToolNeed t in result.Tools)
        {
            if (string.IsNullOrEmpty(t.Id)) t.Id = Ids.New("tn");
            t.Source = PlanSource.Ai;
            project.Tools.Add(t);
        }

        project.PlanSummary = result.Summary ?? "";
        int boards = RefreshBoardEntries(project);

        App.NotifyPlanChanged();
        App.SaveIfDirty();

        string boardText = boards > 0 ? $", {boards} board entries from the cut plan" : "";
        App.Status($"Claude planned {result.Tasks.Count} steps, {shopAdded} shopping entries and {result.Tools.Count} tools{boardText}. "
            + $"Tokens used: {result.Usage.InputTokens} in, {result.Usage.OutputTokens} out.");
    }

    // ---- refresh ------------------------------------------------------------------------------

    /// <summary>Tells the app that the plan changed; the event comes back to <see cref="RefreshAll"/>.</summary>
    private static void Changed() => App.NotifyPlanChanged();

    /// <summary>Shows the rows in place when they are the same objects, so an edit in progress is not disturbed.</summary>
    private static void Sync<T>(DataGrid<T> grid, List<T> list) where T : class
    {
        bool same = grid.Rows.Count == list.Count;
        for (int i = 0; same && i < list.Count; i++) same = ReferenceEquals(grid.Rows[i], list[i]);
        if (same) grid.Refresh();
        else grid.SetRows(list);
    }

    private void RefreshAll()
    {
        Project? p = App.Project;
        _noProjectHint.Visible = p == null;
        _content.Visible = p != null;
        if (p == null)
        {
            _taskGrid.SetRows(new List<WorkTask>());
            _shopGrid.SetRows(new List<ShoppingItem>());
            _toolGrid.SetRows(new List<ToolNeed>());
            UpdateDetails();
            return;
        }

        bool hasSummary = !string.IsNullOrWhiteSpace(p.PlanSummary);
        _summaryLabel.Visible = hasSummary;
        _summaryLabel.Text = p.PlanSummary;

        Sync(_taskGrid, p.Tasks);
        Sync(_shopGrid, p.Shopping);
        Sync(_toolGrid, p.Tools);

        UpdateTaskSummary(p);
        UpdateShopTotals(p);
        UpdateToolSummary(p);
        UpdateDetails();
    }
}
