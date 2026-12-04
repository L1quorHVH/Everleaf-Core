using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Everleaf;

internal sealed record ThemePalette(Color Shell, Color Panel, Color Paper, Color Ink, Color Quiet, Color Rule, Color Accent,
    Color Saved, Color Chrome, Color Hover, Color Active, Color Seal, Color ManuscriptInk, Color Selection, Color OldDiff, Color NewDiff)
{
    internal static ThemePalette InkNight { get; } = new(
        Rgb(0x161410), Rgb(0x211E18), Rgb(0x1D1A15), Rgb(0xF8F2E6), Rgb(0xAE9F8D), Rgb(0x3C342A), Rgb(0xDC5A3E),
        Rgb(0x84AA97), Rgb(0x211C16), Rgb(0x322B22), Rgb(0x40261E), Rgb(0x8F4938), Rgb(0xDFD6C6),
        Color.FromArgb(120, 153, 105, 74), Rgb(0xF49480), Rgb(0x8DD0AA));

    internal static ThemePalette PaperWhite { get; } = new(
        Rgb(0xEEE9E0), Rgb(0xF2EDE4), Rgb(0xFAF7F0), Rgb(0x2A2521), Rgb(0x6C6357), Rgb(0xDAD1C4), Rgb(0xB33C28),
        Rgb(0x406B58), Rgb(0xE7E0D4), Rgb(0xE7DFD1), Rgb(0xEFD9D0), Rgb(0x955342), Rgb(0x2A2521),
        Color.FromArgb(98, 216, 165, 132), Rgb(0xB02B26), Rgb(0x236D44));

    internal static ThemePalette System(bool dark, Color accent) => dark
        ? new(Rgb(0x202020), Rgb(0x282828), Rgb(0x000000), Rgb(0xFFFFFF), Rgb(0xC5C5C5), Rgb(0x424242), accent,
            Rgb(0x82D5A3), Rgb(0x202020), Rgb(0x383838), Rgb(0x333333), Rgb(0x444444), Rgb(0xFFFFFF),
            Color.FromArgb(90, accent.R, accent.G, accent.B), Rgb(0xFFAAA4), Rgb(0x8DD0AA))
        : new(Rgb(0xF3F3F3), Rgb(0xFAFAFA), Rgb(0xFFFFFF), Rgb(0x1A1A1A), Rgb(0x565656), Rgb(0xD1D1D1), accent,
            Rgb(0x20633C), Rgb(0xF3F3F3), Rgb(0xE7E7E7), Rgb(0xE0E0E0), Rgb(0x505050), Rgb(0x1A1A1A),
            Color.FromArgb(54, accent.R, accent.G, accent.B), Rgb(0xB02B26), Rgb(0x236D44));

    internal void ApplyBrushes(ResourceDictionary resources)
    {
        // 复用已绑定的画刷，同为深色或浅色的主题互相切换时也能重绘整窗。
        Set("ShellBrush", Shell);
        Set("PanelBrush", Panel);
        Set("PaperBrush", Paper);
        Set("InkBrush", Ink);
        Set("QuietBrush", Quiet);
        Set("RuleBrush", Rule);
        Set("AccentBrush", Accent);
        Set("SavedBrush", Saved);
        Set("ChromeBrush", Chrome);
        Set("HoverBrush", Hover);
        Set("ActiveBrush", Active);
        Set("SealBrush", Seal);
        Set("OldDiffBrush", OldDiff);
        Set("NewDiffBrush", NewDiff);
        Set("ChoiceFlyoutTintBrush", Panel);
        var glass = (AcrylicBrush)resources["SettingsGlassBrush"];
        glass.TintColor = Panel;
        glass.FallbackColor = Panel;

        void Set(string key, Color color) => ((SolidColorBrush)resources[key]).Color = color;
    }

    internal static bool IsLight(Color color) => (5 * color.G + 2 * color.R + color.B) > 8 * 128;

    private static Color Rgb(uint color) => Color.FromArgb(255, (byte)(color >> 16), (byte)(color >> 8), (byte)color);
}
