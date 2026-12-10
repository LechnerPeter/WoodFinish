using Godot;

namespace WoodFinish.UI;

/// <summary>
/// Small corrections on top of Godot's default theme. On this app's dark panels the default
/// unticked check box and the slider track are nearly invisible, which hides the "Done",
/// "Bought" and "I have it" columns and the explode slider.
/// </summary>
public static class AppTheme
{
    public static Theme Build()
    {
        var theme = new Theme();

        Texture2D box = BoxIcon(new Color(0.78f, 0.80f, 0.84f, 0.9f), new Color(1f, 1f, 1f, 0.07f));
        Texture2D boxDisabled = BoxIcon(new Color(0.78f, 0.80f, 0.84f, 0.35f), new Color(1f, 1f, 1f, 0.03f));
        theme.SetIcon("unchecked", "CheckBox", box);
        theme.SetIcon("unchecked_disabled", "CheckBox", boxDisabled);
        theme.SetIcon("unchecked", "Tree", box);
        theme.SetIcon("unchecked_disabled", "Tree", boxDisabled);
        theme.SetIcon("unchecked", "PopupMenu", box);

        theme.SetStylebox("slider", "HSlider", Track(new Color(1f, 1f, 1f, 0.18f)));
        theme.SetStylebox("grabber_area", "HSlider", Track(new Color(0.45f, 0.65f, 0.95f, 0.85f)));
        theme.SetStylebox("grabber_area_highlight", "HSlider", Track(new Color(0.55f, 0.72f, 1f, 0.95f)));

        // The default buttons have almost no background on dark panels and read as plain text.
        foreach (string type in new[] { "Button", "OptionButton" })
        {
            theme.SetStylebox("normal", type, ButtonBox(new Color(1f, 1f, 1f, 0.10f), new Color(1f, 1f, 1f, 0.22f)));
            theme.SetStylebox("hover", type, ButtonBox(new Color(1f, 1f, 1f, 0.17f), new Color(1f, 1f, 1f, 0.35f)));
            theme.SetStylebox("pressed", type, ButtonBox(new Color(0.45f, 0.65f, 0.95f, 0.35f), new Color(0.55f, 0.72f, 1f, 0.7f)));
            theme.SetStylebox("disabled", type, ButtonBox(new Color(1f, 1f, 1f, 0.04f), new Color(1f, 1f, 1f, 0.08f)));
        }

        // Tick boxes are buttons too, but must stay plain.
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
        {
            var plain = new StyleBoxEmpty();
            plain.ContentMarginLeft = 4;
            plain.ContentMarginRight = 4;
            plain.ContentMarginTop = 4;
            plain.ContentMarginBottom = 4;
            theme.SetStylebox(state, "CheckBox", plain);
        }

        return theme;
    }

    private static StyleBoxFlat ButtonBox(Color fill, Color border)
    {
        var box = new StyleBoxFlat { BgColor = fill, BorderColor = border };
        box.SetBorderWidthAll(1);
        box.SetCornerRadiusAll(4);
        box.ContentMarginLeft = 10;
        box.ContentMarginRight = 10;
        box.ContentMarginTop = 5;
        box.ContentMarginBottom = 5;
        return box;
    }

    /// <summary>16 × 16 outlined box with slightly rounded corners, the same size as the default check icons.</summary>
    private static Texture2D BoxIcon(Color outline, Color fill)
    {
        const int size = 16;
        const int lo = 1;
        const int hi = size - 2;
        Image image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        image.Fill(new Color(0f, 0f, 0f, 0f));
        for (int y = lo; y <= hi; y++)
        {
            for (int x = lo; x <= hi; x++)
            {
                bool corner = (x == lo || x == hi) && (y == lo || y == hi);
                if (corner) continue;
                bool edge = x == lo || x == hi || y == lo || y == hi;
                image.SetPixel(x, y, edge ? outline : fill);
            }
        }
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>A flat bar 4 pixels high for slider tracks.</summary>
    private static StyleBoxFlat Track(Color color)
    {
        var box = new StyleBoxFlat { BgColor = color };
        box.SetCornerRadiusAll(2);
        box.ContentMarginTop = 2;
        box.ContentMarginBottom = 2;
        return box;
    }
}
