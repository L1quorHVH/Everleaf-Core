using System.Collections.Immutable;
using Everleaf.Core.Domain;

namespace Everleaf.Application;

public abstract record ChapterChange;
public sealed record MoveChapters(ImmutableArray<string> Chapters, string? Volume, string? Before = null) : ChapterChange;
public sealed record SplitChapter(int Caret, string Title) : ChapterChange;
public sealed record MergeNextChapter(string NextId) : ChapterChange;
public sealed record DuplicateChapter(string Title) : ChapterChange;
public sealed record ChangeChapterStatus(BlockStatus Status) : ChapterChange;
public sealed record CompositionResult(ChapterWorkspace Opened, ImmutableDictionary<string, string> CommentIds);

public interface ICompositionStore
{
    Task<CompositionResult> ArrangeAsync(OpenChapter chapter, long revision, ChapterChange change, CancellationToken ct);
    Task SetBookDetailsAsync(string doc, BookDetails details, CancellationToken ct);
}

public sealed partial class Workspace
{
    public Task<WorkspaceResult<bool>> SetBookDetailsAsync(string doc, BookDetails details, CancellationToken ct = default) =>
        FeatureAsync<ICompositionStore, bool>(async store =>
        {
            await store.SetBookDetailsAsync(doc, details, ct).ConfigureAwait(false);
            return true;
        }, true, ct);

    public Task<WorkspaceResult<CompositionResult>> ArrangeAsync(SessionToken token, ChapterChange change, CancellationToken ct = default) =>
        FeatureAsync<ICompositionStore, CompositionResult>(async store =>
        {
            var session = _session!;
            ArgumentNullException.ThrowIfNull(change);
            var result = await store.ArrangeAsync(session.Opened, session.Revision, change, ct).ConfigureAwait(false);
            lock (_sync) { _session = new(result.Opened); PublishLocked(); }
            return result;
        }, true, ct, token ?? throw new ArgumentNullException(nameof(token)));

    public Task<WorkspaceResult<ImmutableArray<BlockSnapshot>>> ReadBookBlocksAsync(string doc, CancellationToken ct = default) =>
        FeatureAsync<IHistoryWorkspaceStore, ImmutableArray<BlockSnapshot>>(store => store.ReadCurrentAsync(doc, ct), true, ct);
}
