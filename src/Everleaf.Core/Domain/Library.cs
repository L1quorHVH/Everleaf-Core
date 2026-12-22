using System.Collections.Immutable;

namespace Everleaf.Core.Domain;

public sealed record SeriesEntry(string Id, string Name);
public sealed record ShelfBook(string Id, string Title, string? SeriesId, long Words, int ChapterCount, long UpdatedAt = 0, int TrashCount = 0)
{
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Pinned { get; init; }
}
public sealed record BookDetails(string Title, string? SeriesId, string Author, string Description, bool Pinned, string? NewSeries = null);
public sealed record LibraryShelf(ImmutableArray<SeriesEntry> Series, ImmutableArray<ShelfBook> Books, bool IsReadOnly);
public sealed record OutlineEntry(string Id, string? VolumeId, BlockKind Kind, string Title, long Sequence, string? Summary, ImmutableArray<string> Beats)
{
    public BlockStatus State { get; init; } = BlockStatus.Draft;
}
public sealed record BookOutline(string Id, string Title, ImmutableArray<OutlineEntry> Entries);
public sealed record BookProgress(long Words, long Characters, long TodayNet);

/// <summary>同一读取事务中的正文、章纲和修订号，避免客户端拼接不一致的读取结果。</summary>
public sealed record ChapterWorkspace(OpenChapter Chapter, OutlineEntry Outline);
