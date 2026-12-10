using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WoodFinish.AI;
using WoodFinish.Core;
using WoodFinish.Model;
using WoodFinish.Website;

namespace WoodFinish.UI;

/// <summary>
/// The Website tab: Claude writes a page about the project in English and German, the user edits it,
/// writes it into the local Hugo site folder and commits and pushes exactly those files.
/// </summary>
public partial class WebsiteTab : MarginContainer
{
    private Label _empty = null!;
    private Control _content = null!;

    private Label _siteStatus = null!;
    private LineEdit _slug = null!;
    private LineEdit _titleEn = null!;
    private LineEdit _titleDe = null!;
    private LineEdit _date = null!;
    private SpinBox _weight = null!;
    private CheckBox _draft = null!;
    private Button _loadExisting = null!;
    private TextEdit _extraNotes = null!;
    private VBoxContainer _renderBox = null!;
    private PhotosPanel _photos = null!;

    private TextEdit _en = null!;
    private TextEdit _de = null!;
    private Button _claudeButton = null!;
    private Button _writeButton = null!;
    private Button _commitButton = null!;
    private Button _openPageButton = null!;
    private Button _folderButton = null!;
    private TextEdit _result = null!;

    private bool _refreshing;

    public WebsiteTab()
    {
    }

    public override void _Ready()
    {
        _empty = Ui.Hint("No project is open. Create or open one with the Project menu (top left).");

        _content = Ui.Expand(new HSplitContainer());
        _content.AddChild(BuildLeft());
        _content.AddChild(BuildRight());

        var root = Ui.Column(_empty, _content);
        AddChild(Ui.Pad(root));

        App.ProjectChanged += OnProjectChanged;
        App.WebChanged += OnChanged;
        App.SettingsChanged += OnChanged;
        App.PhotosChanged += UpdateButtons;
        Refresh(true);
    }

    public override void _ExitTree()
    {
        App.ProjectChanged -= OnProjectChanged;
        App.WebChanged -= OnChanged;
        App.SettingsChanged -= OnChanged;
        App.PhotosChanged -= UpdateButtons;
    }

    private void OnProjectChanged() => Refresh(true);
    private void OnChanged() => Refresh(false);

    // ---- layout -------------------------------------------------------------------------------

    private Control BuildLeft()
    {
        _siteStatus = Ui.Label("", true);

        _slug = Ui.Line("", text =>
        {
            Project? p = App.Project;
            if (p == null) return;
            string clean = string.IsNullOrWhiteSpace(text) ? "" : HugoSite.Slugify(text);
            p.Web.Slug = clean;
            _slug.Text = clean;
            App.NotifyWebChanged();
        });
        _titleEn = Ui.Line("", text =>
        {
            if (App.Project == null) return;
            App.Project.Web.TitleEn = text.Trim();
            App.NotifyWebChanged();
        });
        _titleDe = Ui.Line("", text =>
        {
            if (App.Project == null) return;
            App.Project.Web.TitleDe = text.Trim();
            App.NotifyWebChanged();
        });
        _date = Ui.Line("", text =>
        {
            Project? p = App.Project;
            if (p == null) return;
            string value = text.Trim();
            if (value.Length > 0 && !DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                App.Status("The date must look like 2026-10-26. It was not changed.");
                _date.Text = p.Web.DateIso;
                return;
            }
            p.Web.DateIso = value;
            App.NotifyWebChanged();
        }, "yyyy-MM-dd (empty: today)");
        _weight = Ui.Number(0, 0, 9999, 1, v =>
        {
            if (App.Project == null) return;
            App.Project.Web.Weight = (int)v;
            App.NotifyWebChanged();
        });
        _weight.TooltipText = "Pages are listed from the lowest number to the highest. 0 puts a new page after the last one.";
        _draft = Ui.Check("Draft (not shown on the live site)", false, on =>
        {
            if (_refreshing || App.Project == null) return;
            App.Project.Web.Draft = on;
            App.NotifyWebChanged();
        });

        _loadExisting = Ui.Button("Load the existing page from the site", LoadExisting,
            "Read the texts, title, date, position and draft state of the page that is already in the website folder");

        _extraNotes = Ui.TextArea("", text =>
        {
            if (App.Project == null) return;
            App.Project.Web.ExtraNotes = text;
            App.NotifyWebChanged();
        }, 90);

        _renderBox = Ui.Column();

        _photos = new PhotosPanel { WebsiteControls = true };
        _photos.ShowAll();

        var column = Ui.Column(
            Ui.Heading("Website page"),
            _siteStatus,
            Ui.Field("File name", _slug),
            Ui.Field("Title (English)", _titleEn),
            Ui.Field("Title (German)", _titleDe),
            Ui.Field("Date", _date),
            Ui.Field("Position in list", _weight),
            _draft,
            _loadExisting,
            Ui.Heading("What should the page mention?"),
            Ui.Hint("Anything Claude should bring up: why you built it, problems you ran into, what you would do differently."),
            _extraNotes,
            Ui.Heading("3D picture"),
            _renderBox,
            Ui.Heading("Photos"),
            _photos);

        var scroll = Ui.Scroll(column);
        scroll.CustomMinimumSize = new Vector2(460, 0);
        scroll.SizeFlagsStretchRatio = 0.85f;
        return scroll;
    }

