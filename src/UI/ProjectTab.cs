using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WoodFinish.Core;
using WoodFinish.Model;

namespace WoodFinish.UI;

/// <summary>First tab: what the project is, the notes Claude plans with, and where the project stands.</summary>
public partial class ProjectTab : MarginContainer
{
    private Label _empty;
    private Control _content;
    private LineEdit _name;
    private TextEdit _goals;
    private TextEdit _notes;
    private Label _stats;
    private SpinBox _quantity;
    private Button _parentButton;
    private VBoxContainer _subList;
    private Label _combined;
    private Button _copyCombined;
    private CombinedPlan _combinedPlan;

    public override void _Ready()
    {
        _empty = Ui.Hint("No project is open. Create or open one with the Project menu (top left).");

        _name = Ui.Line("", text =>
        {
            if (App.Project == null || string.IsNullOrWhiteSpace(text)) return;
            App.Project.Name = text.Trim();
            App.NotifyProjectInfoChanged();
        });
        _goals = Ui.TextArea("", text =>
        {
            if (App.Project == null) return;
            App.Project.Goals = text;
            App.NotifyProjectInfoChanged();
        }, 120);
        _notes = Ui.TextArea("", text =>
        {
            if (App.Project == null) return;
            App.Project.Notes = text;
            App.NotifyProjectInfoChanged();
        }, 120);
        _stats = Ui.Label("", true);
        _quantity = Ui.Number(1, 1, 9999, 1, value =>
        {
            if (App.Project == null) return;
            App.Project.Quantity = Math.Max(1, (int)Math.Round(value));
            App.NotifyProjectInfoChanged();
        });
        _parentButton = Ui.Button("", () =>
        {
            string parent = SubProjects.ParentDir(App.ProjectDir);
            if (parent != null) OpenDir(parent);
        }, "This project is part of a larger one. Go back to it.");
        _subList = new VBoxContainer();
        _combined = Ui.Label("", true);
        _copyCombined = Ui.Button("Copy combined shopping list", () =>
        {
            if (_combinedPlan == null) return;
            DisplayServer.ClipboardSet(SubProjects.ShoppingText(_combinedPlan));
            App.Status("The combined shopping list is on the clipboard.");
        }, "Everything still to buy for this project and all projects inside it, equal entries added up");

        _content = Ui.Column(
            _parentButton,
            Ui.Field("Project name", _name),
            Ui.Field("How many to build", _quantity, 130, "For example 15 when you make 15 of the same piece. The cut plan lays out the parts this many times, and Claude plans the work and the shopping for this many. Plan the boards again after changing it."),
            Ui.Heading("What are you building, and why?", "Claude uses this when planning, and it becomes the introduction of the web page."),
            _goals,
            Ui.Heading("Notes for planning", "Joinery you want to use, the finish, constraints, anything that should be done a certain way."),
            _notes,
            Ui.Heading("Where the project stands"),
            _stats,
            Ui.Heading("Sub-projects", "Split a big job into parts, for example a kitchen into one project per cabinet. Each has its own model, cut plan, tasks and web page. What they need together is added up below."),
            _subList,
            Ui.Row(Ui.Button("Add sub-project…", AddSubProject), Ui.Spacer()),
            Ui.Heading("Everything together"),
            _combined,
            Ui.Row(_copyCombined, Ui.Spacer()),
            Ui.Row(
                Ui.Button("Import CAD model…", ImportFlow.Start, "Read a SolidCraft design (.sc) or a 3MF, STL, OBJ, glTF or STEP export into this project"),
                Ui.Button("Show project folder", () => OS.ShellOpen(App.ProjectDir)),
                Ui.Spacer()));

        AddChild(Ui.Pad(Ui.Column(_empty, Ui.Scroll(_content))));

        App.ProjectChanged += Refresh;
        App.PartsChanged += RefreshStats;
        App.CutPlanChanged += RefreshStats;
        App.PlanChanged += RefreshStats;
        App.PhotosChanged += RefreshStats;
        App.MaterialsChanged += RefreshStats;
        App.WebChanged += RefreshStats;
        Refresh();
    }

    private void Refresh()
    {
        Project? project = App.Project;
        _empty.Visible = project == null;
        _content.Visible = project != null;
        if (project == null) return;

        _name.Text = project.Name;
        _quantity.SetValueNoSignal(Math.Max(1, project.Quantity));
        _goals.Text = project.Goals;
        _notes.Text = project.Notes;
        RefreshStats();
    }

