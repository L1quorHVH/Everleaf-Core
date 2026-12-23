using System.Collections.Immutable;
using System.Text.Json;
using Everleaf.Core.Domain;

namespace Everleaf.Application;

public sealed partial class Workspace
{
    public WorkspaceCapabilities Capabilities =>
        (_store is ICreativeStore ? WorkspaceCapabilities.Creative : 0) |
        (_store is IWritingStatisticsStore ? WorkspaceCapabilities.WritingStatistics : 0) |
        (_store is ICompositionStore ? WorkspaceCapabilities.Composition : 0) |
        (_store is ILibraryWorkspaceStore ? WorkspaceCapabilities.Library : 0) |
        (_store is ISearchWorkspaceStore ? WorkspaceCapabilities.Search : 0) |
        (_store is IHistoryWorkspaceStore ? WorkspaceCapabilities.History : 0) |
        (_store is IChapterRecoveryStore ? WorkspaceCapabilities.ChapterRecovery : 0) |
        (_store is IBackupWorkspaceStore ? WorkspaceCapabilities.Backups : 0) |
        (_store is IArchiveWorkspaceStore ? WorkspaceCapabilities.OpenArchive : 0) |
        (_store is IBookImportStore ? WorkspaceCapabilities.BookImport : 0) |
        (_store is ILibraryTrashStore ? WorkspaceCapabilities.LibraryTrash : 0);

    public Task<WorkspaceResult<ImmutableArray<LibraryTrashItem>>> ReadLibraryTrashAsync(CancellationToken cancellationToken = default) =>
        FeatureAsync<ILibraryTrashStore, ImmutableArray<LibraryTrashItem>>(s => s.ReadLibraryTrashAsync(cancellationToken), false, cancellationToken);

    public Task<WorkspaceResult<bool>> DeleteBookAsync(string documentId, CancellationToken cancellationToken = default) =>
        FeatureAsync<ILibraryTrashStore, bool>(async store =>
        {
            await store.DeleteBookAsync(documentId, cancellationToken).ConfigureAwait(false);
            InvalidateRemovedSession(documentId, null);
            return true;
        }, true, cancellationToken);

    public Task<WorkspaceResult<bool>> DeleteChapterAsync(string documentId, string chapterId, long expectedSequence,
        CancellationToken cancellationToken = default) =>
        DeleteOutlineAsync(documentId, chapterId, BlockKind.Chapter, expectedSequence, cancellationToken);

    public Task<WorkspaceResult<bool>> DeleteVolumeAsync(string documentId, string volumeId, long expectedSequence,
        CancellationToken cancellationToken = default) =>
        DeleteOutlineAsync(documentId, volumeId, BlockKind.Volume, expectedSequence, cancellationToken);

    private Task<WorkspaceResult<bool>> DeleteOutlineAsync(string documentId, string entryId, BlockKind kind, long expectedSequence,
        CancellationToken cancellationToken) => FeatureAsync<ILibraryTrashStore, bool>(async store =>
        {
            var removed = await store.DeleteOutlineAsync(documentId, entryId, kind, expectedSequence, cancellationToken).ConfigureAwait(false);
            InvalidateRemovedSession(documentId, removed);
            return true;
        }, true, cancellationToken);

    private void InvalidateRemovedSession(string doc, ImmutableArray<string>? chapters)
    {
        lock (_sync)
        {
            if (_session?.Opened.DocumentId == doc && (chapters == null || chapters.Value.Contains(_session.Opened.ChapterId)))
            {
                _session = null;
                PublishLocked();
            }
        }
    }

    public Task<WorkspaceResult<bool>> RestoreLibraryItemAsync(LibraryTrashItem item, CancellationToken cancellationToken = default) =>
        FeatureAsync<ILibraryTrashStore, bool>(async store =>
        {
            await store.RestoreLibraryItemAsync(item, cancellationToken).ConfigureAwait(false);
            return true;
        }, true, cancellationToken);

    public Task<WorkspaceResult<string>> ImportBookAsync(string title, ImmutableArray<ImportedChapter> chapters,
        CancellationToken cancellationToken = default) =>
        FeatureAsync<IBookImportStore, string>(store => store.ImportBookAsync(title, chapters, cancellationToken), true, cancellationToken);

    public Task<WorkspaceResult<SeriesEntry>> CreateSeriesAsync(string name, CancellationToken cancellationToken = default) =>
        FeatureAsync<ILibraryWorkspaceStore, SeriesEntry>(store => store.CreateSeriesAsync(name, cancellationToken), true, cancellationToken);

    public Task<WorkspaceResult<bool>> EditBookAsync(string documentId, string title, string? seriesId,
        CancellationToken cancellationToken = default) => FeatureAsync<ILibraryWorkspaceStore, bool>(async store =>
        {
            await store.EditBookAsync(documentId, title, seriesId, cancellationToken).ConfigureAwait(false);
            return true;
        }, true, cancellationToken);

    public Task<WorkspaceResult<BlockSnapshot>> CreateVolumeAsync(string documentId, string title,
        CancellationToken cancellationToken = default) => FeatureAsync<ILibraryWorkspaceStore, BlockSnapshot>(
            store => store.CreateVolumeAsync(documentId, title, cancellationToken), true, cancellationToken);

