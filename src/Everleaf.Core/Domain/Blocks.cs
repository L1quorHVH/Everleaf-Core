using System.Collections.Immutable;
using System.Text.Json;

namespace Everleaf.Core.Domain;

public enum BlockKind { Document, Volume, Chapter, Paragraph, SceneBreak, Note, Letter, Poem, Title }
public enum BlockStatus { Draft, Revised, Done }

public sealed record BlockAttributes(string? Align = null, int? IndentChars = null,
    int? SpaceBefore = null, int? SpaceAfter = null, bool? PageBreakBefore = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static BlockAttributes FromJson(string? json)
    {
        if (json is null) return new();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new ArgumentException("块属性必须是对象。");
        var names = root.EnumerateObject().Select(property => property.Name).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new ArgumentException("块属性不允许重复键。");
        if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number)) throw new ArgumentException("块属性缺少有效版本。");
        if (number != 1 || names.Except(["v", "align", "indentChars", "spaceBefore", "spaceAfter", "pageBreakBefore"]).Any())
            throw new NotSupportedException("块属性版本或字段不受支持，不能重新序列化未知内容。");
        var attributes = JsonSerializer.Deserialize<BlockAttributes>(json, JsonOptions)!;
        _ = attributes.ToJson(); // 校验字段值；原始 JSON 仍由读取方保留。
        return attributes;
    }

    public string ToJson()
    {
        if (Align is not (null or "left" or "center" or "right") || IndentChars < 0 || SpaceBefore < 0 || SpaceAfter < 0)
            throw new ArgumentException("块级排版属性无效。");
        var values = new Dictionary<string, object?> { ["v"] = 1 };
        if (Align is not null) values["align"] = Align;
        if (IndentChars is not null) values["indentChars"] = IndentChars;
        if (SpaceBefore is not null) values["spaceBefore"] = SpaceBefore;
        if (SpaceAfter is not null) values["spaceAfter"] = SpaceAfter;
        if (PageBreakBefore is not null) values["pageBreakBefore"] = PageBreakBefore;
        return CanonicalJson.Serialize(values);
    }
}

public sealed record BlockDraft(BlockKind Kind, BlockBody Body, string? Summary = null,
    ImmutableArray<string>? Beats = null, BlockAttributes? Attributes = null, BlockStatus State = BlockStatus.Draft)
{
    internal (BodyEvaluation Body, string? Beats, string? Attributes) Evaluate()
    {
        if (!Enum.IsDefined(Kind) || !Enum.IsDefined(State)) throw new ArgumentException("未知块类型或状态。");
        ArgumentNullException.ThrowIfNull(Body);
        if (Summary is not null) CanonicalJson.ValidateText(Summary);
        if (!Kind.IsContainer() && (Summary is not null || Beats is not null))
            throw new ArgumentException("摘要和情节点只属于卷或章。");
        if (Beats is { } beats)
        {
            if (beats.IsDefault) throw new ArgumentException("情节点数组未初始化。");
            foreach (var beat in beats) CanonicalJson.ValidateText(beat);
        }
        var body = Kind == BlockKind.SceneBreak ? BlockBody.Empty : Body;
        if (Kind is BlockKind.Document && body.Spans.Length != 0)
            throw new ArgumentException("文档根不能承载正文。");
        if (Kind.IsContainer() && (body.Spans.Length > 1 || body.Spans.Any(span => span is not TextSpan { Style: TextStyle.Plain })))
            throw new ArgumentException("卷章名只使用一个普通文字 span。");
        return (body.Evaluate(), Beats is { } list ? CanonicalJson.Serialize(list) : null, Attributes?.ToJson());
    }
}

public sealed record DocumentInfo(string Id, string Title);
public sealed record BlockSnapshot(string Id, string DocumentId, string? ParentId, string Order,
    BlockKind Kind, BodyEvaluation Body, string? Summary, string? BeatsJson, string? AttributesJson,
    BlockStatus State, long? DeletedAt, long Sequence, long Timestamp);
public sealed record OperationInfo(long Sequence, string DocumentId, long Timestamp, string Kind, string BlockId, string Payload);

public sealed class StaleBlockException(string message) : InvalidOperationException(message);

public static class BlockNames
{
    public static bool IsWritingBlock(this BlockKind kind) => kind is BlockKind.Paragraph or BlockKind.Letter or
        BlockKind.Poem or BlockKind.Title or BlockKind.Note or BlockKind.SceneBreak;
    public static bool CountsAsBody(this BlockKind kind) => kind is BlockKind.Paragraph or BlockKind.Letter or BlockKind.Poem;
    public static bool IsContainer(this BlockKind kind) => kind is BlockKind.Volume or BlockKind.Chapter;
    public static string StoredName(this BlockKind kind) => kind switch
    {
        BlockKind.Document => "doc", BlockKind.Volume => "volume", BlockKind.Chapter => "chapter",
        BlockKind.Paragraph => "p", BlockKind.SceneBreak => "scene_break", BlockKind.Note => "note",
        BlockKind.Letter => "letter", BlockKind.Poem => "poem", BlockKind.Title => "title",
        _ => throw new ArgumentException("未知块类型。")
    };
    public static BlockKind ParseKind(string kind) => kind switch
    {
        "doc" => BlockKind.Document, "volume" => BlockKind.Volume, "chapter" => BlockKind.Chapter,
        "p" => BlockKind.Paragraph, "scene_break" => BlockKind.SceneBreak, "note" => BlockKind.Note,
        "letter" => BlockKind.Letter, "poem" => BlockKind.Poem, "title" => BlockKind.Title,
        _ => throw new NotSupportedException($"未知块类型：{kind}")
    };
    public static string StoredName(this BlockStatus status) => status switch
    {
        BlockStatus.Draft => "draft", BlockStatus.Revised => "revised", BlockStatus.Done => "done",
        _ => throw new ArgumentException("未知块状态。")
    };
    public static BlockStatus ParseStatus(string status) => status switch
    {
        "draft" => BlockStatus.Draft, "revised" => BlockStatus.Revised, "done" => BlockStatus.Done,
        _ => throw new NotSupportedException($"未知块状态：{status}")
    };
}
