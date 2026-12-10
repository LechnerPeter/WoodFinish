using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using WoodFinish.AI;
using WoodFinish.Core;
using WoodFinish.Import;
using WoodFinish.Model;
using WoodFinish.Website;

namespace WoodFinish.UI;

/// <summary>
/// "Settings" tab: Claude (key, model, effort, photos), the Hugo website folder, the data folder and FreeCAD.
/// Reads and writes App.Settings and calls App.NotifySettingsChanged() after each change.
/// Works without an open project.
/// </summary>
public partial class SettingsTab : MarginContainer
{
    private static readonly string[] ModelIds =
    {
        "claude-opus-5-5",
        "claude-sonnet-5-5",
        "claude-haiku-5-5",
        "claude-fable-5-2",
    };

    /// <summary>The presets followed by the entry that means "the id typed in the Other field".</summary>
    private static readonly string[] ModelLabels =
    {
        "claude-opus-5-5 (best results)",
        "claude-sonnet-5-5 (cheaper)",
        "claude-haiku-5-5 (cheapest)",
        "claude-fable-5-2 (most capable, most expensive)",
        "Other (type the id below)",
    };

    private const int OtherModelIndex = 4;

    private static readonly string[] EffortLevels = { "low", "medium", "high", "xhigh", "max" };

    private const int DefaultEffortIndex = 1;
    private const int LabelWidth = 170;

    private Label _keyStatus = null!;
    private LineEdit _keyEdit = null!;
    private OptionButton _model = null!;
    private LineEdit _otherModel = null!;
    private OptionButton _effort = null!;
    private CheckBox _sendPhotos = null!;
    private LineEdit _repo = null!;
    private Label _repoStatus = null!;
    private LineEdit _section = null!;
    private SpinBox _maxSize = null!;
    private SpinBox _jpeg = null!;
    private Label _dataNow = null!;
    private LineEdit _freeCad = null!;
    private Label _freeCadStatus = null!;

    public override void _Ready()
    {
        var content = Ui.Column(ClaudeSection(), WebsiteSection(), DataSection(), StepSection());
        AddChild(Ui.Pad(Ui.Scroll(content)));

        App.SettingsChanged += RefreshAll;
        RefreshAll();
    }

    // ---- sections -----------------------------------------------------------------------------

    private static VBoxContainer Section(string title, params Control[] parts)
    {
        var all = new List<Control> { Ui.Heading(title) };
        all.AddRange(parts);
        all.Add(new HSeparator());
        return Ui.Column(all.ToArray());
    }

    private Control ClaudeSection()
    {
        _keyStatus = Ui.Label("", true);
        _keyEdit = new LineEdit
        {
            Secret = true,
            PlaceholderText = "sk-ant-…",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };

        _model = Ui.Options(ModelLabels, 0, OnModelPicked);
        _otherModel = Ui.Line("", OnOtherModelCommitted, "e.g. claude-opus-5-5");
        // Ui.Line commits on focus loss; afterwards the drop-down must show what is really stored.
        _otherModel.FocusExited += RefreshModel;

        _effort = Ui.Options(EffortLevels, DefaultEffortIndex, OnEffortPicked);

        _sendPhotos = Ui.Check("Let Claude look at my photos when writing the web page", true, on =>
        {
            App.Settings.SendPhotosToClaude = on;
            App.NotifySettingsChanged();
        });

        return Section("Claude",
            _keyStatus,
            Ui.Hint("The key is kept in %APPDATA%\\WoodFinish, encrypted for your Windows account. " +
                    "It is never written into a project or into the app's source folder. " +
                    "Instead of a key you can sign in once with `ant auth login`, or set the ANTHROPIC_API_KEY environment variable."),
            Ui.Field("API key", Ui.Row(_keyEdit,
                Ui.Button("Save key", SaveKey),
                Ui.Button("Remove key", RemoveKey))),
            Ui.Row(Ui.Button("Test connection", TestConnection, "Sends one small request to check the key and the model"), Ui.Spacer()),
            Ui.Field("Model", _model, LabelWidth),
            Ui.Field("Other model id", _otherModel, LabelWidth),
            Ui.Hint("The model in the Other field is used instead of the list. Leave the field empty to use the list."),
            Ui.Field("Effort", _effort, LabelWidth),
            Ui.Hint("Higher means more thorough and more expensive."),
            _sendPhotos);
    }

