using System.Text.Json;
using System.Text.Json.Serialization;

namespace Everleaf;

[JsonConverter(typeof(JsonStringEnumConverter<ThemeChoice>))]
internal enum ThemeChoice { InkNight, PaperWhite, SystemDark, SystemLight, FollowSystem }

internal sealed record DisplayPreferences(ThemeChoice Theme = ThemeChoice.InkNight, int FontSize = 19, bool ExcludePunctuation = false)
{
    private sealed record SavedDisplay(string? Theme = null, bool? Dark = null, int FontSize = 19, bool ExcludePunctuation = false);

    internal static DisplayPreferences Read(string json)
    {
        var saved = JsonSerializer.Deserialize<SavedDisplay>(json) ?? new();
        // 旧版只保存 Dark。迁移到原来的暖色主题，保留字号和统计口径。
        var theme = Enum.TryParse<ThemeChoice>(saved.Theme, out var choice) && Enum.IsDefined(choice)
            ? choice : saved.Dark is false ? ThemeChoice.PaperWhite : ThemeChoice.InkNight;
        return new(theme, Math.Clamp(saved.FontSize, 15, 32), saved.ExcludePunctuation);
    }

    internal bool IsDark(bool systemIsDark) =>
        Theme == ThemeChoice.FollowSystem ? systemIsDark : Theme is ThemeChoice.InkNight or ThemeChoice.SystemDark;
}
