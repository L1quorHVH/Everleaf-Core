using System.Collections.Immutable;
using Everleaf.Core.Domain;

namespace Everleaf.Application;

[Flags]
public enum WorkspaceCapabilities { None = 0, Library = 1, Search = 2, History = 4, Backups = 8, OpenArchive = 16, BookImport = 32, LibraryTrash = 64, ChapterRecovery = 128, Composition = 256, Creative = 512, WritingStatistics = 1024 }

public sealed record LibraryTrashItem(string DocumentId, string BookTitle, string? EntryId, string? EntryTitle, long DeletedAt, BlockKind Kind);

public interface ILibraryTrashStore
{
    Task<ImmutableArray<LibraryTrashItem>> ReadLibraryTrashAsync(CancellationToken cancellationToken);
    Task DeleteBookAsync(string documentId, CancellationToken cancellationToken);
    Task<ImmutableArray<string>> DeleteOutlineAsync(string documentId, string entryId, BlockKind kind, long expectedSequence,
        CancellationToken cancellationToken);
    Task RestoreLibraryItemAsync(LibraryTrashItem item, CancellationToken cancellationToken);
}

public sealed record ImportedChapter(string Title, ImmutableArray<string> Paragraphs)
{
    public string? Volume { get; init; }
    public bool StartsVolume { get; init; }
}

/// <summary>在单个事务内创建新作品及全部章节，返回新作品 ID，保留当前编辑会话。</summary>
public interface IBookImportStore
{
    Task<string> ImportBookAsync(string title, ImmutableArray<ImportedChapter> chapters, CancellationToken cancellationToken);
}

public sealed record BackupState(string? MirrorDirectory, DateTimeOffset? LastMirror, bool WaitingForMirror,
    bool MirrorOverdue, string? LocalError, string? MirrorError, string? SettingsError);
public sealed record BackupRestore(string RetainedDirectory, WorkspaceStoreInfo StoreInfo);

/// <summary>可选的业务能力端口。精简存储可以只实现 IWorkspaceStore。</summary>
public interface ILibraryWorkspaceStore
{
    Task<SeriesEntry> CreateSeriesAsync(string name, CancellationToken cancellationToken);
    Task EditBookAsync(string documentId, string title, string? seriesId, CancellationToken cancellationToken);
    Task<BlockSnapshot> CreateVolumeAsync(string documentId, string title, CancellationToken cancellationToken);
    Task<BlockSnapshot> EditOutlineAsync(string documentId, string entryId, long expectedSequence,
        ChapterMetadata metadata, long? expectedChapterRevision, CancellationToken cancellationToken);
}

public interface ISearchWorkspaceStore
{
    Task<SearchResults> SearchAsync(string documentId, string query, string? chapterId, int limit, CancellationToken cancellationToken);
    Task<BookProgress> ReadProgressAsync(string documentId, DateOnly date, CancellationToken cancellationToken);
}

public sealed record RestoredChapter(string ChapterId, ImmutableDictionary<string, string> CommentIds);
public interface IChapterRecoveryStore
{
    Task<RestoredChapter> CopyVersionChapterAsync(string documentId, string chapterId, string versionId, string title,
        CancellationToken cancellationToken);
}

public interface IHistoryWorkspaceStore
{
    Task<ManuscriptVersion> CreateNamedVersionAsync(string documentId, string label, string? note, CancellationToken cancellationToken);
    Task<ImmutableArray<ManuscriptVersion>> ReadVersionsAsync(string documentId, int offset, int limit, CancellationToken cancellationToken);
    Task<HistoricalManuscript> ReadVersionAsync(string documentId, string versionId, CancellationToken cancellationToken);
    Task<ImmutableArray<BlockSnapshot>> ReadCurrentAsync(string documentId, CancellationToken cancellationToken);
    Task<ManuscriptVersion?> CreateMilestoneAsync(OpenChapter chapter, Milestone cause, CancellationToken cancellationToken);
    Task<ChapterCompletion> MarkChapterDoneAsync(OpenChapter chapter, long expectedRevision, CancellationToken cancellationToken);
    Task<ImmutableArray<TrashEntry>> ReadTrashAsync(string documentId, CancellationToken cancellationToken);
    Task<BlockSnapshot> RestoreBlockAsync(string documentId, string blockId, long expectedSequence, CancellationToken cancellationToken);
}

public interface IBackupWorkspaceStore
{
    Task CreateBackupAsync(string destination, CancellationToken cancellationToken);
    /// <summary>成功表示新库已校验并接管；失败时必须回滚或明确报告需要重新打开。</summary>
    Task<BackupRestore> RestoreBackupAsync(string archive, CancellationToken cancellationToken);
    Task SetBackupMirrorAsync(string? directory, CancellationToken cancellationToken);
    Task<BackupState> RunAutomaticBackupsAsync(bool atExit, CancellationToken cancellationToken);
    Task<BackupState> RunAutomaticBackupsAsync(bool atExit, int dailyRetentionDays, CancellationToken cancellationToken) =>
        dailyRetentionDays == 30 ? RunAutomaticBackupsAsync(atExit, cancellationToken) :
            throw new NotSupportedException("当前适配器不支持自定义日快照周期。");
    Task<string?> ReadBackupMirrorAsync(CancellationToken cancellationToken);
}

public interface IArchiveWorkspaceStore
{
    Task ExportOpenArchiveAsync(Stream output, CancellationToken cancellationToken);
}
