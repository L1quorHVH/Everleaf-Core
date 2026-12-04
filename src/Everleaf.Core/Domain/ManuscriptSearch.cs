using System.Collections.Immutable;

namespace Everleaf.Core.Domain;

public enum SearchField { Body, Summary }

public sealed record SearchHit(string BlockId, string? ChapterId, string Location, SearchField Field,
    int Offset, int Length, string Snippet, string SourceText);

public sealed record SearchResults(ImmutableArray<SearchHit> Body, ImmutableArray<SearchHit> Summary, bool HasMore)
{
    public static SearchResults Empty { get; } = new([], [], false);
}
