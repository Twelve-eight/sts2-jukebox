using Godot;
using MegaCrit.Sts2.Core.Localization;
using SpireJukebox.Core;

namespace SpireJukebox.UI;

/// <summary>
/// Native Slay the Spire 2 + Loadout-inspired visual theme:
/// deep ink/slate surfaces (#15171A / #212326), antique warm gold trim (#C7A663),
/// parchment text (#EBE5D6), subtle beveled borders and soft drop shadows.
/// </summary>
internal static class JukeboxTheme
{
    public static readonly Color BgDeep = new(0.082f, 0.090f, 0.102f, 0.95f);        // #15171A
    public static readonly Color BgToast = new(0.082f, 0.090f, 0.102f, 0.90f);       // #15171AE6
    public static readonly Color Surface = new(0.129f, 0.137f, 0.149f, 0.96f);       // #212326
    public static readonly Color SurfaceHover = new(0.180f, 0.192f, 0.212f, 0.98f);  // #2E3136
    public static readonly Color SurfacePressed = new(0.220f, 0.195f, 0.145f, 0.98f);
    public static readonly Color SurfaceSelected = new(0.215f, 0.182f, 0.122f, 0.98f);
    public static readonly Color Gold = new(0.780f, 0.651f, 0.388f, 1.0f);           // #C7A663
    public static readonly Color GoldBright = new(0.910f, 0.792f, 0.525f, 1.0f);     // #E8CA86
    public static readonly Color GoldSubtle = new(0.450f, 0.375f, 0.225f, 0.85f);
    public static readonly Color TextPrimary = new(0.922f, 0.898f, 0.839f, 1.0f);    // #EBE5D6
    public static readonly Color TextMuted = new(0.659f, 0.675f, 0.643f, 1.0f);      // #A8ACA4
    public static readonly Color AccentGreen = new(0.420f, 0.773f, 0.608f, 1.0f);    // #6BC59B
    public static readonly Color AccentError = new(0.900f, 0.450f, 0.400f, 1.0f);    // #E67366
    public static readonly Color Shadow = new(0f, 0f, 0f, 0.55f);

    public static bool IsChineseRuntime()
    {
        try
        {
            string? lang = LocManager.Instance?.Language;
            return GameTrackCatalog.IsChineseLanguage(lang);
        }
        catch
        {
            return true;
        }
    }

    public static string T(bool isZh, string zh, string en) => isZh ? zh : en;

    public static StyleBoxFlat MakeBox(
        Color bgColor,
        Color? borderColor = null,
        int borderWidth = 0,
        int cornerRadius = 6,
        int padH = 10,
        int padV = 6,
        int shadowSize = 0)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bgColor,
            BorderColor = borderColor ?? Gold,
            ContentMarginLeft = padH,
            ContentMarginRight = padH,
            ContentMarginTop = padV,
            ContentMarginBottom = padV,
            AntiAliasing = true,
            AntiAliasingSize = 1.0f
        };

        box.SetCornerRadiusAll(cornerRadius);
        box.SetBorderWidthAll(borderWidth);

        if (shadowSize > 0)
        {
            box.ShadowColor = Shadow;
            box.ShadowSize = shadowSize;
            box.ShadowOffset = new Vector2(0, 3);
        }

        return box;
    }

    public static Theme CreateTheme()
    {
        var theme = new Theme { DefaultFontSize = 14 };

        foreach (string type in new[] { "Label", "Button", "LineEdit" })
        {
            theme.SetColor("font_color", type, TextPrimary);
            theme.SetColor("font_hover_color", type, GoldBright);
            theme.SetColor("font_pressed_color", type, GoldBright);
            theme.SetColor("font_focus_color", type, TextPrimary);
            theme.SetColor("font_disabled_color", type, new Color(0.45f, 0.46f, 0.44f, 0.7f));
            theme.SetStylebox("focus", type, MakeBox(new Color(0, 0, 0, 0), GoldSubtle, 1, 6, 8, 5));
        }

        // Buttons
        theme.SetStylebox("normal", "Button", MakeBox(Surface, GoldSubtle, 1, 6, 10, 5));
        theme.SetStylebox("hover", "Button", MakeBox(SurfaceHover, Gold, 1, 6, 10, 5));
        theme.SetStylebox("pressed", "Button", MakeBox(SurfacePressed, GoldBright, 2, 6, 10, 5));
        theme.SetStylebox("disabled", "Button", MakeBox(new Color(0.11f, 0.12f, 0.13f, 0.75f), new Color(0.28f, 0.28f, 0.27f, 0.5f), 1, 6, 10, 5));

        // LineEdit
        theme.SetStylebox("normal", "LineEdit", MakeBox(new Color(0.095f, 0.102f, 0.115f, 0.98f), GoldSubtle, 1, 6, 10, 6));
        theme.SetStylebox("focus", "LineEdit", MakeBox(new Color(0.11f, 0.12f, 0.135f, 0.98f), Gold, 2, 6, 10, 6));
        theme.SetColor("font_placeholder_color", "LineEdit", TextMuted);
        theme.SetColor("caret_color", "LineEdit", GoldBright);
        theme.SetColor("selection_color", "LineEdit", new Color(0.78f, 0.65f, 0.39f, 0.35f));

        // HSlider
        var sliderRail = MakeBox(new Color(0.10f, 0.11f, 0.12f, 0.95f), GoldSubtle, 1, 4, 0, 0);
        sliderRail.ContentMarginTop = 3;
        sliderRail.ContentMarginBottom = 3;
        var sliderFill = MakeBox(Gold, GoldBright, 0, 4, 0, 0);
        sliderFill.ContentMarginTop = 3;
        sliderFill.ContentMarginBottom = 3;

        theme.SetStylebox("slider", "HSlider", sliderRail);
        theme.SetStylebox("grabber_area", "HSlider", sliderFill);
        theme.SetStylebox("grabber_area_highlight", "HSlider", MakeBox(GoldBright, GoldBright, 0, 4, 0, 0));
        theme.SetIcon("grabber", "HSlider", CreateSliderGrabberTexture(Gold, GoldBright));
        theme.SetIcon("grabber_highlight", "HSlider", CreateSliderGrabberTexture(GoldBright, TextPrimary));

        // VScrollBar
        theme.SetStylebox("scroll", "VScrollBar", MakeBox(new Color(0.09f, 0.095f, 0.105f, 0.7f), null, 0, 4, 2, 2));
        theme.SetStylebox("grabber", "VScrollBar", MakeBox(GoldSubtle, null, 0, 4, 0, 0));
        theme.SetStylebox("grabber_highlight", "VScrollBar", MakeBox(Gold, null, 0, 4, 0, 0));
        theme.SetStylebox("grabber_pressed", "VScrollBar", MakeBox(GoldBright, null, 0, 4, 0, 0));

        return theme;
    }

    private static ImageTexture CreateSliderGrabberTexture(Color fill, Color rim)
    {
        const int size = 16;
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float c = (size - 1) * 0.5f;
        float outerR = 6.5f;
        float innerR = 4.6f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - c;
                float dy = y - c;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float alpha = Math.Clamp(outerR + 0.6f - dist, 0f, 1f);
                if (alpha <= 0.001f)
                {
                    img.SetPixel(x, y, new Color(0, 0, 0, 0));
                    continue;
                }
                Color col = dist <= innerR ? fill : rim;
                img.SetPixel(x, y, new Color(col.R, col.G, col.B, alpha));
            }
        }

        return ImageTexture.CreateFromImage(img);
    }
}
