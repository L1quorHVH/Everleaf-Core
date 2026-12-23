using System.Collections.Immutable;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;

namespace Everleaf.Storage.Sqlite;

public sealed partial class SqliteWorkspaceStore
{
    public Task<CompositionResult> ArrangeAsync(OpenChapter chapter, long revision, ChapterChange change, CancellationToken ct) =>
        WriteAsync(() => { RequireChapterWritable(chapter); return _service.Arrange(chapter, revision, change); }, ct);
    public Task SetBookDetailsAsync(string doc, BookDetails details, CancellationToken ct) =>
        WriteAsync(() => { _service.SetBookDetails(doc, details); return true; }, ct);
    public Task<SeriesEntry> CreateSeriesAsync(string name, CancellationToken ct) =>
        WriteAsync(() => _service.CreateSeries(name), ct);
    public Task EditBookAsync(string documentId, string title, string? seriesId, CancellationToken ct) =>
        WriteAsync(() => { _service.EditBook(documentId, title, seriesId); return true; }, ct);
    public Task<BlockSnapshot> CreateVolumeAsync(string documentId, string title, CancellationToken ct) =>
        WriteAsync(() => _service.CreateOutlineEntry(documentId, null, BlockKind.Volume, title), ct);
    public Task<BlockSnapshot> EditOutlineAsync(string documentId, string entryId, long expectedSequence,
        ChapterMetadata metadata, long? expectedChapterRevision, CancellationToken ct) => WriteAsync(() =>
        {
            ArgumentNullException.ThrowIfNull(metadata);
            return _service.EditOutlineEntry(documentId, entryId, expectedSequence, metadata.Title, metadata.Summary,
                metadata.Beats, expectedChapterRevision);
        }, ct);
    public Task<SearchResults> SearchAsync(string documentId, string query, string? chapterId, int limit, CancellationToken ct) =>
        RunAsync(() => _service.Search(documentId, query, chapterId, limit), ct);
    public Task<ImmutableArray<CreativeCard>> ReadCardsAsync(string doc, CancellationToken ct) =>
        RunAsync(() => _service.ReadCards(doc), ct);
    public Task<CreativeCard> SaveCardAsync(CreativeCard card, CancellationToken ct) =>
        WriteAsync(() => _service.SaveCard(card), ct);
    public Task<ImmutableDictionary<string,long>> ReadChapterCountsAsync(string doc, CancellationToken ct) =>
        RunAsync(() => _service.ReadChapterCounts(doc), ct);
    public Task<ImmutableArray<DailyWriting>> ReadWritingAsync(string? doc, DateOnly start, DateOnly end, CancellationToken ct) =>
        RunAsync(() => _service.ReadWriting(doc, start, end), ct);
    public Task<BookProgress> ReadProgressAsync(string documentId, DateOnly date, CancellationToken ct) =>
        RunAsync(() => _service.ReadProgress(documentId, date), ct);
    public Task<ManuscriptVersion> CreateNamedVersionAsync(string documentId, string label, string? note, CancellationToken ct) =>
        WriteAsync(() => _service.CreateNamedVersion(documentId, label, note), ct);
    public Task<ImmutableArray<ManuscriptVersion>> ReadVersionsAsync(string documentId, int offset, int limit, CancellationToken ct) =>
        RunAsync(() => _service.ReadVersions(documentId, offset, limit), ct);
    public Task<RestoredChapter> CopyVersionChapterAsync(string documentId, string chapterId, string versionId, string title, CancellationToken ct) =>
        WriteAsync(() => _service.CopyVersionChapter(documentId, chapterId, versionId, title), ct);
    public Task<HistoricalManuscript> ReadVersionAsync(string documentId, string versionId, CancellationToken ct) =>
        RunAsync(() => _service.ReadVersionContent(documentId, versionId), ct);
    public Task<ImmutableArray<BlockSnapshot>> ReadCurrentAsync(string documentId, CancellationToken ct) =>
        RunAsync(() => _service.ReadCurrent(documentId), ct);
    public Task<ManuscriptVersion?> CreateMilestoneAsync(OpenChapter chapter, Milestone cause, CancellationToken ct) =>
        WriteAsync(() => { RequireChapterWritable(chapter); return _service.CreateMilestone(chapter.DocumentId, chapter.ChapterId, cause); }, ct);
    public Task<ChapterCompletion> MarkChapterDoneAsync(OpenChapter chapter, long expectedRevision, CancellationToken ct) =>
        WriteAsync(() => { RequireChapterWritable(chapter); return _service.MarkChapterDoneWorkspace(chapter.DocumentId, chapter.ChapterId, expectedRevision); }, ct);
    public Task<ImmutableArray<TrashEntry>> ReadTrashAsync(string documentId, CancellationToken ct) =>
        RunAsync(() => _service.ReadTrash(documentId), ct);
    public Task<BlockSnapshot> RestoreBlockAsync(string documentId, string blockId, long expectedSequence, CancellationToken ct) =>
        WriteAsync(() => _service.RestoreBlock(documentId, blockId, expectedSequence), ct);
    public Task CreateBackupAsync(string destination, CancellationToken ct) =>
        WriteAsync(() => { _service.CreateBackup(destination); return true; }, ct);
    public Task<BackupRestore> RestoreBackupAsync(string archive, CancellationToken ct) => WriteAsync(() =>
    {
        var restored = RestoreService(_databasePath, archive);
        _service = restored.Service;
        return new BackupRestore(restored.RetainedDirectory, Info);
    }, ct);

