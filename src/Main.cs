using System;
using System.IO;
using System.Linq;
using Godot;
using WoodFinish.Core;
using WoodFinish.UI;

namespace WoodFinish;

/// <summary>
/// Root of the app (scenes/Main.tscn): loads the state, builds the window (project menu, tabs,
/// status bar), shows errors, autosaves and saves on quit. Each tab builds itself.
/// </summary>
public partial class Main : Control
{
	private const int MenuNew = 0;
	private const int MenuOpen = 1;
	private const int MenuOpenFolder = 2;
	private const int MenuSave = 3;
	private const int MenuImport = 4;
	private const int MenuShowFolder = 5;
	private const int MenuQuit = 6;

	private Label _projectLabel;
	private Label _statusLabel;
	private Label _busyLabel;
	private TabContainer _tabs;

	public override void _Ready()
	{
		Theme = AppTheme.Build();
		Dialogs.Init(this);

		// Dialogs cannot pop up while the scene is still being built, so errors are shown one frame later.
		App.ErrorReported += (title, message) =>
			Callable.From(() => Dialogs.Error(title, message)).CallDeferred();

		App.Init();
		BuildUi();

		App.StatusChanged += text => _statusLabel.Text = text;
		App.BusyChanged += OnBusyChanged;
		App.ProjectChanged += UpdateTitle;
		App.ProjectInfoChanged += UpdateTitle;

		// Closing the window goes through _Notification so unsaved work is written first.
		GetTree().AutoAcceptQuit = false;

		var autosave = new Godot.Timer { WaitTime = 20, Autostart = true };
		autosave.Timeout += App.SaveIfDirty;
		AddChild(autosave);

		if (DevTour.Requested(out string tourFile, out string tourOut))
		{
			// Developer run: see DevTour. Starts after the first frame so every tab is ready.
			Callable.From(() => DevTour.Run(this, _tabs, tourFile, tourOut)).CallDeferred();
		}
		else
		{
			OpenLastProject();
		}
		UpdateTitle();
	}

	private void BuildUi()
	{
		var background = new Panel();
		background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(background);

		var margin = new MarginContainer();
		margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		foreach (string side in new[] { "margin_left", "margin_top", "margin_right", "margin_bottom" })
			margin.AddThemeConstantOverride(side, 6);
		AddChild(margin);

		var root = new VBoxContainer();
		root.AddThemeConstantOverride("separation", 6);
		margin.AddChild(root);

		// Top bar: project menu and the name of the open project.
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 12);
		root.AddChild(bar);

		var menu = new MenuButton { Text = "Project", Flat = false };
		PopupMenu popup = menu.GetPopup();
		popup.AddItem("New project…", MenuNew);
		popup.AddItem("Open project…", MenuOpen);
		popup.AddItem("Open project from folder…", MenuOpenFolder);
		popup.AddItem("Save    Ctrl+S", MenuSave);
		popup.AddSeparator();
		popup.AddItem("Import CAD model…", MenuImport);
		popup.AddItem("Show project folder", MenuShowFolder);
		popup.AddSeparator();
		popup.AddItem("Quit", MenuQuit);
		popup.IdPressed += OnMenu;
		bar.AddChild(menu);

		_projectLabel = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		bar.AddChild(_projectLabel);

		_busyLabel = new Label { Visible = false };
		_busyLabel.AddThemeColorOverride("font_color", Ui.Warn);
		bar.AddChild(_busyLabel);

		// Tabs follow the workflow from left to right.
		_tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		root.AddChild(_tabs);
		AddTab(new ProjectTab(), "Project");
		AddTab(new ModelTab(), "Model");
		AddTab(new CutPlanTab(), "Cut plan");
		AddTab(new PlanTab(), "Tasks and lists");
		AddTab(new WebsiteTab(), "Website");
		AddTab(new InventoryTab(), "Workshop");
		AddTab(new SettingsTab(), "Settings");

		_statusLabel = new Label { Text = "Ready.", ClipText = true };
		_statusLabel.AddThemeColorOverride("font_color", Ui.Dim);
		root.AddChild(_statusLabel);
	}

	private void AddTab(Control tab, string title)
	{
		_tabs.AddChild(tab);
		_tabs.SetTabTitle(_tabs.GetTabCount() - 1, title);
	}

	private void OnMenu(long id)
	{
		switch ((int)id)
		{
			case MenuNew:
				Dialogs.Prompt("New project", "Name of the project", "", name => Try("Could not create the project", () => App.NewProject(name)));
				break;

			case MenuOpen:
				ChooseProject();
				break;

			case MenuOpenFolder:
				Dialogs.PickFolder("Folder of a WoodFinish project", dir => Try("Could not open the project", () => App.OpenProject(dir)), AppPaths.ProjectsDir);
				break;

			case MenuSave:
				SaveNow();
				break;

			case MenuImport:
				ImportFlow.Start();
				break;

			case MenuShowFolder:
				if (App.HasProject) OS.ShellOpen(App.ProjectDir);
				else App.Status("No project is open.");
				break;

			case MenuQuit:
				Quit();
				break;
		}
	}

	private void ChooseProject()
	{
		var entries = App.ListProjects();
		if (entries.Count == 0)
		{
			Dialogs.Info("No projects yet", $"There are no projects in\n{AppPaths.ProjectsDir}\n\nCreate one with Project > New project.");
			return;
		}

		var lines = entries
			.Select(e => $"{e.Name}    ({e.PartCount} parts, changed {Fmt.DateOnly(e.ModifiedUtc)})")
			.ToList();
		Dialogs.Choose("Open project", $"Projects in {AppPaths.ProjectsDir}", lines,
			index => Try("Could not open the project", () => App.OpenProject(entries[index].Dir)));
	}

	private void OpenLastProject()
	{
		string dir = App.Settings.LastProjectDir;
		if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, AppPaths.ProjectFileName)))
		{
			App.Status("Create or open a project with the Project menu.");
			return;
		}
		try
		{
			App.OpenProject(dir);
		}
		catch (Exception e)
		{
			App.Status($"The last project could not be opened: {App.Describe(e)}");
		}
	}

	private void SaveNow()
	{
		if (!App.HasProject)
		{
			App.Status("No project is open.");
			return;
		}
		Try("Could not save the project", () =>
		{
			App.SaveProject();
			App.Status("Saved.");
		});
	}

	private static void Try(string errorTitle, Action action)
	{
		try { action(); }
		catch (Exception e) { App.ReportError(errorTitle, e); }
	}

	private void UpdateTitle()
	{
		string name = App.Project?.Name ?? "";
		_projectLabel.Text = App.HasProject ? name : "No project open";
		GetWindow().Title = App.HasProject ? $"{name} - WoodFinish" : "WoodFinish";
	}

	private void OnBusyChanged(bool busy, string label)
	{
		_busyLabel.Visible = busy;
		_busyLabel.Text = busy ? label : "";
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (@event is InputEventKey { Pressed: true, Echo: false } key && key.CtrlPressed && key.Keycode == Key.S)
		{
			SaveNow();
			GetViewport().SetInputAsHandled();
		}
	}

	public override void _Notification(int what)
	{
		if (what == NotificationWMCloseRequest) Quit();
	}

	private void Quit()
	{
		App.SaveIfDirty();
		GetTree().Quit();
	}
}