    public Task<WorkspaceResult<BlockSnapshot>> EditOutlineAsync(string documentId, string entryId, long expectedSequence,
        ChapterMetadata metadata, CancellationToken cancellationToken = default) =>
        FeatureAsync<ILibraryWorkspaceStore, BlockSnapshot>(async store =>
        {
            long? revision;
            lock (_sync)
            {
                revision = _session?.Opened is { } current && current.DocumentId == documentId && current.ChapterId == entryId
                    ? _session.Revision : null;
                if (revision is not null && _session!.Opened.IsReadOnly)
                    throw new WorkspaceStoreException(new(WorkspaceErrorCode.ReadOnly, "当前章节只读。"));
            }
            var updated = await store.EditOutlineAsync(documentId, entryId, expectedSequence, metadata, revision, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                if (revision is not null)
                {
                    var session = _session!;
                    session.Revision = Math.Max(session.Revision, updated.Sequence);
                    session.OutlineSequence = updated.Sequence;
                    session.Metadata = session.SavedMetadata = new(updated.Body.Plain, updated.Summary,
                        updated.BeatsJson is null ? [] : JsonSerializer.Deserialize<ImmutableArray<string>>(updated.BeatsJson));
                    session.Status = updated.State;
                    session.Generation++;
                    PublishLocked();
                }
            }
            return updated;
        }, true, cancellationToken);

    /// <summary>先保存当前稿，检索结果针对该次持久化状态；后续输入可能使命中位置过期。</summary>
    public Task<WorkspaceResult<SearchResults>> SearchAsync(string documentId, string query, string? chapterId = null,
        int limit = 100, CancellationToken cancellationToken = default) => FeatureAsync<ISearchWorkspaceStore, SearchResults>(
            store => store.SearchAsync(documentId, query, chapterId, limit, cancellationToken), true, cancellationToken);

    /// <summary>读取已持久化统计，不因界面刷新频率强制保存。</summary>
    public Task<WorkspaceResult<BookProgress>> ReadProgressAsync(string documentId, DateOnly date,
        CancellationToken cancellationToken = default) => FeatureAsync<ISearchWorkspaceStore, BookProgress>(
            store => store.ReadProgressAsync(documentId, date, cancellationToken), false, cancellationToken);

