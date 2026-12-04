using System.Collections.Immutable;

namespace Everleaf.Core.Domain;

public sealed record ManuscriptVersion(string Id, string DocumentId, long Sequence, long CreatedAt,
    string Label, bool IsAutomatic, long Words, long DeltaWords, string? Note);
public sealed record HistoricalManuscript(ManuscriptVersion Version, ImmutableArray<BlockSnapshot> Blocks);
public sealed record TrashEntry(string Id, string? ChapterId, string Location, string Text, long DeletedAt, long Sequence);
public enum Milestone { Closeout, BeforeExport }
public sealed record ChapterCompletion(ChapterWorkspace Chapter, ManuscriptVersion? Version);

[Flags]
public enum BlockChange { None = 0, Added = 1, Removed = 2, Text = 4, Formatting = 8, Metadata = 16, Position = 32 }
public sealed record ChangedBlock(BlockSnapshot? Before, BlockSnapshot? After, BlockChange Change)
{
    public static ImmutableArray<ChangedBlock> Between(IEnumerable<BlockSnapshot> before, IEnumerable<BlockSnapshot> after)
    {
        var oldById = before.ToDictionary(block => block.Id);
        var newById = after.ToDictionary(block => block.Id);
        var changes = ImmutableArray.CreateBuilder<ChangedBlock>();
        foreach (var id in oldById.Keys.Union(newById.Keys))
        {
            var old = oldById.GetValueOrDefault(id);
            var next = newById.GetValueOrDefault(id);
            if (old is null) { changes.Add(new(null, next, BlockChange.Added)); continue; }
            if (next is null) { changes.Add(new(old, null, BlockChange.Removed)); continue; }
            var change = BlockChange.None;
            if (old.Body.Plain != next.Body.Plain) change |= BlockChange.Text;
            else if (old.Body.Hash != next.Body.Hash) change |= BlockChange.Formatting;
            if (old.AttributesJson != next.AttributesJson || old.Kind != next.Kind) change |= BlockChange.Formatting;
            if (old.Summary != next.Summary || old.BeatsJson != next.BeatsJson || old.State != next.State) change |= BlockChange.Metadata;
            if (old.Order != next.Order || old.ParentId != next.ParentId) change |= BlockChange.Position;
            if (change != BlockChange.None) changes.Add(new(old, next, change));
        }
        return changes.ToImmutable();
    }
}
