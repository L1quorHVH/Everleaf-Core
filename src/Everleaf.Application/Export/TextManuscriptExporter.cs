using System.Collections.Immutable;
using System.Text;
using Everleaf.Core.Domain;

namespace Everleaf.Application.Export;

public sealed class TextManuscriptExporter : IManuscriptExporter
{
    public ExportDescriptor Descriptor { get; } = new("everleaf.txt", "纯文本", ".txt", "text/plain", new(1, 0));

    public ImmutableArray<ExportWarning> Assess(BookExport snapshot, ImmutableDictionary<string, string> options)
    {
        if (!options.IsEmpty) throw new ArgumentException("TXT 导出暂不接受额外选项。");
        var warnings = ImmutableArray.CreateBuilder<ExportWarning>();
        foreach (var block in snapshot.InOrder())
        {
            if (block.Kind == BlockKind.Note)
            {
                warnings.Add(new(ExportLossKind.AuthorNotes, block.Id));
                continue;
            }
            if (block.Summary is not null || block.BeatsJson is not null) warnings.Add(new(ExportLossKind.OutlineMetadata, block.Id));
            if (BlockAttributes.FromJson(block.AttributesJson) != new BlockAttributes() || block.Kind is BlockKind.Letter or BlockKind.Poem or BlockKind.Title)
                warnings.Add(new(ExportLossKind.ParagraphLayout, block.Id));
            var spans = BlockBody.Parse(block.Body.Json).Spans;
            if (spans.Any(span => span is TextSpan { Style: not TextStyle.Plain })) warnings.Add(new(ExportLossKind.CharacterFormatting, block.Id));
            if (spans.Any(span => span is RubySpan)) warnings.Add(new(ExportLossKind.RubyReading, block.Id));
            if (spans.Any(span => span is CommentSpan)) warnings.Add(new(ExportLossKind.Comments, block.Id));
        }
        return warnings.ToImmutable();
    }

    public ValueTask WriteAsync(BookExport snapshot, ImmutableDictionary<string, string> options, Stream output,
        CancellationToken cancellationToken)
    {
        if (!options.IsEmpty) throw new ArgumentException("TXT 导出暂不接受额外选项。");
        return output.WriteAsync(Encoding.UTF8.GetBytes(snapshot.ToText()), cancellationToken);
    }
}