    private Control WebsiteSection()
    {
        _repo = Ui.Line("", OnRepoCommitted, "Folder that contains hugo.toml");
        _repoStatus = Ui.Label("", true);
        _section = Ui.Line("", OnSectionCommitted, "woodworking");
        _maxSize = Ui.Number(App.Settings.WebImageMaxSize, 400, 4000, 50, v =>
        {
            App.Settings.WebImageMaxSize = (int)Math.Round(v);
            App.NotifySettingsChanged();
        }, " px");
        _jpeg = Ui.Number(App.Settings.WebImageJpegQuality, 40, 100, 1, v =>
        {
            App.Settings.WebImageJpegQuality = (int)Math.Round(v);
            App.NotifySettingsChanged();
        });

        return Section("Website",
            Ui.Field("Hugo site folder", Ui.Row(_repo, Ui.Button("Choose…", ChooseRepo)), LabelWidth),
            _repoStatus,
            Ui.Field("Section", _section, LabelWidth),
            Ui.Hint("Project pages go into content/<section>/ of the site."),
            Ui.Field("Longest side of photos", _maxSize, LabelWidth),
            Ui.Field("JPEG quality", _jpeg, LabelWidth));
    }

    private Control DataSection()
    {
        _dataNow = Ui.Label("", true);
        return Section("Data",
            Ui.Hint("Projects, the inventory and the material library are kept in this folder."),
            _dataNow,
            Ui.Row(
                Ui.Button("Choose…", ChooseDataDir),
                Ui.Button("Use default", () => ChangeDataDir("")),
                Ui.Button("Show folder", ShowDataDir),
                Ui.Spacer()));
    }

    private Control StepSection()
    {
        _freeCad = Ui.Line("", OnFreeCadCommitted, "C:\\Program Files\\FreeCAD 1.0\\bin\\FreeCADCmd.exe");
        _freeCadStatus = Ui.Label("", true);
        return Section("STEP import",
            Ui.Field("FreeCADCmd.exe", Ui.Row(_freeCad, Ui.Button("Choose…", ChooseFreeCad)), LabelWidth),
            _freeCadStatus);
    }

    // ---- refresh ------------------------------------------------------------------------------

    /// <summary>
    /// Shows the stored settings. Text fields that have the keyboard focus are left alone,
    /// so nothing the user is typing is overwritten. Setters used here do not raise change events.
    /// </summary>
    private void RefreshAll()
    {
        AppSettings s = App.Settings;

        _keyStatus.Text = KeyStatus();
        RefreshModel();
        int effort = Array.IndexOf(EffortLevels, s.ClaudeEffort);
        _effort.Selected = effort >= 0 ? effort : DefaultEffortIndex;
        _sendPhotos.SetPressedNoSignal(s.SendPhotosToClaude);

        SetLine(_repo, s.WebsiteRepoPath);
        ShowRepoStatus(s.WebsiteRepoPath);
        SetLine(_section, s.WebsiteSection);
        SetSpin(_maxSize, s.WebImageMaxSize);
        SetSpin(_jpeg, s.WebImageJpegQuality);

        _dataNow.Text = "Folder in use: " + AppPaths.DataDir +
                        (string.IsNullOrWhiteSpace(s.DataDir) ? " (default)" : "");

        SetLine(_freeCad, s.FreeCadPath);
        string? found = ModelImporter.FindFreeCad(s.FreeCadPath);
        if (found != null)
        {
            _freeCadStatus.Text = "Found: " + found;
            _freeCadStatus.AddThemeColorOverride("font_color", Ui.Good);
        }
        else
        {
            _freeCadStatus.Text = "FreeCAD was not found. It is only needed for STEP files (free, freecad.org).";
            _freeCadStatus.AddThemeColorOverride("font_color", Ui.Warn);
        }
    }

    /// <summary>Selects the drop-down entry of the stored model, or "Other" with the stored id in the field.</summary>
    private void RefreshModel()
    {
        string current = string.IsNullOrWhiteSpace(App.Settings.ClaudeModel) ? ModelIds[0] : App.Settings.ClaudeModel.Trim();
        int preset = Array.IndexOf(ModelIds, current);
        if (preset >= 0)
        {
            _model.Selected = preset;
            SetLine(_otherModel, "");
        }
        else
        {
            _model.Selected = OtherModelIndex;
            SetLine(_otherModel, current);
        }
    }

    private void ShowRepoStatus(string path)
    {
        string trimmed = (path ?? "").Trim();
        if (trimmed.Length == 0)
        {
            _repoStatus.Text = "No website folder chosen yet.";
            _repoStatus.AddThemeColorOverride("font_color", Ui.Warn);
            return;
        }

        bool ok = HugoSite.IsHugoRepo(trimmed, out string reason);
        _repoStatus.Text = ok ? "Looks like a Hugo site." : reason;
        _repoStatus.AddThemeColorOverride("font_color", ok ? Ui.Good : Ui.Warn);
    }

    /// <summary>Sets a text field from the settings unless the user is typing in it.</summary>
    private static void SetLine(LineEdit edit, string text)
    {
        if (edit.HasFocus() || edit.Text == text) return;
        edit.Text = text ?? "";
    }

    /// <summary>Sets a number field from the settings unless the user is typing in it.</summary>
    private static void SetSpin(SpinBox spin, double value)
    {
        if (spin.GetLineEdit().HasFocus()) return;
        spin.SetValueNoSignal(value);
    }

