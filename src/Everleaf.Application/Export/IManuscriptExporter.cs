using System.Collections.Immutable;
using Everleaf.Core.Domain;

namespace Everleaf.Application.Export;

public sealed record ExportDescriptor(string Id, string Name, string Extension, string MediaType, Version Version);
public enum ExportLossKind { ParagraphLayout, CharacterFormatting, RubyReading, Comments, AuthorNotes, OutlineMetadata, XmlCharacters }
public sealed record ExportWarning(ExportLossKind Kind, string? BlockId);
public sealed record ExportRequest(string ExporterId)
{
    public ImmutableDictionary<string, string> Options { get; init; } = ImmutableDictionary<string, string>.Empty;
}
public sealed record ExportReceipt(ExportDescriptor Format, ImmutableArray<ExportWarning> Warnings);

/// <summary>可信进程内扩展。只接收不可变快照，不访问编辑会话、存储连接或 UI。</summary>
public interface IManuscriptExporter
{
    ExportDescriptor Descriptor { get; }
    /// <summary>验证选项并描述实际内容损失。无写入副作用，不缓存可变全局请求状态。</summary>
    ImmutableArray<ExportWarning> Assess(BookExport snapshot, ImmutableDictionary<string, string> options);
    /// <summary>写入输出但不关闭输出流；调用方负责临时文件、失败清理及最终发布。</summary>
    ValueTask WriteAsync(BookExport snapshot, ImmutableDictionary<string, string> options, Stream output,
        CancellationToken cancellationToken);
}
