using System;
using System.Collections.Generic;
using Godot;

namespace WoodFinish.UI;

/// <summary>
/// Small factory helpers so every tab builds its controls the same way and looks the same.
/// All helpers create plain Godot controls; none of them adds anything to the scene tree.
/// </summary>
public static class Ui
{
    /// <summary>Default spacing between controls in pixels.</summary>
    public const int Gap = 8;

    public static readonly Color Good = new(0.45f, 0.80f, 0.45f);
    public static readonly Color Warn = new(0.95f, 0.75f, 0.30f);
    public static readonly Color Bad = new(0.95f, 0.45f, 0.40f);
    public static readonly Color Dim = new(0.65f, 0.67f, 0.70f);

    /// <summary>Plain text. With <paramref name="wrap"/> the label wraps and expands horizontally.</summary>
    public static Label Label(string text, bool wrap = false)
    {
        var label = new Godot.Label { Text = text };
        if (wrap)
        {
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }
        return label;
    }

    /// <summary>Section title: slightly larger than normal text.</summary>
    public static Label Heading(string text)
    {
        var label = new Godot.Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", 18);
        return label;
    }

    /// <summary>Explanatory text: dimmed, wrapping, expands horizontally.</summary>
    public static Label Hint(string text)
    {
        var label = Label(text, true);
        label.AddThemeColorOverride("font_color", Dim);
        return label;
    }

    public static Button Button(string text, Action onPressed, string tooltip = "")
    {
        var button = new Godot.Button { Text = text, TooltipText = tooltip };
        button.Pressed += () => onPressed?.Invoke();
        return button;
    }

    public static CheckBox Check(string text, bool value, Action<bool> onToggled)
    {
        var box = new CheckBox { Text = text, ButtonPressed = value };
        box.Toggled += on => onToggled?.Invoke(on);
        return box;
    }

    /// <summary>
    /// Single-line text field. <paramref name="onCommitted"/> runs when the user presses Enter or the
    /// field loses focus and the text differs from the last committed text (not on every keystroke).
    /// </summary>
    public static LineEdit Line(string text, Action<string> onCommitted, string placeholder = "")
    {
        var edit = new LineEdit
        {
            Text = text,
            PlaceholderText = placeholder,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        string committed = text;

        void Commit()
        {
            if (edit.Text == committed) return;
            committed = edit.Text;
            onCommitted?.Invoke(committed);
        }

        // Text set from code while the field is not focused is not a user change: take it as the baseline when the user enters the field.
        edit.FocusEntered += () => committed = edit.Text;
        edit.TextSubmitted += _ => Commit();
        edit.FocusExited += Commit;
        return edit;
    }

    /// <summary>
    /// Multi-line text field with word wrap. <paramref name="onCommitted"/> runs when the field loses
    /// focus and the text changed (not on every keystroke).
    /// </summary>
    public static TextEdit TextArea(string text, Action<string> onCommitted, int minHeight = 90)
    {
        var edit = new TextEdit
        {
            Text = text,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            CustomMinimumSize = new Vector2(0, minHeight),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        string committed = text;

        edit.FocusEntered += () => committed = edit.Text;
        edit.FocusExited += () =>
        {
            if (edit.Text == committed) return;
            committed = edit.Text;
            onCommitted?.Invoke(committed);
        };
        return edit;
    }

    /// <summary>Number field. <paramref name="onChanged"/> runs when the user changes the value, not when code sets it with SetValueNoSignal.</summary>
    public static SpinBox Number(double value, double min, double max, double step, Action<double> onChanged, string suffix = "")
    {
        var spin = new SpinBox
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            Suffix = suffix,
        };
        spin.SetValueNoSignal(value);
        spin.ValueChanged += v => onChanged?.Invoke(v);
        return spin;
    }

    /// <summary>Drop-down. <paramref name="onSelected"/> receives the chosen index when the user picks an entry.</summary>
    public static OptionButton Options(IReadOnlyList<string> items, int selected, Action<int> onSelected)
    {
        var option = new OptionButton();
        foreach (string item in items) option.AddItem(item);
        if (selected >= 0 && selected < items.Count) option.Select(selected);
        option.ItemSelected += index => onSelected?.Invoke((int)index);
        return option;
    }

    public static HSlider Slider(double value, double min, double max, double step, Action<double> onChanged)
    {
        var slider = new HSlider
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        slider.SetValueNoSignal(value);
        slider.ValueChanged += v => onChanged?.Invoke(v);
        return slider;
    }

    /// <summary>Children side by side with the default gap.</summary>
    public static HBoxContainer Row(params Control[] children)
    {
        var box = new HBoxContainer();
        box.AddThemeConstantOverride("separation", Gap);
        foreach (Control child in children) box.AddChild(child);
        return box;
    }

    /// <summary>Children stacked with the default gap.</summary>
    public static VBoxContainer Column(params Control[] children)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", Gap);
        foreach (Control child in children) box.AddChild(child);
        return box;
    }

