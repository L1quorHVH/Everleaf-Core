using System.Collections.Immutable;
using Everleaf.Core.Domain;

namespace Everleaf.Application;

public interface ICreativeStore
{
    Task<ImmutableArray<CreativeCard>> ReadCardsAsync(string doc, CancellationToken ct);
    Task<CreativeCard> SaveCardAsync(CreativeCard card, CancellationToken ct);
}

public interface IWritingStatisticsStore
{
    Task<ImmutableDictionary<string, long>> ReadChapterCountsAsync(string doc, CancellationToken ct);
    Task<ImmutableArray<DailyWriting>> ReadWritingAsync(string? doc, DateOnly start, DateOnly end, CancellationToken ct);
}

public sealed partial class Workspace
{
    public Task<WorkspaceResult<ImmutableArray<CreativeCard>>> ReadCardsAsync(string doc, CancellationToken ct = default) =>
        FeatureAsync<ICreativeStore, ImmutableArray<CreativeCard>>(s => s.ReadCardsAsync(doc, ct), false, ct);

    public Task<WorkspaceResult<CreativeCard>> SaveCardAsync(CreativeCard card, CancellationToken ct = default) =>
        FeatureAsync<ICreativeStore, CreativeCard>(s => s.SaveCardAsync(card, ct), true, ct);

    public Task<WorkspaceResult<ImmutableDictionary<string, long>>> ReadChapterCountsAsync(string doc, CancellationToken ct = default) =>
        FeatureAsync<IWritingStatisticsStore, ImmutableDictionary<string, long>>(s => s.ReadChapterCountsAsync(doc, ct), false, ct);

    public Task<WorkspaceResult<ImmutableArray<DailyWriting>>> ReadWritingAsync(string? doc, DateOnly start, DateOnly end,
        CancellationToken ct = default) => FeatureAsync<IWritingStatisticsStore, ImmutableArray<DailyWriting>>(
            s => s.ReadWritingAsync(doc, start, end, ct), false, ct);
}