    /// <summary>用于启动失败后的显式恢复；调用方必须持有目录租约。</summary>
    public static Task<(SqliteWorkspaceStore Store, string RetainedDirectory)> RecoverAsync(string databasePath,
        string archive, CancellationToken ct = default) => RunAsync(() =>
    {
        var path = Path.GetFullPath(databasePath);
        var restored = RestoreService(path, archive);
        return (new SqliteWorkspaceStore(path, restored.Service), restored.RetainedDirectory);
    }, ct);

    private static (ManuscriptService Service, string RetainedDirectory) RestoreService(string databasePath, string archive)
    {
        string retained;
        try { retained = ManuscriptService.RestoreBackup(databasePath, archive); }
        catch (Exception error) when (ManuscriptService.HasInterruptedRestore(databasePath))
        {
            throw new WorkspaceStoreException(new(WorkspaceErrorCode.ReopenRequired, "恢复记录仍待处理，请重新打开工作区完成恢复或回滚。"), error);
        }
        try { return (new ManuscriptService(databasePath), retained); }
        catch (Exception error)
        {
            throw new WorkspaceStoreException(new(WorkspaceErrorCode.ReopenRequired, $"恢复已提交，请重新打开工作区。旧文件保留于 {retained}"), error);
        }
    }
    public Task SetBackupMirrorAsync(string? directory, CancellationToken ct) =>
        WriteAsync(() => { _backups.SetMirror(directory); return true; }, ct);
    public Task<string?> ReadBackupMirrorAsync(CancellationToken ct) => RunAsync(_backups.ReadMirrorDirectory, ct);
    public Task<BackupState> RunAutomaticBackupsAsync(bool atExit, CancellationToken ct) => RunAutomaticBackupsAsync(atExit, 30, ct);
    public Task<BackupState> RunAutomaticBackupsAsync(bool atExit, int dailyRetentionDays, CancellationToken ct) => WriteAsync(() =>
    {
        var status = _backups.Run(_service, DateTimeOffset.Now, atExit, dailyRetentionDays);
        return new BackupState(status.MirrorDirectory, status.LastMirror, status.WaitingForMirror, status.MirrorOverdue,
            status.LocalError, status.MirrorError, status.SettingsError);
    }, ct);
    public Task ExportOpenArchiveAsync(Stream output, CancellationToken ct) => RunAsync(() =>
    {
        _service.ExportOpenArchive(output);
        return true;
    }, ct);

    private Task<T> WriteAsync<T>(Func<T> action, CancellationToken ct) => RunAsync(() =>
    {
        RequireWritable();
        return action();
    }, ct);
    private static void RequireChapterWritable(OpenChapter chapter) { if (chapter.IsReadOnly) throw ReadOnly(); }
}
