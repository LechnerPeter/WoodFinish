using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WoodFinish.Core;
using WoodFinish.Model;

namespace WoodFinish.UI;

/// <summary>
/// A strip of photo thumbnails of the open project with an "Add photos…" button. Each photo shows
/// its thumbnail, an editable caption and a remove button; clicking the thumbnail opens the image
/// in the system viewer. Refreshes itself when photos change.
/// Photos are added with ProjectOps.AddPhoto and removed with ProjectOps.RemovePhoto.
/// </summary>
public partial class PhotosPanel : VBoxContainer
{
    private const int ThumbSize = 160;

    /// <summary>
    /// Also show, per photo, an "On website" check box and a "Card image" choice
    /// (Project.Web.HeroPhotoId). Set before the panel enters the tree. Used on the Website tab.
    /// </summary>
    public bool WebsiteControls { get; set; }

    private bool _showTask;
    private string? _taskId;
    private bool _modeSet;
    private bool _built;

    private Label _count = null!;
    private Button _add = null!;
    private Label _hint = null!;
    private HFlowContainer _cards = null!;
    private readonly Dictionary<string, CheckBox> _heroBoxes = new();

    /// <summary>Shows every photo of the project. Photos added here are general photos (no task).</summary>
    public void ShowAll()
    {
        _showTask = false;
        _taskId = null;
        _modeSet = true;
        if (_built) Rebuild();
    }

    /// <summary>
    /// Shows only the photos of one task; photos added here belong to that task.
    /// Null shows nothing and disables adding (no task selected).
    /// </summary>
    public void ShowTask(string? taskId)
    {
        _showTask = true;
        _taskId = taskId;
        _modeSet = true;
        if (_built) Rebuild();
    }

    public override void _EnterTree()
    {
        App.PhotosChanged += OnPhotosChanged;
        App.ProjectChanged += OnPhotosChanged;
        App.WebChanged += OnWebChanged;
    }

    public override void _ExitTree()
    {
        App.PhotosChanged -= OnPhotosChanged;
        App.ProjectChanged -= OnPhotosChanged;
        App.WebChanged -= OnWebChanged;
    }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", Ui.Gap);

        _count = Ui.Label("");
        _add = Ui.Button("Add photos…", AddPhotos, "Copy photos into the project");
        AddChild(Ui.Row(_count, Ui.Spacer(), _add));

        _hint = Ui.Hint("");
        AddChild(_hint);

        _cards = new HFlowContainer();
        _cards.AddThemeConstantOverride("h_separation", Ui.Gap);
        _cards.AddThemeConstantOverride("v_separation", Ui.Gap);
        var scroll = Ui.Scroll(_cards);
        scroll.CustomMinimumSize = new Vector2(0, ThumbSize + 130);
        AddChild(scroll);

        _built = true;
        if (!_modeSet) ShowAll();
        Rebuild();
    }

    private void OnPhotosChanged()
    {
        if (_built) Rebuild();
    }

    /// <summary>Only the card-image marks change: update them in place so captions being edited stay untouched.</summary>
    private void OnWebChanged()
    {
        if (!_built || !WebsiteControls) return;
        string? hero = App.Project?.Web.HeroPhotoId;
        foreach (var pair in _heroBoxes)
        {
            if (GodotObject.IsInstanceValid(pair.Value)) pair.Value.SetPressedNoSignal(pair.Key == hero);
        }
    }

    private List<Photo> VisiblePhotos()
    {
        Project? project = App.Project;
        if (project == null) return new List<Photo>();
        if (!_showTask) return project.Photos.ToList();
        if (_taskId == null) return new List<Photo>();
        return project.Photos.Where(p => p.TaskId == _taskId).ToList();
    }

    private void Rebuild()
    {
        Ui.Clear(_cards);
        _heroBoxes.Clear();

        Project? project = App.Project;
        if (project == null)
        {
            _count.Text = "";
            _add.Disabled = true;
            _hint.Text = "No project is open.";
            _hint.Visible = true;
            return;
        }

        if (_showTask && _taskId == null)
        {
            _count.Text = "";
            _add.Disabled = true;
            _hint.Text = "Select a task to see and add its photos.";
            _hint.Visible = true;
            return;
        }

        _add.Disabled = false;
        List<Photo> photos = VisiblePhotos();
        _count.Text = photos.Count == 1 ? "1 photo" : $"{photos.Count} photos";
        _hint.Visible = photos.Count == 0;
        _hint.Text = "No photos yet. Use \"Add photos…\" to attach pictures of the work.";

        foreach (Photo photo in photos) _cards.AddChild(BuildCard(photo));
    }

    private Control BuildCard(Photo photo)
    {
        string path = ProjectOps.PhotoPath(photo);

        TextureRect thumb = Ui.Thumb(path, ThumbSize);
        thumb.MouseFilter = MouseFilterEnum.Stop;
        thumb.MouseDefaultCursorShape = CursorShape.PointingHand;
        thumb.TooltipText = "Open the photo";
        thumb.GuiInput += e =>
        {
            if (e is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
                OS.ShellOpen(path);
        };

        LineEdit caption = Ui.Line(photo.Caption, text =>
        {
            photo.Caption = text;
            App.MarkDirty();
        }, "Caption");

        var column = Ui.Column(thumb, caption);
        column.CustomMinimumSize = new Vector2(ThumbSize, 0);

        if (!_showTask && !string.IsNullOrEmpty(photo.TaskId))
        {
            string title = App.FindTask(photo.TaskId)?.Title ?? "";
            if (title.Length > 0)
            {
                Label task = Ui.Hint("Task: " + title);
                task.CustomMinimumSize = new Vector2(ThumbSize, 0);
                column.AddChild(task);
            }
        }

        if (WebsiteControls)
        {
            column.AddChild(Ui.Check("On website", photo.OnWebsite, on =>
            {
                photo.OnWebsite = on;
                App.NotifyWebChanged();
            }));

            CheckBox hero = Ui.Check("Card image", App.Project?.Web.HeroPhotoId == photo.Id, on =>
            {
                Project? project = App.Project;
                if (project == null) return;
                if (on) project.Web.HeroPhotoId = photo.Id;
                else if (project.Web.HeroPhotoId == photo.Id) project.Web.HeroPhotoId = null;
                App.NotifyWebChanged();
            });
            hero.TooltipText = "Use this photo as the picture on the card in the website's list";
            _heroBoxes[photo.Id] = hero;
            column.AddChild(hero);
        }

        column.AddChild(Ui.Button("Remove", () => ConfirmRemove(photo), "Delete this photo from the project"));
        return Ui.Panel(Ui.Pad(column, 6));
    }

    private void ConfirmRemove(Photo photo)
    {
        Dialogs.Confirm("Remove photo",
            "Remove this photo from the project? Its copy in the project folder is deleted.",
            () => ProjectOps.RemovePhoto(photo), "Remove");
    }

    private void AddPhotos()
    {
        if (App.Project == null) return;
        string? taskId = _showTask ? _taskId : null;
        Dialogs.OpenFiles("Add photos", ImageUtil.PhotoFilters, paths =>
        {
            var failed = new List<string>();
            foreach (string file in paths)
            {
                try
                {
                    ProjectOps.AddPhoto(file, taskId);
                }
                catch (Exception e)
                {
                    failed.Add($"{System.IO.Path.GetFileName(file)}: {App.Describe(e)}");
                }
            }
            if (failed.Count > 0)
                App.ReportError("Some photos could not be added", string.Join("\n", failed));
        });
    }
}