    private Control BuildRight()
    {
        _en = MakeEditor("English", text =>
        {
            if (App.Project != null) App.Project.Web.MarkdownEn = text;
        });
        _de = MakeEditor("Deutsch", text =>
        {
            if (App.Project != null) App.Project.Web.MarkdownDe = text;
        });

        var tabs = Ui.Expand(new TabContainer());
        tabs.AddChild(_en);
        tabs.AddChild(_de);

        _claudeButton = Ui.Button("Write with Claude", WriteWithClaude,
            "Claude writes the page in English and German from the project data, the task notes and the photos");
        _writeButton = Ui.Button("Write into website folder", WriteIntoSite);
        _commitButton = Ui.Button("Commit and push", CommitAndPush);
        _openPageButton = Ui.Button("Open page file", OpenPageFile);
        _folderButton = Ui.Button("Show website folder", () =>
        {
            if (Directory.Exists(App.Settings.WebsiteRepoPath)) OS.ShellOpen(App.Settings.WebsiteRepoPath);
        });

        var buttons = new HFlowContainer();
        buttons.AddThemeConstantOverride("h_separation", Ui.Gap);
        buttons.AddThemeConstantOverride("v_separation", Ui.Gap);
        foreach (Button b in new[] { _claudeButton, _writeButton, _commitButton, _openPageButton, _folderButton })
            buttons.AddChild(b);

        _result = new TextEdit
        {
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            CustomMinimumSize = new Vector2(0, 150),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            PlaceholderText = "Results of writing and of git appear here.",
        };

        var column = Ui.Column(tabs, buttons, _result);
        column.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        column.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        column.SizeFlagsStretchRatio = 1.15f;
        column.CustomMinimumSize = new Vector2(420, 0);
        return column;
    }