    public Task<WorkspaceResult<ManuscriptVersion>> CreateNamedVersionAsync(string documentId, string label, string? note = null,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, ManuscriptVersion>(
            store => store.CreateNamedVersionAsync(documentId, label, note, cancellationToken), true, cancellationToken);

    public Task<WorkspaceResult<ImmutableArray<ManuscriptVersion>>> ReadVersionsAsync(string documentId, int offset = 0, int limit = 80,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, ImmutableArray<ManuscriptVersion>>(
            store => store.ReadVersionsAsync(documentId, offset, limit, cancellationToken), false, cancellationToken);

    public Task<WorkspaceResult<HistoricalManuscript>> ReadVersionAsync(string documentId, string versionId,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, HistoricalManuscript>(
            store => store.ReadVersionAsync(documentId, versionId, cancellationToken), false, cancellationToken);

    public Task<WorkspaceResult<RestoredChapter>> CopyVersionChapterAsync(SessionToken token, string versionId, string title,
        CancellationToken cancellationToken = default) => FeatureAsync<IChapterRecoveryStore, RestoredChapter>(store =>
        {
            var current = _session!.Opened;
            return store.CopyVersionChapterAsync(current.DocumentId, current.ChapterId, versionId, title, cancellationToken);
        }, true, cancellationToken, token ?? throw new ArgumentNullException(nameof(token)));

    public Task<WorkspaceResult<ImmutableArray<ChangedBlock>>> CompareVersionAsync(string documentId, string versionId,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, ImmutableArray<ChangedBlock>>(async store =>
        {
            var historical = await store.ReadVersionAsync(documentId, versionId, cancellationToken).ConfigureAwait(false);
            var current = await store.ReadCurrentAsync(documentId, cancellationToken).ConfigureAwait(false);
            return ChangedBlock.Between(historical.Blocks, current);
        }, true, cancellationToken);

    public Task<WorkspaceResult<ManuscriptVersion?>> CreateMilestoneAsync(SessionToken token, Milestone cause,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, ManuscriptVersion?>(
            store => store.CreateMilestoneAsync(_session!.Opened, cause, cancellationToken), true, cancellationToken,
            token ?? throw new ArgumentNullException(nameof(token)));

    public Task<WorkspaceResult<ChapterCompletion>> MarkChapterDoneAsync(SessionToken token,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, ChapterCompletion>(async store =>
        {
            Session session;
            lock (_sync) session = _session!;
            var completion = await store.MarkChapterDoneAsync(session.Opened, session.Revision, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                session.Revision = completion.Chapter.Chapter.Revision;
                session.OutlineSequence = completion.Chapter.Outline.Sequence;
                session.Status = completion.Chapter.Outline.State;
                PublishLocked();
            }
            return completion;
        }, true, cancellationToken, token ?? throw new ArgumentNullException(nameof(token)));

    public Task<WorkspaceResult<ImmutableArray<TrashEntry>>> ReadTrashAsync(string documentId,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, ImmutableArray<TrashEntry>>(
            store => store.ReadTrashAsync(documentId, cancellationToken), true, cancellationToken);

    public Task<WorkspaceResult<BlockSnapshot>> RestoreBlockAsync(string documentId, string blockId, long expectedSequence,
        CancellationToken cancellationToken = default) => FeatureAsync<IHistoryWorkspaceStore, BlockSnapshot>(async store =>
        {
            var restored = await store.RestoreBlockAsync(documentId, blockId, expectedSequence, cancellationToken).ConfigureAwait(false);
            string? chapter = null;
            lock (_sync)
            {
                if (_session?.Opened is { } current && current.DocumentId == documentId && current.ChapterId == restored.ParentId)
                {
                    chapter = current.ChapterId;
                    _session = null; // 已提交的结构变化不得继续使用旧会话令牌。
                    PublishLocked();
                }
            }
            if (chapter is not null)
            {
                var next = await _store.OpenChapterAsync(documentId, chapter, CancellationToken.None).ConfigureAwait(false);
                lock (_sync) { _session = new(next); PublishLocked(); }
            }
            return restored;
        }, true, cancellationToken);

    public Task<WorkspaceResult<bool>> CreateBackupAsync(string destination, CancellationToken cancellationToken = default) =>
        FeatureAsync<IBackupWorkspaceStore, bool>(async store =>
        {
            await store.CreateBackupAsync(destination, cancellationToken).ConfigureAwait(false);
            return true;
        }, true, cancellationToken);

    public Task<WorkspaceResult<BackupRestore>> RestoreBackupAsync(string archive, CancellationToken cancellationToken = default) =>
        FeatureAsync<IBackupWorkspaceStore, BackupRestore>(async store =>
        {
            BackupRestore restored;
            try { restored = await store.RestoreBackupAsync(archive, cancellationToken).ConfigureAwait(false); }
            catch (WorkspaceStoreException error) when (error.Error.Code == WorkspaceErrorCode.ReopenRequired)
            {
                lock (_sync) { _session = null; _requiresReopen = true; PublishLocked(); }
                throw;
            }
            lock (_sync)
            {
                _session = null;
                _storeInfo = restored.StoreInfo;
                PublishLocked();
            }
            return restored;
        }, true, cancellationToken);

    public Task<WorkspaceResult<bool>> SetBackupMirrorAsync(string? directory, CancellationToken cancellationToken = default) =>
        FeatureAsync<IBackupWorkspaceStore, bool>(async store =>
        {
            await store.SetBackupMirrorAsync(directory, cancellationToken).ConfigureAwait(false);
            return true;
        }, false, cancellationToken);

    public Task<WorkspaceResult<string?>> ReadBackupMirrorAsync(CancellationToken cancellationToken = default) =>
        FeatureAsync<IBackupWorkspaceStore, string?>(store => store.ReadBackupMirrorAsync(cancellationToken), false, cancellationToken);

    public Task<WorkspaceResult<BackupState>> RunAutomaticBackupsAsync(bool atExit = false, CancellationToken cancellationToken = default, int dailyRetentionDays = 30) =>
        FeatureAsync<IBackupWorkspaceStore, BackupState>(async store =>
        {
            if (dailyRetentionDays is < 1 or > 365) throw new ArgumentOutOfRangeException(nameof(dailyRetentionDays));
            // Keep navigation serialized but accept more typing while the saved snapshot is compressed.
            await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            return await store.RunAutomaticBackupsAsync(atExit, dailyRetentionDays, cancellationToken).ConfigureAwait(false);
        }, false, cancellationToken);

    public Task<WorkspaceResult<bool>> ExportOpenArchiveAsync(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite) return Task.FromResult(WorkspaceResult<bool>.Failure(new(WorkspaceErrorCode.Validation, "输出流不可写。")));
        return FeatureAsync<IArchiveWorkspaceStore, bool>(async store =>
        {
            await store.ExportOpenArchiveAsync(output, cancellationToken).ConfigureAwait(false);
            return true;
        }, true, cancellationToken);
    }

    private async Task<WorkspaceResult<T>> FeatureAsync<TStore, T>(Func<TStore, Task<T>> action, bool flush,
        CancellationToken cancellationToken, SessionToken? token = null) where TStore : class
    {
        var outcome = await RunAsync(async () =>
        {
            if (_store is not TStore feature)
                throw new WorkspaceStoreException(new(WorkspaceErrorCode.UnsupportedCapability, "当前存储适配器未提供此能力。"));
            lock (_sync)
            {
                if (token is not null && CheckTokenLocked(token) is { } error) throw new WorkspaceStoreException(error);
            }
            if (flush) await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            return await action(feature).ConfigureAwait(false);
        }, flush, cancellationToken).ConfigureAwait(false);
        return outcome.Error is { } failure ? WorkspaceResult<T>.Failure(failure) : WorkspaceResult<T>.Success(outcome.Value!);
    }
}
