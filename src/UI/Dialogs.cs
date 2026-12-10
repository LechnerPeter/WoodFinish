using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace WoodFinish.UI;

/// <summary>
/// Modal dialogs. Each call creates the dialog, shows it centred and frees it when it closes.
/// Main thread only. Callbacks run on the main thread.
/// </summary>
public static class Dialogs
{
    private static Node? _host;

    /// <summary>Called once by Main: dialogs are added as children of this node.</summary>
    public static void Init(Node host)
    {
        _host = host;
    }

    private static Node Host()
    {
        if (_host != null && GodotObject.IsInstanceValid(_host)) return _host;
        Node? root = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (root == null) throw new InvalidOperationException("No window is available to show a dialog in.");
        return root;
    }

    /// <summary>Adds the window under the host and frees it as soon as it is hidden.</summary>
    private static void Show(Window window, Vector2I? size = null)
    {
        window.VisibilityChanged += () =>
        {
            if (!window.Visible) window.QueueFree();
        };
        Host().AddChild(window);
        if (size.HasValue) window.PopupCentered(size.Value);
        else window.PopupCentered();
    }

    /// <summary>Puts the message into the dialog. Long text goes into a read-only scrolling text box. Returns the size to pop up with, if any.</summary>
    private static Vector2I? SetBody(AcceptDialog dialog, string message)
    {
        int lines = 1;
        foreach (char c in message) if (c == '\n') lines++;
        if (message.Length <= 400 && lines <= 8)
        {
            dialog.DialogText = message;
            dialog.DialogAutowrap = true;
            return null;
        }

        var text = new TextEdit
        {
            Text = message,
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            CustomMinimumSize = new Vector2(640, 320),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        dialog.AddChild(text);
        return new Vector2I(700, 440);
    }

    public static void Info(string title, string message)
    {
        var dialog = new AcceptDialog { Title = title };
        Vector2I? size = SetBody(dialog, message);
        Show(dialog, size);
    }

    /// <summary>Like Info, for failures. Long messages scroll instead of growing the dialog past the screen.</summary>
    public static void Error(string title, string message)
    {
        Info(title, message);
    }

    /// <summary>OK / Cancel question. <paramref name="onYes"/> runs only when the user confirms.</summary>
    public static void Confirm(string title, string message, Action onYes, string yesText = "OK")
    {
        var dialog = new ConfirmationDialog { Title = title, OkButtonText = yesText };
        Vector2I? size = SetBody(dialog, message);
        dialog.Confirmed += () => onYes?.Invoke();
        Show(dialog, size);
    }

    /// <summary>Asks for one line of text. <paramref name="onOk"/> receives the trimmed text; it is not called for empty input or Cancel.</summary>
    public static void Prompt(string title, string label, string initial, Action<string> onOk)
    {
        var dialog = new ConfirmationDialog { Title = title };
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", Ui.Gap);
        box.AddChild(new Godot.Label { Text = label });
        var edit = new LineEdit
        {
            Text = initial ?? "",
            CustomMinimumSize = new Vector2(360, 0),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        box.AddChild(edit);
        dialog.AddChild(box);
        // Enter in the field counts as OK.
        dialog.RegisterTextEnter(edit);
        dialog.Confirmed += () =>
        {
            string text = edit.Text.Trim();
            if (text.Length > 0) onOk?.Invoke(text);
        };
        Show(dialog);
        edit.GrabFocus();
        edit.SelectAll();
    }

    /// <summary>Lets the user pick one entry from a list (double-click or OK). <paramref name="onChosen"/> receives its index.</summary>
    public static void Choose(string title, string message, IReadOnlyList<string> items, Action<int> onChosen)
    {
        var dialog = new ConfirmationDialog { Title = title };
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", Ui.Gap);
        if (!string.IsNullOrEmpty(message))
        {
            box.AddChild(new Godot.Label
            {
                Text = message,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(360, 0),
            });
        }
        var list = new ItemList
        {
            SelectMode = ItemList.SelectModeEnum.Single,
            CustomMinimumSize = new Vector2(360, 240),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        foreach (string item in items) list.AddItem(item);
        if (items.Count > 0) list.Select(0);
        box.AddChild(list);
        dialog.AddChild(box);

        bool done = false;
        void Pick(int index)
        {
            if (done || index < 0 || index >= items.Count) return;
            done = true;
            onChosen?.Invoke(index);
        }

        list.ItemActivated += index =>
        {
            Pick((int)index);
            dialog.Hide();
        };
        dialog.Confirmed += () =>
        {
            int[] selected = list.GetSelectedItems();
            if (selected.Length > 0) Pick(selected[0]);
        };
        Show(dialog);
        list.GrabFocus();
    }

    private static FileDialog MakeFileDialog(string title, FileDialog.FileModeEnum mode, string[]? filters, string startDir)
    {
        var dialog = new FileDialog
        {
            Title = title,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true,
            FileMode = mode,
        };
        if (filters != null) dialog.Filters = filters;
        if (!string.IsNullOrEmpty(startDir) && Directory.Exists(startDir)) dialog.CurrentDir = startDir;
        // Native dialogs do not always hide the window node, so free explicitly when they finish.
        dialog.Canceled += () => dialog.QueueFree();
        return dialog;
    }

    private static void ShowFileDialog(FileDialog dialog)
    {
        Show(dialog, new Vector2I(900, 600));
    }

    /// <summary>
    /// Native "open file" dialog on the real file system. <paramref name="filters"/> are Godot FileDialog
    /// filters such as "*.jpg, *.png ; Photos". <paramref name="onPicked"/> receives the absolute path.
    /// </summary>
    public static void OpenFile(string title, string[] filters, Action<string> onPicked, string startDir = "")
    {
        var dialog = MakeFileDialog(title, FileDialog.FileModeEnum.OpenFile, filters, startDir);
        dialog.FileSelected += path =>
        {
            dialog.QueueFree();
            onPicked?.Invoke(path);
        };
        ShowFileDialog(dialog);
    }

    /// <summary>Like OpenFile, for several files at once.</summary>
    public static void OpenFiles(string title, string[] filters, Action<string[]> onPicked, string startDir = "")
    {
        var dialog = MakeFileDialog(title, FileDialog.FileModeEnum.OpenFiles, filters, startDir);
        dialog.FilesSelected += paths =>
        {
            dialog.QueueFree();
            onPicked?.Invoke(paths);
        };
        ShowFileDialog(dialog);
    }

    public static void PickFolder(string title, Action<string> onPicked, string startDir = "")
    {
        var dialog = MakeFileDialog(title, FileDialog.FileModeEnum.OpenDir, null, startDir);
        dialog.DirSelected += dir =>
        {
            dialog.QueueFree();
            onPicked?.Invoke(dir);
        };
        ShowFileDialog(dialog);
    }

    public static void SaveFile(string title, string[] filters, string suggestedName, Action<string> onPicked, string startDir = "")
    {
        var dialog = MakeFileDialog(title, FileDialog.FileModeEnum.SaveFile, filters, startDir);
        if (!string.IsNullOrEmpty(suggestedName)) dialog.CurrentFile = suggestedName;
        dialog.FileSelected += path =>
        {
            dialog.QueueFree();
            onPicked?.Invoke(path);
        };
        ShowFileDialog(dialog);
    }

    /// <summary>
    /// Shows any control as the content of a modal window with one button at the bottom.
    /// <paramref name="onClose"/> runs when the window closes by that button or the window's close box.
    /// Returns the window so the caller can close it early with QueueFree().
    /// </summary>
    public static Window Custom(string title, Control content, Vector2I size, Action? onClose = null, string buttonText = "Close")
    {
        var window = new Window
        {
            Title = title,
            Size = size,
            Exclusive = true,
            Transient = true,
        };

        // A bare Window has no background of its own.
        var background = new Godot.Panel();
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        window.AddChild(background);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", Ui.Gap);
        margin.AddThemeConstantOverride("margin_top", Ui.Gap);
        margin.AddThemeConstantOverride("margin_right", Ui.Gap);
        margin.AddThemeConstantOverride("margin_bottom", Ui.Gap);
        window.AddChild(margin);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", Ui.Gap);
        margin.AddChild(column);

        content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        content.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        column.AddChild(content);

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        var button = new Godot.Button { Text = buttonText, CustomMinimumSize = new Vector2(100, 0) };
        buttons.AddChild(button);
        column.AddChild(buttons);

        bool closed = false;
        void Close()
        {
            if (closed) return;
            closed = true;
            window.QueueFree();
            onClose?.Invoke();
        }

        window.CloseRequested += Close;
        button.Pressed += Close;

        Host().AddChild(window);
        window.PopupCentered(size);
        return window;
    }
}
