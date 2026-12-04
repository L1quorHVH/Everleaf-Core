using System.Collections.Immutable;

namespace Everleaf.Core.Domain;

public sealed record BookExport(string Title, ImmutableArray<BlockSnapshot> Blocks)
{
    public IEnumerable<BlockSnapshot> InOrder(bool includeDeleted = false)
    {
        var ordered = Blocks.Where(b => includeDeleted || b.DeletedAt is null)
            .OrderBy(b => b.Order, StringComparer.Ordinal).ThenBy(b => b.Id, StringComparer.Ordinal).ToArray();
        var ids = ordered.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var children = ordered.ToLookup(b => b.ParentId is { } parent && ids.Contains(parent) ? parent : null);
        return Descendants(null);

        IEnumerable<BlockSnapshot> Descendants(string? parent)
        {
            foreach (var block in children[parent])
            {
                yield return block;
                foreach (var child in Descendants(block.Id)) yield return child;
            }
        }
    }

    public string ToText() => string.Join("\r\n", InOrder()
        .Where(b => b.Kind is not (BlockKind.Document or BlockKind.Note))
        .Select(b => b.Kind switch
        {
            BlockKind.SceneBreak => "＊　＊　＊",
            BlockKind.Chapter or BlockKind.Volume => "\r\n" + b.Body.Plain,
            _ => b.Body.Plain.ReplaceLineEndings("\r\n")
        }).Prepend(Title));
}