    private void RefreshStats()
    {
        Project? project = App.Project;
        if (project == null) return;

        int boards = project.Parts.Count(p => p.Kind == PartKind.Board);
        int unassigned = project.Parts.Count(p => p.Kind == PartKind.Board && App.FindMaterial(p.MaterialId) == null);
        int done = project.Tasks.Count(t => t.Done);

        string model = project.Parts.Count == 0
            ? "1. Model: nothing imported yet."
            : $"1. Model: {project.Parts.Count} parts ({boards} to cut from boards), from {project.SourceFile}.";
        string materials = project.Parts.Count == 0
            ? "2. Materials: import a model first."
            : unassigned == 0
                ? "2. Materials: every board part has a material."
                : $"2. Materials: {unassigned} of {boards} board parts still need a material.";
        string cut = project.CutPlan == null
            ? "3. Cut plan: not planned yet."
            : $"3. Cut plan: {project.CutPlan.Boards.Count} boards" +
              (project.CutPlan.UnplacedPartIds.Count > 0 ? $", {project.CutPlan.UnplacedPartIds.Count} parts not placed." : ".");
        string plan = project.Tasks.Count == 0
            ? "4. Tasks: no task list yet."
            : $"4. Tasks: {done} of {project.Tasks.Count} done, {project.Shopping.Count(s => !s.Bought)} things left to buy.";
        string photos = $"5. Photos: {project.Photos.Count}.";
        string web = string.IsNullOrEmpty(project.Web.LastWrittenUtc)
            ? "6. Website: page not written yet."
            : $"6. Website: page \"{project.Web.Slug}\" written on {Fmt.DateOnly(project.Web.LastWrittenUtc)}.";

        _stats.Text = string.Join("\n", model, materials, cut, plan, photos, web);
        RefreshSubProjects();
    }

    private void OpenDir(string dir)
    {
        try { App.OpenProject(dir); }
        catch (Exception e) { App.ReportError("Could not open the project", e); }
    }

    private void AddSubProject()
    {
        if (!App.HasProject) return;
        Dialogs.Prompt("New sub-project", "Name of the sub-project", "", name =>
        {
            try
            {
                App.SaveIfDirty();
                SubProjects.Create(App.ProjectDir, name);
                RefreshSubProjects();
            }
            catch (Exception e) { App.ReportError("Could not create the sub-project", e); }
        });
    }

    private void RefreshSubProjects()
    {
        Project project = App.Project;
        if (project == null) return;

        string parent = SubProjects.ParentDir(App.ProjectDir);
        _parentButton.Visible = parent != null;
        if (parent != null) _parentButton.Text = "◂  Back to " + System.IO.Path.GetFileName(parent);

        Ui.Clear(_subList);
        List<SubProjectEntry> subs = SubProjects.List(App.ProjectDir);
        if (subs.Count == 0) _subList.AddChild(Ui.Hint("None yet."));
        foreach (SubProjectEntry sub in subs)
        {
            SubProjectEntry captured = sub;
            string text = sub.Name + (sub.Quantity > 1 ? $"  ×{sub.Quantity}" : "") + $"   ({sub.PartCount} parts)";
            Button open = Ui.Button(text, () => OpenDir(captured.Dir), "Open this sub-project");
            open.Alignment = HorizontalAlignment.Left;
            _subList.AddChild(open);
        }

        CombinedPlan c = SubProjects.Combine(App.ProjectDir, project, App.ProjectDir);
        _combinedPlan = c;
        var lines = new List<string>();
        if (c.Projects.Count > 1) lines.Add("Covers: " + string.Join(", ", c.Projects) + ".");
        string cost = c.CostToBuy > 0 ? Fmt.Eur(c.CostToBuy) + (c.HasUnknownPrices ? " plus entries without a price" : "") : "no prices yet";
        lines.Add(c.ToBuy.Count == 0
            ? "Shopping: nothing left to buy."
            : $"Shopping: {c.ToBuy.Count} different things still to buy, {cost}." + (c.CostBought > 0 ? $" Already bought: {Fmt.Eur(c.CostBought)}." : ""));
        lines.Add(c.ToolsNeeded == 0
            ? "Tools: no tools list yet."
            : c.ToolsMissing.Count == 0
                ? $"Tools: all {c.ToolsNeeded} are in your workshop."
                : $"Tools: {c.ToolsMissing.Count} of {c.ToolsNeeded} missing: {string.Join(", ", c.ToolsMissing)}.");
        lines.Add(c.TasksTotal == 0
            ? "Work: no tasks yet."
            : $"Work: {c.TasksDone} of {c.TasksTotal} steps done, about {Fmt.Duration(c.MinutesLeft)} left.");
        if (c.BoardsToBuy > 0) lines.Add($"Boards to buy according to the cut plans: {c.BoardsToBuy}.");
        foreach (CombinedItem item in c.ToBuy.Take(40))
            lines.Add($"  {Fmt.Num(item.Quantity)} {item.Unit}  {item.Name}" + (item.Spec.Length > 0 ? $" ({item.Spec})" : "")
                + (c.Projects.Count > 1 ? "   · " + string.Join(", ", item.From) : ""));
        if (c.ToBuy.Count > 40) lines.Add($"  … and {c.ToBuy.Count - 40} more (use the copy button for the full list).");
        _combined.Text = string.Join("\n", lines);
        _copyCombined.Disabled = c.ToBuy.Count == 0;
    }
}
