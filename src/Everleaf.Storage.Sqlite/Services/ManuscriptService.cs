using System.Collections.Immutable;
using Everleaf.Core.Domain;
using Everleaf.Core.Storage;
using Everleaf.Application;

namespace Everleaf.Core.Services;

/// <summary>
/// 应用层入口。同步核心 API 供后台调用，UI 传不可变快照并等待事务结果。
/// </summary>
public sealed class ManuscriptService
{
    private readonly ManuscriptStore _store;
    public bool IsReadOnly => _store.IsReadOnly;
    public int DatabaseSchemaVersion => _store.DatabaseVersion;
    public ImmutableArray<string> StartupWarnings => _store.StartupWarnings;
    public ManuscriptService(string databasePath) => _store = new(databasePath);
    internal ImmutableArray<LibraryTrashItem> ReadLibraryTrash() => _store.ReadLibraryTrash();
    internal CompositionResult Arrange(OpenChapter chapter, long revision, ChapterChange change) =>
        _store.Arrange(chapter, revision, change);
    internal void SetBookDetails(string doc, BookDetails details) => _store.SetBookDetails(doc, details);
    internal void DeleteBook(string doc) => _store.DeleteBook(doc);
    internal ImmutableArray<string> DeleteOutline(string doc, string entry, BlockKind kind, long sequence) =>
        _store.DeleteOutline(doc, entry, kind, sequence);
    internal void RestoreLibraryItem(LibraryTrashItem item) => _store.RestoreLibraryItem(item);
    internal string ImportBook(string title, ImmutableArray<ImportedChapter> chapters) =>
        _store.ImportBook(title, chapters);
    public DocumentInfo CreateDocument(string title) => _store.CreateDocument(title);
    public BlockSnapshot AddBlock(string documentId, string? parentId, string order, BlockDraft draft) => _store.Insert(documentId, parentId, order, draft);
    public BlockSnapshot UpdateBlock(string documentId, string blockId, long expectedSequence, BlockDraft draft) => _store.Update(documentId, blockId, expectedSequence, draft);
    public BlockSnapshot MoveBlock(string documentId, string blockId, long expectedSequence, string? parentId, string order) => _store.Move(documentId, blockId, expectedSequence, parentId, order);
    public BlockSnapshot DeleteBlock(string documentId, string blockId, long expectedSequence) => _store.SoftDelete(documentId, blockId, expectedSequence);
    public ImmutableArray<BlockSnapshot> ReadCurrent(string documentId, bool includeDeleted = false) => _store.ReadCurrent(documentId, includeDeleted);
    public ImmutableArray<BlockSnapshot> ReadAt(string documentId, long sequence, bool includeDeleted = false) => _store.ReadAt(documentId, sequence, includeDeleted);
    public ImmutableArray<OperationInfo> ReadOperations(string documentId) => _store.ReadOperations(documentId);
    public OpenChapter OpenFirstChapter() => _store.OpenFirstChapter();
    public long SaveChapter(OpenChapter chapter, long expectedRevision, ChapterCapture capture, DateOnly? date = null) =>
        _store.SaveChapter(chapter, expectedRevision, capture, date ?? DateOnly.FromDateTime(DateTime.Today));
    public LibraryShelf ReadShelf() => _store.ReadShelf();
    public BookOutline ReadOutline(string doc) => _store.ReadOutline(doc);
    public OpenChapter OpenChapter(string doc, string id) => _store.OpenChapter(doc, id);
    public ChapterWorkspace OpenChapterWorkspace(string doc, string id) => _store.OpenChapterWorkspace(doc, id);
    public ChapterWorkspace SaveChapterOutline(string doc, string id, long sequence, long revision,
        string title, string? summary, ImmutableArray<string> beats) =>
        _store.SaveChapterOutline(doc, id, sequence, revision, title, summary, beats);
    public OpenChapter CreateBook(string title, string? seriesId) => _store.CreateBook(title, seriesId);
    public ChapterWorkspace CreateBookWorkspace(string title, string? seriesId) => _store.CreateBookWorkspace(title, seriesId);
    public ChapterWorkspace CreateChapterWorkspace(string doc, string? volume, string title) => _store.CreateChapterWorkspace(doc, volume, title);
    public SeriesEntry CreateSeries(string name) => _store.CreateSeries(name);
    public void EditBook(string id, string title, string? seriesId) => _store.EditBook(id, title, seriesId);
    public BlockSnapshot CreateOutlineEntry(string doc, string? volume, BlockKind kind, string title) => _store.CreateOutlineEntry(doc, volume, kind, title);
    public BlockSnapshot EditOutlineEntry(string doc, string id, long sequence, string title, string? summary,
        ImmutableArray<string> beats, long? expectedChapterRevision = null) =>
        _store.EditOutlineEntry(doc, id, sequence, title, summary, beats, expectedChapterRevision);
    internal ImmutableArray<CreativeCard> ReadCards(string doc) => _store.ReadCards(doc);
    internal CreativeCard SaveCard(CreativeCard card) => _store.SaveCard(card);
    internal ImmutableDictionary<string,long> ReadChapterCounts(string doc) => _store.ReadChapterCounts(doc);
    internal ImmutableArray<DailyWriting> ReadWriting(string? doc, DateOnly start, DateOnly end) => _store.ReadWriting(doc, start, end);
    public BookProgress ReadProgress(string doc, DateOnly date) => _store.ReadProgress(doc, date);
    public SearchResults Search(string doc, string query, string? chapter = null, int limit = 100) => _store.Search(doc, query, chapter, limit);
    public ManuscriptVersion CreateNamedVersion(string doc, string label, string? note = null) => _store.CreateNamedVersion(doc, label, note);
    public ImmutableArray<ManuscriptVersion> ReadVersions(string doc, int offset = 0, int limit = 80) => _store.ReadVersions(doc, offset, limit);
    internal RestoredChapter CopyVersionChapter(string doc, string chapter, string version, string title) =>
        _store.CopyVersionChapter(doc, chapter, version, title);
    public HistoricalManuscript ReadVersionContent(string doc, string versionId) => _store.ReadVersionContent(doc, versionId);
    public ManuscriptVersion? CreateMilestone(string doc, string chapter, Milestone cause) => _store.CreateMilestone(doc, chapter, cause, DateTimeOffset.Now);
    public ManuscriptVersion? MarkChapterDone(string doc, string chapter, long expectedRevision) => _store.MarkChapterDone(doc, chapter, expectedRevision);
    public ChapterCompletion MarkChapterDoneWorkspace(string doc, string chapter, long expectedRevision) => _store.MarkChapterDoneWorkspace(doc, chapter, expectedRevision);
    public ImmutableArray<TrashEntry> ReadTrash(string doc) => _store.ReadTrash(doc);
    public BlockSnapshot RestoreBlock(string doc, string id, long expectedSequence) => _store.RestoreBlock(doc, id, expectedSequence, DateTimeOffset.Now);
    public BookExport PrepareBookExport(string doc, string? chapter = null) => _store.ReadExport(doc, chapter);
    public void ExportOpenArchive(Stream output) => _store.WriteOpenArchive(output);
    public void CreateBackup(string destination) => _store.CreateBackup(destination);
    public static string RestoreBackup(string databasePath, string backupPath) => ManuscriptStore.RestoreBackup(databasePath, backupPath);
    public static bool HasInterruptedRestore(string databasePath) => ManuscriptStore.HasInterruptedRestore(databasePath);
}
