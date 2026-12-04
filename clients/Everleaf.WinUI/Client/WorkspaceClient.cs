using System.Collections.Immutable;
using Everleaf.Application;
using Everleaf.Application.Export;
using Everleaf.Core.Domain;
using Everleaf.Core.Export;
using Everleaf.Export.Docx;
using Everleaf.Hosting;

namespace Everleaf.Client;

/// <summary>旧窗口事件到异步核心的过渡适配。同步方法由窗口的后台 Task 调用，不拥有业务规则。</summary>
internal sealed class WorkspaceClient : IDisposable
{
    public Everleaf.Application.Workspace Workspace { get; }
    private readonly ExportCatalog _exports = new([new TextManuscriptExporter(), new DocxManuscriptExporter()]);
    private WorkspaceClient(Everleaf.Application.Workspace workspace) => Workspace = workspace;
    public static WorkspaceClient Open(string databasePath) => new(Require(EverleafRuntime.OpenAsync(new(databasePath)).GetAwaiter().GetResult()));
    public static (WorkspaceClient Client, string RetainedDirectory) Recover(string databasePath, string archive)
    {
        var recovered = Require(EverleafRuntime.RecoverAsync(new(databasePath), archive).GetAwaiter().GetResult());
        return (new(recovered.Workspace), recovered.RetainedDirectory);
    }
    public bool IsReadOnly => Workspace.Snapshot.StoreInfo.IsReadOnly;
    public bool RequiresReopen => Workspace.Snapshot.RequiresReopen;
    public ImmutableArray<string> StartupWarnings => Workspace.Snapshot.StoreInfo.StartupWarnings;
    public LibraryShelf ReadShelf() => Require(Workspace.ReadShelfAsync().GetAwaiter().GetResult());
    public BookOutline ReadOutline(string documentId) => Require(Workspace.ReadOutlineAsync(documentId).GetAwaiter().GetResult());
    public OpenChapter OpenChapter(string documentId, string chapterId) => ToOpen(Require(Workspace.OpenChapterAsync(documentId, chapterId).GetAwaiter().GetResult()));
    public OpenChapter CreateBook(string title, string? series) => ToOpen(Require(Workspace.CreateBookAsync(title, series).GetAwaiter().GetResult()));
    public SeriesEntry CreateSeries(string name) => Require(Workspace.CreateSeriesAsync(name).GetAwaiter().GetResult());
    public void EditBook(string documentId, string title, string? series) => Require(Workspace.EditBookAsync(documentId, title, series).GetAwaiter().GetResult());
    public OutlineEntry CreateOutlineEntry(string documentId, string? volume, BlockKind kind, string title)
    {
        if (kind == BlockKind.Volume)
        {
            var created = Require(Workspace.CreateVolumeAsync(documentId, title).GetAwaiter().GetResult());
            return new(created.Id, created.ParentId, created.Kind, created.Body.Plain, created.Sequence, created.Summary, []) { State = created.State };
        }
        if (kind != BlockKind.Chapter) throw new ArgumentException("目录仅支持卷和章。");
        var opened = Require(Workspace.CreateChapterAsync(documentId, title, volume).GetAwaiter().GetResult()).Editor!;
        return ReadOutline(documentId).Entries.Single(item => item.Id == opened.ChapterId);
    }
    public BlockSnapshot EditOutlineEntry(string documentId, string id, long sequence, string title, string? summary,
        ImmutableArray<string> beats, long? expectedChapterRevision = null)
    {
        if (expectedChapterRevision is { } expected && Workspace.Snapshot.Editor is { } editor && editor.ChapterId == id && editor.Revision != expected)
            throw new InvalidOperationException("章节修订号已改变，请重试目录操作。");
        return Require(Workspace.EditOutlineAsync(documentId, id, sequence, new(title, summary, beats)).GetAwaiter().GetResult());
    }
    public BookProgress ReadProgress(string documentId, DateOnly date) => Require(Workspace.ReadProgressAsync(documentId, date).GetAwaiter().GetResult());
    public SearchResults Search(string documentId, string query, string? chapterId = null, int limit = 100) =>
        Require(Workspace.SearchAsync(documentId, query, chapterId, limit).GetAwaiter().GetResult());
    public ManuscriptVersion CreateNamedVersion(string documentId, string label, string? note = null) =>
        Require(Workspace.CreateNamedVersionAsync(documentId, label, note).GetAwaiter().GetResult());
    public ImmutableArray<ManuscriptVersion> ReadVersions(string documentId, int offset = 0, int limit = 80) =>
        Require(Workspace.ReadVersionsAsync(documentId, offset, limit).GetAwaiter().GetResult());
    public HistoricalManuscript ReadVersionContent(string documentId, string id) => Require(Workspace.ReadVersionAsync(documentId, id).GetAwaiter().GetResult());
    public ImmutableArray<ChangedBlock> CompareVersion(string documentId, string id) => Require(Workspace.CompareVersionAsync(documentId, id).GetAwaiter().GetResult());
    public ManuscriptVersion? CreateMilestone(string documentId, string chapterId, Milestone cause) =>
        Require(Workspace.CreateMilestoneAsync(Current(documentId, chapterId).Token, cause).GetAwaiter().GetResult());
    public ManuscriptVersion? MarkChapterDone(string documentId, string chapterId, long revision)
    {
        var editor = Current(documentId, chapterId);
        if (editor.Revision != revision) throw new InvalidOperationException("章节已改变，请重试完成标记。");
        return Require(Workspace.MarkChapterDoneAsync(editor.Token).GetAwaiter().GetResult()).Version;
    }
    public ImmutableArray<TrashEntry> ReadTrash(string documentId) => Require(Workspace.ReadTrashAsync(documentId).GetAwaiter().GetResult());
    public BlockSnapshot RestoreBlock(string documentId, string id, long sequence) => Require(Workspace.RestoreBlockAsync(documentId, id, sequence).GetAwaiter().GetResult());
    public BookExport PrepareBookExport(string documentId, string? checkpointChapterId = null) =>
        Require(Workspace.PrepareBookExportAsync(documentId, checkpointChapterId).GetAwaiter().GetResult());
    public void ExportOpenArchive(Stream output) => Require(Workspace.ExportOpenArchiveAsync(output).GetAwaiter().GetResult());
    public void CreateBackup(string destination) => Require(Workspace.CreateBackupAsync(destination).GetAwaiter().GetResult());
    public string RestoreBackup(string archive) => Require(Workspace.RestoreBackupAsync(archive).GetAwaiter().GetResult()).RetainedDirectory;
    public void WriteExport(BookExport snapshot, StylePack? style, Stream output)
    {
        var request = new ExportRequest(style is null ? "everleaf.txt" : "everleaf.docx");
        if (style is not null) request = request with { Options = ImmutableDictionary<string, string>.Empty.Add("style", style.Name) };
        var plan = Require(_exports.Prepare(snapshot, request));
        Require(plan.WriteAsync(output).GetAwaiter().GetResult());
    }
    public static bool HasInterruptedRestore(string databasePath) => Everleaf.Core.Services.ManuscriptService.HasInterruptedRestore(databasePath);
    public void Dispose() => Workspace.DisposeAsync().AsTask().GetAwaiter().GetResult();
    internal static T Require<T>(WorkspaceResult<T> result) => result.IsSuccess ? result.Value! : throw new WorkspaceClientException(result.Error!);
    private EditorSnapshot Current(string documentId, string chapterId) => Workspace.Snapshot.Editor is { } editor &&
        editor.DocumentId == documentId && editor.ChapterId == chapterId ? editor : throw new InvalidOperationException("当前章节会话已改变。");
    private static OpenChapter ToOpen(WorkspaceSnapshot snapshot)
    {
        var editor = snapshot.Editor!;
        return new(editor.DocumentId, editor.ChapterId, editor.Metadata.Title, editor.Revision, editor.Content, editor.IsReadOnly);
    }
}

internal sealed class WorkspaceClientException(WorkspaceError error) : InvalidOperationException(error.Diagnostic)
{
    public WorkspaceError Error { get; } = error;
}