    private TextEdit MakeEditor(string name, Action<string> store)
    {
        var edit = new TextEdit
        {
            Name = name,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        edit.TextChanged += () =>
        {
            if (_refreshing) return;
            store(edit.Text);
            App.MarkDirty();
            UpdateButtons();
        };
        return edit;
    }

    // ---- refresh ------------------------------------------------------------------------------

    private static void SetLine(LineEdit edit, string value, bool force)
    {
        if (edit.Text == value) return;
        if (!force && edit.HasFocus()) return;
        edit.Text = value;
    }

    private static void SetText(TextEdit edit, string value, bool force)
    {
        if (edit.Text == value) return;
        if (!force && edit.HasFocus()) return;
        edit.Text = value;
    }

    private void Refresh(bool force)
    {
        Project? project = App.Project;
        _empty.Visible = project == null;
        _content.Visible = project != null;
        if (project == null) return;

        WebPageInfo web = project.Web;
        _refreshing = true;
        try
        {
            SetLine(_slug, web.Slug, force);
            _slug.PlaceholderText = HugoSite.Slugify(project.Name);
            SetLine(_titleEn, web.TitleEn, force);
            SetLine(_titleDe, web.TitleDe, force);
            SetLine(_date, web.DateIso, force);
            if ((int)_weight.Value != web.Weight) _weight.SetValueNoSignal(web.Weight);
            _draft.SetPressedNoSignal(web.Draft);
            SetText(_extraNotes, web.ExtraNotes, force);
            SetText(_en, web.MarkdownEn, force);
            SetText(_de, web.MarkdownDe, force);
        }
        finally
        {
            _refreshing = false;
        }

        RefreshSiteStatus();
        RefreshRender();
        UpdateButtons();

        if (force) _result.Text = "";
        if (_result.Text.Length == 0 && !string.IsNullOrEmpty(web.LastWrittenUtc) && web.LastWrittenFiles.Count > 0)
        {
            _result.Text = $"Last written into the website folder on {Fmt.DateOnly(web.LastWrittenUtc)}:\n"
                + string.Join("\n", web.LastWrittenFiles.Select(f => "  " + f));
        }
    }

    private string Section()
    {
        string s = App.Settings.WebsiteSection;
        return string.IsNullOrWhiteSpace(s) ? "woodworking" : s.Trim();
    }

    /// <summary>The website folder when it is usable, else null; <paramref name="problem"/> says what is wrong.</summary>
    private string? UsableRepo(out string problem)
    {
        string repo = App.Settings.WebsiteRepoPath;
        if (string.IsNullOrWhiteSpace(repo))
        {
            problem = "No website folder is set. Set the website folder on the Settings tab.";
            return null;
        }
        if (!HugoSite.IsHugoRepo(repo, out string reason))
        {
            problem = reason + " Set the website folder on the Settings tab.";
            return null;
        }
        problem = "";
        return repo;
    }

    private void RefreshSiteStatus()
    {
        string? repo = UsableRepo(out string problem);
        if (repo == null)
        {
            _siteStatus.Text = problem;
            _siteStatus.AddThemeColorOverride("font_color", Ui.Warn);
        }
        else
        {
            _siteStatus.Text = $"Website folder: {repo}\nSection: content/{Section()}/";
            _siteStatus.AddThemeColorOverride("font_color", Ui.Good);
        }
    }

    private void RefreshRender()
    {
        Ui.Clear(_renderBox);
        string? render = ProjectOps.RenderPath();
        if (render != null) _renderBox.AddChild(Ui.Thumb(render, 220));
        else _renderBox.AddChild(Ui.Hint("No picture of the 3D view has been taken yet."));
        _renderBox.AddChild(Ui.Button("Take picture of the 3D view", TakeRender,
            "Save what the Model tab currently shows as the 3D picture"));
        _renderBox.AddChild(Ui.Hint("The picture is used as the card image in the website's list unless a photo is marked as card image."));
    }

    private void UpdateButtons()
    {
        Project? project = App.Project;
        if (project == null || _writeButton == null) return;

        string? repo = UsableRepo(out string problem);
        bool hasBody = !string.IsNullOrWhiteSpace(_en.Text) || !string.IsNullOrWhiteSpace(_de.Text);
        bool written = project.Web.LastWrittenFiles.Count > 0;

        _writeButton.Disabled = repo == null || !hasBody;
        _writeButton.TooltipText = repo == null ? problem
            : !hasBody ? "Write or generate the page text first."
            : "Copy the images and write the page files into the website folder. Nothing goes online yet.";

        _commitButton.Disabled = repo == null || !written;
        _commitButton.TooltipText = repo == null ? problem
            : !written ? "Write the page into the website folder first."
            : "Commit exactly the files written for this page and push them to GitHub";

        string? page = repo == null ? null : PageFile(repo, CurrentSlug(), "en");
        bool pageExists = page != null && File.Exists(page);
        _openPageButton.Disabled = !pageExists;
        _openPageButton.TooltipText = pageExists ? "Open the page file in your editor" : "The page file does not exist in the website folder yet.";

        _loadExisting.Disabled = repo == null || !PageExists(repo, CurrentSlug());
        _loadExisting.TooltipText = _loadExisting.Disabled
            ? "There is no page with this file name in the website folder yet."
            : "Read the page from the website folder into the fields and editors";

        bool folder = Directory.Exists(App.Settings.WebsiteRepoPath);
        _folderButton.Disabled = !folder;
        _folderButton.TooltipText = folder ? "" : "No website folder is set.";
    }

    // ---- helpers ------------------------------------------------------------------------------

    private string CurrentSlug()
    {
        Project? p = App.Project;
        if (p == null) return "";
        return string.IsNullOrWhiteSpace(p.Web.Slug) ? HugoSite.Slugify(p.Name) : p.Web.Slug;
    }

    /// <summary>Stores the proposed file name in the project when none is set yet.</summary>
    private string EnsureSlug()
    {
        Project p = App.Project!;
        if (string.IsNullOrWhiteSpace(p.Web.Slug))
        {
            p.Web.Slug = HugoSite.Slugify(p.Name);
            _slug.Text = p.Web.Slug;
            App.NotifyWebChanged();
        }
        return p.Web.Slug;
    }

    private string PageFile(string repo, string slug, string language)
    {
        return Path.Combine(repo, "content", Section(), slug + (language == "de" ? ".de.md" : ".md"));
    }

    private bool PageExists(string repo, string slug)
    {
        return File.Exists(PageFile(repo, slug, "en")) || File.Exists(PageFile(repo, slug, "de"));
    }

    /// <summary>Takes the editors' text into the project, so the data is current before an operation.</summary>
    private void SyncEditors()
    {
        Project? p = App.Project;
        if (p == null) return;
        p.Web.MarkdownEn = _en.Text;
        p.Web.MarkdownDe = _de.Text;
    }

    private void SetEditors(string en, string de)
    {
        _refreshing = true;
        try
        {
            _en.Text = en;
            _de.Text = de;
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// Export file names of all photos, derived once from the photo list so every step agrees:
    /// slug of the file name plus ".jpg", made unique with "-2", "-3" in list order.
    /// </summary>
    private static Dictionary<string, string> PhotoFileNames(Project project)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "render.png" };
        var names = new Dictionary<string, string>();
        foreach (Photo photo in project.Photos)
        {
            string stem = HugoSite.Slugify(Path.GetFileNameWithoutExtension(photo.File));
            string name = stem + ".jpg";
            int n = 2;
            while (!used.Add(name)) name = $"{stem}-{n++}.jpg";
            names[photo.Id] = name;
        }
        return names;
    }

    private void Log(string text)
    {
        _result.Text = text;
        _result.ScrollVertical = 0;
    }

    // ---- actions ------------------------------------------------------------------------------

    private void TakeRender()
    {
        if (App.Project == null) return;
        string? path = ProjectOps.SaveRender();
        if (path == null)
        {
            Dialogs.Info("No picture taken", "The 3D view is not drawn yet. Open the Model tab once so the view is drawn, then try again.");
            return;
        }
        App.Status("Saved the picture of the 3D view.");
    }

    private void LoadExisting()
    {
        Project? p = App.Project;
        string? repo = UsableRepo(out string problem);
        if (p == null) return;
        if (repo == null)
        {
            Dialogs.Info("Website folder", problem);
            return;
        }

        string slug = CurrentSlug();
        if (!PageExists(repo, slug))
        {
            Dialogs.Info("No page found", $"There is no page called \"{slug}\" in content/{Section()}/ yet.");
            return;
        }

        bool hasText = !string.IsNullOrWhiteSpace(_en.Text) || !string.IsNullOrWhiteSpace(_de.Text);
        if (hasText)
        {
            Dialogs.Confirm("Load the existing page",
                "The editors already contain text. Replace it with the page from the website folder?",
                () => DoLoadExisting(repo, slug), "Replace");
        }
        else
        {
            DoLoadExisting(repo, slug);
        }
    }

    private void DoLoadExisting(string repo, string slug)
    {
        Project? p = App.Project;
        if (p == null) return;
        try
        {
            string en = HugoSite.ReadPageBody(repo, Section(), slug, "en") ?? "";
            string de = HugoSite.ReadPageBody(repo, Section(), slug, "de") ?? "";
            p.Web.Slug = slug;
            p.Web.MarkdownEn = en;
            p.Web.MarkdownDe = de;
            SetEditors(en, de);

            SitePageInfo? info = HugoSite.ListPages(repo, Section()).FirstOrDefault(x => x.Slug == slug);
            if (info != null)
            {
                p.Web.TitleEn = info.Title;
                p.Web.Weight = info.Weight;
                p.Web.Draft = info.Draft;
                if (info.Date.Length > 0) p.Web.DateIso = info.Date;
            }
            App.NotifyWebChanged();
            App.Status($"Loaded the page \"{slug}\" from the website folder.");
        }
        catch (Exception e)
        {
            App.ReportError("The page could not be loaded", e);
        }
    }

    private async void WriteWithClaude()
    {
        try
        {
            Project? p = App.Project;
            if (p == null) return;
            SyncEditors();

            bool hasText = !string.IsNullOrWhiteSpace(p.Web.MarkdownEn) || !string.IsNullOrWhiteSpace(p.Web.MarkdownDe);
            if (hasText)
            {
                Dialogs.Confirm("Write with Claude",
                    "The editors already contain text. Claude will revise the current text and keep your wording where it still applies. Continue?",
                    () => RunClaude(), "Write with Claude");
            }
            else
            {
                await RunClaudeAsync();
            }
        }
        catch (Exception e)
        {
            App.ReportError("Claude could not write the page", e);
        }
    }

    private async void RunClaude()
    {
        try
        {
            await RunClaudeAsync();
        }
        catch (Exception e)
        {
            App.ReportError("Claude could not write the page", e);
        }
    }

    private async Task RunClaudeAsync()
    {
        Project? project = App.Project;
        if (project == null) return;
        SyncEditors();
        string slug = EnsureSlug();

        WebPageRequest request = BuildClaudeRequest(project, slug);
        WebPageResult? result = null;
        bool ok = await App.RunBusyAsync("Claude is writing the page…", "Claude could not write the page", async () =>
        {
            result = await ClaudeService.GenerateWebPageAsync(request);
        });
        if (!ok || result == null || App.Project != project) return;

        project.Web.MarkdownEn = result.MarkdownEn;
        project.Web.MarkdownDe = result.MarkdownDe;
        SetEditors(result.MarkdownEn, result.MarkdownDe);
        if (string.IsNullOrWhiteSpace(project.Web.TitleEn)) project.Web.TitleEn = result.TitleEn;
        if (string.IsNullOrWhiteSpace(project.Web.TitleDe)) project.Web.TitleDe = result.TitleDe;
        App.NotifyWebChanged();
        App.SaveIfDirty();
        App.Status($"Claude wrote the page ({result.Usage.InputTokens} tokens in, {result.Usage.OutputTokens} tokens out). Read it through and edit it before writing it into the website folder.");
    }

    private WebPageRequest BuildClaudeRequest(Project project, string slug)
    {
        Dictionary<string, string> names = PhotoFileNames(project);
        var request = new WebPageRequest
        {
            Project = project,
            Materials = App.Materials,
            SendPhotos = App.Settings.SendPhotosToClaude,
            ExistingEn = project.Web.MarkdownEn,
            ExistingDe = project.Web.MarkdownDe,
        };

        foreach (Photo photo in project.Photos.Where(x => x.OnWebsite))
        {
            request.Photos.Add(new WebPhotoInfo
            {
                PhotoId = photo.Id,
                AbsolutePath = ProjectOps.PhotoPath(photo),
                WebPath = HugoSite.WebImagePath(slug, names[photo.Id]),
                Caption = photo.Caption,
                TaskTitle = App.FindTask(photo.TaskId)?.Title ?? "",
            });
        }

        if (ProjectOps.RenderPath() != null) request.RenderWebPath = HugoSite.WebImagePath(slug, "render.png");

        string? repo = UsableRepo(out _);
        if (repo != null)
        {
            string section = Section();
            if (string.IsNullOrWhiteSpace(request.ExistingEn) && string.IsNullOrWhiteSpace(request.ExistingDe) && PageExists(repo, slug))
            {
                request.ExistingEn = HugoSite.ReadPageBody(repo, section, slug, "en") ?? "";
                request.ExistingDe = HugoSite.ReadPageBody(repo, section, slug, "de") ?? "";
            }

            string best = "";
            foreach (SitePageInfo page in HugoSite.ListPages(repo, section).Where(x => x.Slug != slug))
            {
                string body = HugoSite.ReadPageBody(repo, section, page.Slug, "en") ?? "";
                if (body.Length > best.Length) best = body;
            }
            request.StyleExample = best;
        }
        return request;
    }

    private async void WriteIntoSite()
    {
        try
        {
            Project? project = App.Project;
            if (project == null) return;

            string? repo = UsableRepo(out string problem);
            if (repo == null)
            {
                Dialogs.Info("Website folder", problem);
                return;
            }

            SyncEditors();
            WebPageInfo web = project.Web;
            if (string.IsNullOrWhiteSpace(web.MarkdownEn) && string.IsNullOrWhiteSpace(web.MarkdownDe))
            {
                Dialogs.Info("Nothing to write", "Both texts are empty. Write the page with Claude or type it first.");
                return;
            }

            string slug = EnsureSlug();
            string section = Section();

            if (string.IsNullOrWhiteSpace(web.DateIso))
                web.DateIso = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            else if (!DateTime.TryParseExact(web.DateIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                Dialogs.Info("Date", $"The date \"{web.DateIso}\" must look like 2026-10-26.");
                return;
            }

            int weight = web.Weight;
            if (weight == 0)
            {
                SitePageInfo? existing = HugoSite.ListPages(repo, section).FirstOrDefault(x => x.Slug == slug);
                weight = existing != null && existing.Weight != 0 ? existing.Weight : HugoSite.NextWeight(repo, section);
            }
            web.Weight = weight;

            Dictionary<string, string> names = PhotoFileNames(project);
            List<Photo> onSite = project.Photos.Where(x => x.OnWebsite).ToList();
            string? render = ProjectOps.RenderPath();

            string hero = "";
            Photo? heroPhoto = onSite.FirstOrDefault(x => x.Id == web.HeroPhotoId);
            if (heroPhoto != null) hero = HugoSite.WebImagePath(slug, names[heroPhoto.Id]);
            else if (render != null) hero = HugoSite.WebImagePath(slug, "render.png");
            else if (onSite.Count > 0) hero = HugoSite.WebImagePath(slug, names[onSite[0].Id]);

            var request = new PageWriteRequest
            {
                RepoPath = repo,
                Section = section,
                Slug = slug,
                TitleEn = web.TitleEn,
                TitleDe = web.TitleDe,
                DateIso = web.DateIso,
                Weight = weight,
                Draft = web.Draft,
                HeroImageWebPath = hero,
                BodyEn = web.MarkdownEn,
                BodyDe = web.MarkdownDe,
                MaxImageSize = App.Settings.WebImageMaxSize,
                JpegQuality = App.Settings.WebImageJpegQuality,
            };
            foreach (Photo photo in onSite)
                request.Images.Add(new PageImage { SourcePath = ProjectOps.PhotoPath(photo), FileName = names[photo.Id] });
            if (render != null)
                request.Images.Add(new PageImage { SourcePath = render, FileName = "render.png" });

            PageWriteResult? result = null;
            bool ok = await App.RunBusyAsync("Writing the page into the website folder…", "The page could not be written",
                async () => { result = await Task.Run(() => HugoSite.WritePage(request)); });
            if (!ok || result == null || App.Project != project) return;

            web.LastWrittenUtc = Ids.NowUtc();
            web.LastWrittenFiles = result.WrittenFiles.ToList();
            App.NotifyWebChanged();
            App.SaveIfDirty();

            var text = new List<string>
            {
                $"Written into the website folder at {DateTime.Now:HH:mm}:",
            };
            text.AddRange(result.WrittenFiles.Select(f => "  " + f));
            if (result.Warnings.Count > 0)
            {
                text.Add("");
                text.Add("Warnings:");
                text.AddRange(result.Warnings.Select(w => "  " + w));
            }
            text.Add("");
            text.Add("Nothing is online yet. Look at the page, then use \"Commit and push\" to publish it.");
            Log(string.Join("\n", text));
            App.Status("Page written into the website folder. Not online until you commit and push.");
        }
        catch (Exception e)
        {
            App.ReportError("The page could not be written", e);
        }
    }

    private async void CommitAndPush()
    {
        try
        {
            Project? project = App.Project;
            if (project == null) return;

            string? repo = UsableRepo(out string problem);
            if (repo == null)
            {
                Dialogs.Info("Website folder", problem);
                return;
            }

            List<string> files = project.Web.LastWrittenFiles.ToList();
            if (files.Count == 0)
            {
                Dialogs.Info("Nothing to commit", "Write the page into the website folder first.");
                return;
            }

            string slug = CurrentSlug();
            string branch = "";
            bool tracked = false;
            string pagePath = $"content/{Section()}/{slug}.md";
            bool ok = await App.RunBusyAsync("Checking the website repository…", "Git could not be used", async () =>
            {
                branch = await GitRunner.CurrentBranchAsync(repo);
                GitResult ls = await GitRunner.RunAsync(repo, "ls-files", "--error-unmatch", "--", pagePath);
                tracked = ls.Ok;
            });
            if (!ok) return;

            string title = !string.IsNullOrWhiteSpace(project.Web.TitleEn) ? project.Web.TitleEn
                : !string.IsNullOrWhiteSpace(project.Web.TitleDe) ? project.Web.TitleDe : slug;
            string message = (tracked ? "Update" : "Add") + " woodworking page: " + title;
            string branchText = branch.Length > 0 ? branch : "the current branch";

            string question =
                $"These files are committed to branch {branchText} and pushed to GitHub. The live site updates a few minutes later.\n" +
                "Other changes in the website folder are left alone.\n\n" +
                string.Join("\n", files.Select(f => "  " + f)) +
                $"\n\nCommit message: {message}";

            Dialogs.Confirm("Commit and push", question, () => DoCommit(repo, files, message), "Commit and push");
        }
        catch (Exception e)
        {
            App.ReportError("Commit and push failed", e);
        }
    }

    private async void DoCommit(string repo, List<string> files, string message)
    {
        try
        {
            GitResult? commit = null;
            GitResult? push = null;
            await App.RunBusyAsync("Committing and pushing…", "Commit and push failed", async () =>
            {
                commit = await GitRunner.CommitPathsAsync(repo, files, message);
                if (commit.Ok) push = await GitRunner.PushAsync(repo);
            });
            if (commit == null) return;

            var text = new List<string> { "Commit: " + (commit.Text.Length > 0 ? commit.Text : "done") };
            if (push != null) text.Add("Push: " + (push.Text.Length > 0 ? push.Text : "done"));
            Log(string.Join("\n\n", text));

            if (!commit.Ok)
            {
                App.ReportError("The commit failed", commit.Text);
            }
            else if (push != null && !push.Ok)
            {
                App.ReportError("The push failed", "The page was committed but could not be pushed.\n\n" + push.Text);
            }
            else if (push != null)
            {
                App.Status("Pushed. The live site updates in a few minutes.");
            }
        }
        catch (Exception e)
        {
            App.ReportError("Commit and push failed", e);
        }
    }

    private void OpenPageFile()
    {
        string? repo = UsableRepo(out _);
        if (repo == null) return;
        string file = PageFile(repo, CurrentSlug(), "en");
        if (File.Exists(file)) OS.ShellOpen(file);
    }
}
