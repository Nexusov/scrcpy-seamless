using Avalonia.Controls;
using Avalonia.Media;
using ScrcpySeamless.Core.Configuration;

namespace ScrcpySeamless.Desktop;

/// <summary>Renders requested colors against one immutable set of theme defaults.</summary>
internal sealed class DesktopPalette(ResourceDictionary resources, bool isDark)
{
    private const double SurfaceContrast = 7;
    private const double TextContrast = 4.5;
    private const double FocusContrast = 3;
    private static readonly string[] ManagedBrushes =
    [
        "CanvasBrush", "SurfaceBrush", "SidebarBrush", "SurfaceSubtleBrush", "BorderBrush",
        "TextPrimaryBrush", "TextMutedBrush", "AccentBrush", "AccentSoftBrush",
        "FocusBrush", "PhoneReadyBrush", "WarningBrush", "ErrorBrush", "TextOnAccentBrush",
    ];

    private readonly Dictionary<string, Color> defaults = ManagedBrushes
        .ToDictionary(key => key, key => ((ISolidColorBrush)resources[key]!).Color, StringComparer.Ordinal);

    public void Apply(DesktopAppearancePreferences appearance)
    {
        if (appearance.BackgroundColor is null && appearance.SurfaceColor is null &&
            appearance.TextColor is null && appearance.AccentColor is null)
        {
            foreach ((string key, Color color) in defaults)
            {
                SetBrush(key, color);
            }

            return;
        }

        Color ink = isDark ? Colors.White : Colors.Black;
        Color paper = isDark ? Colors.Black : Colors.White;
        Color canvas = Fit(Pick(appearance.BackgroundColor, "CanvasBrush"), [ink], paper, SurfaceContrast);
        Color surface = Fit(Pick(appearance.SurfaceColor, "SurfaceBrush"), [ink], paper, SurfaceContrast);
        bool customSurface = appearance.BackgroundColor is not null || appearance.SurfaceColor is not null;
        Color sidebar = customSurface ? Blend(canvas, surface, 0.55) : defaults["SidebarBrush"];
        Color subtle = customSurface ? Blend(surface, canvas, 0.7) : defaults["SurfaceSubtleBrush"];
        Color accent = Pick(appearance.AccentColor, "AccentBrush");
        Color accentSoft = appearance.AccentColor is not null || customSurface
            ? Fit(Blend(surface, accent, 0.18), [ink], paper, SurfaceContrast)
            : defaults["AccentSoftBrush"];
        Color[] surfaces = [canvas, surface, sidebar, subtle, accentSoft];
        Color text = Fit(Pick(appearance.TextColor, "TextPrimaryBrush"), surfaces, ink, TextContrast);
        Color muted = appearance.TextColor is null ? defaults["TextMutedBrush"] : Blend(text, surface, 0.28);

        SetBrush("CanvasBrush", canvas);
        SetBrush("SurfaceBrush", surface);
        SetBrush("SidebarBrush", sidebar);
        SetBrush("SurfaceSubtleBrush", subtle);
        SetBrush("BorderBrush", customSurface ? Blend(surface, text, 0.2) : defaults["BorderBrush"]);
        SetBrush("TextPrimaryBrush", text);
        SetBrush("TextMutedBrush", Fit(muted, surfaces, ink, TextContrast));
        SetBrush("AccentBrush", Fit(accent, surfaces, ink, TextContrast));
        SetBrush("TextOnAccentBrush", paper);
        SetBrush("AccentSoftBrush", accentSoft);
        SetBrush("FocusBrush", Fit(Pick(appearance.AccentColor, "FocusBrush"), surfaces, ink, FocusContrast));
        SetBrush("PhoneReadyBrush", Fit(defaults["PhoneReadyBrush"], surfaces, ink, TextContrast));
        SetBrush("WarningBrush", Fit(defaults["WarningBrush"], surfaces, ink, TextContrast));
        SetBrush("ErrorBrush", Fit(defaults["ErrorBrush"], surfaces, ink, TextContrast));
    }

    private Color Pick(string? requested, string key) => requested is null ? defaults[key] : Color.Parse(requested);

    private void SetBrush(string key, Color color)
    {
        if (((ISolidColorBrush)resources[key]!).Color != color)
        {
            resources[key] = new SolidColorBrush(color);
        }
    }

    private static Color Fit(Color color, Color[] backgrounds, Color target, double contrast)
    {
        const int BlendSteps = 20;

        for (int step = 0; step < BlendSteps; step++)
        {
            Color candidate = Blend(color, target, (double)step / BlendSteps);

            if (backgrounds.All(background => Contrast(candidate, background) >= contrast))
            {
                return candidate;
            }
        }

        return target;
    }

    private static Color Blend(Color original, Color target, double amount) => Color.FromRgb(
        (byte)Math.Round(original.R * (1 - amount) + target.R * amount),
        (byte)Math.Round(original.G * (1 - amount) + target.G * amount),
        (byte)Math.Round(original.B * (1 - amount) + target.B * amount));

    private static double Contrast(Color first, Color second)
    {
        static double Luminance(Color value)
        {
            static double Channel(byte component)
            {
                double linear = component / 255d;
                return linear <= 0.04045 ? linear / 12.92 : Math.Pow((linear + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(value.R) + 0.7152 * Channel(value.G) + 0.0722 * Channel(value.B);
        }

        double firstLuminance = Luminance(first);
        double secondLuminance = Luminance(second);
        return (Math.Max(firstLuminance, secondLuminance) + 0.05) /
            (Math.Min(firstLuminance, secondLuminance) + 0.05);
    }
}