    private static string KeyStatus()
    {
        // The decrypted key is only compared with null here; it is never stored or shown.
        if (SettingsStore.GetApiKey(App.Settings) != null) return "An API key is stored (encrypted for your Windows account).";
        if (SettingsStore.EnvironmentApiKey != null) return "No key stored. Using the ANTHROPIC_API_KEY environment variable.";
        return "No API key yet.";
    }

    // ---- Claude handlers ----------------------------------------------------------------------

    private void SaveKey()
    {
        string key = _keyEdit.Text.Trim();
        if (key.Length == 0)
        {
            App.Status("Type or paste the key first, then press Save key.");
            return;
        }

        try
        {
            SettingsStore.SetApiKey(App.Settings, key);
        }
        catch (Exception e)
        {
            App.ReportError("The key could not be stored", e);
            return;
        }

        _keyEdit.Text = "";
        App.NotifySettingsChanged();
        App.Status("API key saved.");
    }

    private void RemoveKey()
    {
        Dialogs.Confirm("Remove key",
            "Remove the stored API key? Claude will then use the ANTHROPIC_API_KEY environment variable, if it is set.",
            () =>
            {
                SettingsStore.SetApiKey(App.Settings, null);
                App.NotifySettingsChanged();
                App.Status("Stored API key removed.");
            },
            "Remove");
    }

    private async void TestConnection()
    {
        try
        {
            string? reply = null;
            bool ok = await App.RunBusyAsync("Asking Claude…", "Claude could not be reached", async () =>
            {
                reply = await ClaudeService.TestAsync();
            });
            if (ok && reply != null) Dialogs.Info("Claude", reply);
        }
        catch (Exception e)
        {
            App.ReportError("Claude", e);
        }
    }

    private void OnModelPicked(int index)
    {
        if (index >= 0 && index < OtherModelIndex)
        {
            App.Settings.ClaudeModel = ModelIds[index];
            SetLine(_otherModel, "");
            App.NotifySettingsChanged();
        }
        else
        {
            // "Other": the id is typed in the field below and stored when the field loses focus.
            _otherModel.GrabFocus();
        }
    }

    private void OnOtherModelCommitted(string text)
    {
        string id = text.Trim();
        if (id.Length > 0)
        {
            App.Settings.ClaudeModel = id;
        }
        else
        {
            // Empty field: fall back to the entry selected in the list, or the first preset.
            int selected = _model.Selected;
            App.Settings.ClaudeModel = ModelIds[selected >= 0 && selected < OtherModelIndex ? selected : 0];
        }
        App.NotifySettingsChanged();
    }

    private void OnEffortPicked(int index)
    {
        if (index < 0 || index >= EffortLevels.Length) return;
        App.Settings.ClaudeEffort = EffortLevels[index];
        App.NotifySettingsChanged();
    }

    // ---- website handlers ---------------------------------------------------------------------

    private void OnRepoCommitted(string text)
    {
        App.Settings.WebsiteRepoPath = text.Trim();
        App.NotifySettingsChanged();
    }

    private void ChooseRepo()
    {
        Dialogs.PickFolder("Folder of the Hugo website", dir =>
        {
            App.Settings.WebsiteRepoPath = dir;
            App.NotifySettingsChanged();
        }, App.Settings.WebsiteRepoPath);
    }

    private void OnSectionCommitted(string text)
    {
        string section = text.Trim();
        if (section.Length == 0)
        {
            // An empty section would put pages in the wrong place: keep the stored value.
            RefreshAll();
            return;
        }
        App.Settings.WebsiteSection = section;
        App.NotifySettingsChanged();
    }

    // ---- data folder --------------------------------------------------------------------------

    private void ChooseDataDir()
    {
        Dialogs.PickFolder("Folder for projects, tools and materials", ChangeDataDir, AppPaths.DataDir);
    }

    private void ShowDataDir()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        OS.ShellOpen(AppPaths.DataDir);
    }

    /// <summary>Switches the data folder ("" means the default) and reloads the library from it.</summary>
    private static void ChangeDataDir(string dir)
    {
        string target = dir.Trim();
        if (string.Equals(App.Settings.DataDir, target, StringComparison.OrdinalIgnoreCase)) return;

        string previous = App.Settings.DataDir;
        App.Settings.DataDir = target;
        try
        {
            App.LoadLibrary();
        }
        catch (Exception e)
        {
            App.Settings.DataDir = previous;
            App.ReportError("That folder cannot be used", e);
            return;
        }

        App.NotifySettingsChanged();
        App.Status($"Tools and materials are now read from {AppPaths.DataDir}.");
    }

    // ---- STEP handlers ------------------------------------------------------------------------

    private void OnFreeCadCommitted(string text)
    {
        App.Settings.FreeCadPath = text.Trim();
        App.NotifySettingsChanged();
    }

    private void ChooseFreeCad()
    {
        Dialogs.OpenFile("Find FreeCADCmd.exe", new[] { "*.exe ; Programs" }, path =>
        {
            App.Settings.FreeCadPath = path;
            App.NotifySettingsChanged();
        });
    }
}
