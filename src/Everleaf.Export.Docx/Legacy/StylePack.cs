using System.Collections.Immutable;
using System.Text.Json;

namespace Everleaf.Core.Export;

// 字号与注音尺寸用半磅，页边距用 twips，行距 240 表示单倍。
public sealed record StylePack(string Name, string EastAsia, string Western, string HeadingFont,
    uint PaperWidth, uint PaperHeight, int Top, int Bottom, uint Left, uint Right, uint HeaderOffset, uint FooterOffset,
    bool ShowHeader, bool NumberPages, bool ChapterPageBreak, int Line,
    int BodySize, int BookSize, int VolumeSize, int ChapterSize, int SubtitleSize, int RubySize, int RubyRaise,
    int BodyIndent, string Align, int After, int HeadingBefore, int HeadingAfter, int LetterInset, string Scene)
{
    public static ImmutableArray<StylePack> Presets { get; } = LoadPresets();

    private static ImmutableArray<StylePack> LoadPresets()
    {
        using var json = typeof(StylePack).Assembly.GetManifestResourceStream("Everleaf.Core.Export.StylePacks.json")
            ?? throw new InvalidOperationException("缺少内置导出模板。");
        return JsonSerializer.Deserialize<ImmutableArray<StylePack>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
}
