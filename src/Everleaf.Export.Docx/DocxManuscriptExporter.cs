using System.Collections.Immutable;
using Everleaf.Application.Export;
using Everleaf.Core.Domain;
using Everleaf.Core.Export;

namespace Everleaf.Export.Docx;

public sealed class DocxManuscriptExporter : IManuscriptExporter
{
    public ExportDescriptor Descriptor { get; } = new("everleaf.docx", "Word 文档", ".docx",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document", new(1, 0));

    public ImmutableArray<ExportWarning> Assess(BookExport snapshot, ImmutableDictionary<string, string> options)
    {
        _ = ResolveStyle(options);
        var warnings = ImmutableArray.CreateBuilder<ExportWarning>();
        if (ContainsXmlLoss(snapshot.Title)) warnings.Add(new(ExportLossKind.XmlCharacters, null));
        foreach (var block in snapshot.InOrder())
        {
            if (block.Kind == BlockKind.Note)
            {
                warnings.Add(new(ExportLossKind.AuthorNotes, block.Id));
                continue;
            }
            if (block.Summary is not null || block.BeatsJson is not null) warnings.Add(new(ExportLossKind.OutlineMetadata, block.Id));
            var body = BlockBody.Parse(block.Body.Json);
            if (body.Spans.Any(span => span is CommentSpan)) warnings.Add(new(ExportLossKind.Comments, block.Id));
            if (body.Spans.Any(span => span is TextSpan text && ContainsXmlLoss(text.Value) ||
                    span is RubySpan ruby && (ContainsXmlLoss(ruby.Base) || ContainsXmlLoss(ruby.Rt))))
                warnings.Add(new(ExportLossKind.XmlCharacters, block.Id));
            var attributes = BlockAttributes.FromJson(block.AttributesJson);
            if (block.Kind is BlockKind.Letter or BlockKind.Poem && attributes.IndentChars is > 0)
                warnings.Add(new(ExportLossKind.ParagraphLayout, block.Id));
        }
        return warnings.ToImmutable();
    }

    public async ValueTask WriteAsync(BookExport snapshot, ImmutableDictionary<string, string> options, Stream output,
        CancellationToken cancellationToken)
    {
        var style = ResolveStyle(options);
        using var buffer = new MemoryStream();
        // OpenXML 使用可读可定位的流，编码完成后复制到调用者的任意可写流。
        await Task.Run(() => DocxExport.Write(snapshot, style, buffer), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        buffer.Position = 0;
        await buffer.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private static StylePack ResolveStyle(ImmutableDictionary<string, string> options)
    {
        if (options.Keys.Any(key => key != "style")) throw new ArgumentException("未知 DOCX 导出选项。");
        if (!options.TryGetValue("style", out var name)) return StylePack.Presets[0];
        return StylePack.Presets.FirstOrDefault(style => style.Name == name) ?? throw new ArgumentException("没有此 DOCX 样式预设。");
    }

    private static bool ContainsXmlLoss(string value) => value.EnumerateRunes().Any(rune =>
        rune.Value is < 32 and not (9 or 10 or 13) or 0xfffe or 0xffff);
}