    /// <summary>Invisible filler that takes up the remaining space in a Row or Column.</summary>
    public static Control Spacer()
    {
        return new Control
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
    }

    /// <summary>The child with a margin on all four sides.</summary>
    public static MarginContainer Pad(Control child, int margin = Gap)
    {
        var box = new MarginContainer();
        box.AddThemeConstantOverride("margin_left", margin);
        box.AddThemeConstantOverride("margin_top", margin);
        box.AddThemeConstantOverride("margin_right", margin);
        box.AddThemeConstantOverride("margin_bottom", margin);
        box.AddChild(child);
        return box;
    }

    /// <summary>The child on a panel background.</summary>
    public static PanelContainer Panel(Control child)
    {
        var panel = new PanelContainer();
        panel.AddChild(child);
        return panel;
    }

    /// <summary>The child inside a vertical scroll area that fills the available space.</summary>
    public static ScrollContainer Scroll(Control child)
    {
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        child.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(child);
        return scroll;
    }

    /// <summary>"Label   [editor]" on one line; the label has a fixed width so stacked fields line up, the editor expands.</summary>
    public static HBoxContainer Field(string label, Control editor, int labelWidth = 130, string help = "")
    {
        bool hasHelp = !string.IsNullOrEmpty(help);
        var text = new Godot.Label
        {
            Text = hasHelp ? label + "  (?)" : label,
            CustomMinimumSize = new Vector2(labelWidth, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (hasHelp)
        {
            // Labels ignore the mouse by default and would never show a tooltip.
            text.MouseFilter = Control.MouseFilterEnum.Stop;
            text.TooltipText = WrapTip(help);
            if (string.IsNullOrEmpty(editor.TooltipText)) editor.TooltipText = WrapTip(help);
        }
        editor.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return Row(text, editor);
    }
    
    /// <summary>Section title with an explanation that shows when the mouse rests on it.</summary>
    public static Label Heading(string text, string help)
    {
        Label label = Heading(text + "  (?)");
        label.MouseFilter = Control.MouseFilterEnum.Stop;
        label.TooltipText = WrapTip(help);
        return label;
    }
    
    /// <summary>Breaks a long explanation into lines; Godot tooltips do not wrap by themselves.</summary>
    public static string WrapTip(string text, int width = 64)
    {
        if (string.IsNullOrEmpty(text) || text.Contains('\n')) return text ?? "";
        var result = new System.Text.StringBuilder();
        int line = 0;
        foreach (string word in text.Split(' '))
        {
            if (line > 0 && line + 1 + word.Length > width) { result.Append('\n'); line = 0; }
            else if (line > 0) { result.Append(' '); line++; }
            result.Append(word);
            line += word.Length;
        }
        return result.ToString();
    }

    /// <summary>Makes the control fill the available space in both directions and returns it.</summary>
    public static T Expand<T>(T control) where T : Control
    {
        control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        control.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        return control;
    }

    /// <summary>Makes the control fill the available width and returns it.</summary>
    public static T ExpandH<T>(T control) where T : Control
    {
        control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return control;
    }

    /// <summary>Sets the minimum size and returns the control.</summary>
    public static T MinSize<T>(T control, float width, float height) where T : Control
    {
        control.CustomMinimumSize = new Vector2(width, height);
        return control;
    }

    /// <summary>
    /// Thumbnail of an image file (see ImageUtil.Thumbnail) that keeps its aspect ratio inside a
    /// size × size box. Shows an empty box when the file cannot be read.
    /// </summary>
    public static TextureRect Thumb(string imagePath, int size)
    {
        return new TextureRect
        {
            Texture = ImageUtil.Thumbnail(imagePath, size),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            CustomMinimumSize = new Vector2(size, size),
        };
    }

    /// <summary>Removes and frees all children of a container.</summary>
    public static void Clear(Node container)
    {
        foreach (Node child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }
}
