using System.Collections.Immutable;
using Everleaf.Core.Domain;

namespace Everleaf.Application.Export;

public static class BookSelection
{
    public static BookExport SelectChapters(BookExport source, IEnumerable<string> selected, string titleTemplate = "{title}")
    {
        var ids = selected.ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) throw new ArgumentException("至少选择一章。");
        if (titleTemplate.Length > 150 || titleTemplate.IndexOfAny(['\r','\n']) >= 0 ||
            !titleTemplate.Contains("{title}") && !titleTemplate.Contains("{n}"))
            throw new ArgumentException("标题模板须包含 {title} 或 {n}。");
        var children = source.Blocks.Where(b => b.DeletedAt == null).OrderBy(b => b.Order, StringComparer.Ordinal)
            .ThenBy(b => b.Id, StringComparer.Ordinal).ToLookup(b => b.ParentId);
        var blocks = ImmutableArray.CreateBuilder<BlockSnapshot>();
        int number = 0;
        void Add(BlockSnapshot chapter)
        {
            if (!ids.Remove(chapter.Id)) return;
            var name = titleTemplate.Replace("{n}", (++number).ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{title}", chapter.Body.Plain);
            blocks.Add(name == chapter.Body.Plain ? chapter : chapter with { Body = BlockBody.FromText(name).Evaluate() });
            blocks.AddRange(children[chapter.Id]);
        }
        // Match desktop reading order even when the first ungrouped chapter was created after a volume.
        foreach (var chapter in children[null].Where(b => b.Kind == BlockKind.Chapter))
            Add(chapter with { Order = "0" + chapter.Order });
        foreach (var volume in children[null].Where(b => b.Kind == BlockKind.Volume))
        {
            if (!children[volume.Id].Any(c => ids.Contains(c.Id))) continue;
            blocks.Add(volume with { Order = "1" + volume.Order });
            foreach (var c in children[volume.Id].Where(b => b.Kind == BlockKind.Chapter)) Add(c);
        }
        if (ids.Count > 0) throw new ArgumentException("选中的章节已变化，请重新选择。");
        return new(source.Title, blocks.ToImmutable());
    }
}
