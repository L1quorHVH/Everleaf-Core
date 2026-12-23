using System.Collections.Immutable;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.Data.Sqlite;

namespace Everleaf.Storage.Sqlite;

/// <summary>SQLite 用例适配器。应用层只依赖 IWorkspaceStore，具体驱动留在本程序集。</summary>
public sealed partial class SqliteWorkspaceStore : IWorkspaceStore, ICreativeStore, IWritingStatisticsStore, ICompositionStore, ILibraryWorkspaceStore,
    ISearchWorkspaceStore, IHistoryWorkspaceStore, IChapterRecoveryStore, IBackupWorkspaceStore, IArchiveWorkspaceStore, IBookImportStore, ILibraryTrashStore
{
    private readonly string _databasePath;
    private ManuscriptService _service;
    private readonly Everleaf.Core.Services.AutomaticBackups _backups;
    public WorkspaceStoreInfo Info => new(_service.IsReadOnly, _service.StartupWarnings)
    {
        DatabaseSchemaVersion = _service.DatabaseSchemaVersion
    };
    public SqliteWorkspaceStore(string databasePath) : this(Path.GetFullPath(databasePath), new ManuscriptService(databasePath)) { }

    private SqliteWorkspaceStore(string databasePath, ManuscriptService service)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _service = service;
        _backups = new(Path.GetDirectoryName(_databasePath)!);
    }

    public static Task<SqliteWorkspaceStore> OpenAsync(string databasePath, CancellationToken cancellationToken = default) =>
        RunAsync(() => new SqliteWorkspaceStore(databasePath), cancellationToken);

    public Task<ImmutableArray<LibraryTrashItem>> ReadLibraryTrashAsync(CancellationToken cancellationToken) =>
        RunAsync(_service.ReadLibraryTrash, cancellationToken);

    public Task DeleteBookAsync(string documentId, CancellationToken cancellationToken) =>
        RunAsync(() => { RequireWritable(); _service.DeleteBook(documentId); return true; }, cancellationToken);

    public Task<ImmutableArray<string>> DeleteOutlineAsync(string documentId, string entryId, BlockKind kind, long expectedSequence,
        CancellationToken cancellationToken) =>
        RunAsync(() => { RequireWritable(); return _service.DeleteOutline(documentId, entryId, kind, expectedSequence); }, cancellationToken);

    public Task RestoreLibraryItemAsync(LibraryTrashItem item, CancellationToken cancellationToken) =>
        RunAsync(() => { RequireWritable(); _service.RestoreLibraryItem(item); return true; }, cancellationToken);

    public Task<string> ImportBookAsync(string title, ImmutableArray<ImportedChapter> chapters, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            RequireWritable();
            return _service.ImportBook(title, chapters);
        }, cancellationToken);

    public Task<ChapterWorkspace> CreateBookAsync(string title, string? seriesId, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            RequireWritable();
            return _service.CreateBookWorkspace(title, seriesId);
        }, cancellationToken);

    public Task<ChapterWorkspace> OpenChapterAsync(string documentId, string chapterId, CancellationToken cancellationToken) =>
        RunAsync(() => _service.OpenChapterWorkspace(documentId, chapterId), cancellationToken);

    public Task<ChapterWorkspace> CreateChapterAsync(string documentId, string? volumeId, string title,
        CancellationToken cancellationToken) => RunAsync(() =>
        {
            RequireWritable();
            return _service.CreateChapterWorkspace(documentId, volumeId, title);
        }, cancellationToken);

    public Task<LibraryShelf> ReadShelfAsync(CancellationToken cancellationToken) => RunAsync(_service.ReadShelf, cancellationToken);
    public Task<BookOutline> ReadOutlineAsync(string documentId, CancellationToken cancellationToken) =>
        RunAsync(() => _service.ReadOutline(documentId), cancellationToken);

    public Task<long> SaveChapterAsync(OpenChapter chapter, long expectedRevision, ChapterCapture capture,
        DateOnly date, CancellationToken cancellationToken) => RunAsync(() =>
        {
            RequireWritable();
            if (chapter.IsReadOnly) throw ReadOnly();
            return _service.SaveChapter(chapter, expectedRevision, capture, date);
        }, cancellationToken);

    public Task<ChapterWorkspace> SaveOutlineAsync(OpenChapter chapter, long expectedSequence, long expectedRevision,
        ChapterMetadata metadata, CancellationToken cancellationToken) => RunAsync(() =>
        {
            RequireWritable();
            if (chapter.IsReadOnly) throw ReadOnly();
            return _service.SaveChapterOutline(chapter.DocumentId, chapter.ChapterId, expectedSequence,
                expectedRevision, metadata.Title, metadata.Summary, metadata.Beats);
        }, cancellationToken);

    public Task<BookExport> PrepareBookExportAsync(string documentId, string? checkpointChapterId, CancellationToken cancellationToken) =>
        RunAsync(() => _service.PrepareBookExport(documentId, checkpointChapterId), cancellationToken);

    private void RequireWritable() { if (_service.IsReadOnly) throw ReadOnly(); }
    private static WorkspaceStoreException ReadOnly() => new(new(WorkspaceErrorCode.ReadOnly, "数据库或章节只读。"));

    internal static Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken) => Task.Run(() =>
    {
        // 令牌只用于排队/启动，SQL 一旦开始，不以取消隐藏已提交结果。
        try { return action(); }
        catch (WorkspaceStoreException) { throw; }
        catch (Exception exception) when (MapError(exception) is not null)
        {
            throw new WorkspaceStoreException(new(MapError(exception)!.Value, exception.Message), exception);
        }
    }, cancellationToken);

    private static WorkspaceErrorCode? MapError(Exception exception) => exception switch
    {
        StaleBlockException => WorkspaceErrorCode.Conflict,
        SqliteException sqlite when sqlite.SqliteErrorCode is 5 or 6 => WorkspaceErrorCode.Busy,
        SqliteException sqlite when sqlite.SqliteErrorCode is 8 => WorkspaceErrorCode.ReadOnly,
        SqliteException sqlite when sqlite.SqliteErrorCode is 11 or 26 => WorkspaceErrorCode.InvalidData,
        SqliteException => WorkspaceErrorCode.Io,
        NotSupportedException => WorkspaceErrorCode.UnsupportedFormat,
        KeyNotFoundException => WorkspaceErrorCode.NotFound,
        System.Text.Json.JsonException => WorkspaceErrorCode.InvalidData,
        InvalidDataException => WorkspaceErrorCode.InvalidData,
        IOException or UnauthorizedAccessException => WorkspaceErrorCode.Io,
        ArgumentException or InvalidOperationException => WorkspaceErrorCode.Validation,
        _ => null
    };
}
