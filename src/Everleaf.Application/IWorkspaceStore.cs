using Everleaf.Core.Domain;

namespace Everleaf.Application;

/// <summary>
/// 用例级持久化边界。实现保证单个方法内部的事务一致性，并映射预期失败。
/// 取消只在提交前生效；已提交必须返回提交结果，不以取消隐藏成功。
/// 接口不持有 UI 对象。注入方负责适配器本身的资源所有权。
/// </summary>
public interface IWorkspaceStore
{
    /// <summary>创建适配器时捕获的不可变启动信息；读取不得执行 IO。</summary>
    WorkspaceStoreInfo Info { get; }
    Task<ChapterWorkspace> CreateBookAsync(string title, string? seriesId, CancellationToken cancellationToken);
    Task<ChapterWorkspace> OpenChapterAsync(string documentId, string chapterId, CancellationToken cancellationToken);
    Task<ChapterWorkspace> CreateChapterAsync(string documentId, string? volumeId, string title, CancellationToken cancellationToken);
    Task<LibraryShelf> ReadShelfAsync(CancellationToken cancellationToken);
    Task<BookOutline> ReadOutlineAsync(string documentId, CancellationToken cancellationToken);
    Task<long> SaveChapterAsync(OpenChapter chapter, long expectedRevision, ChapterCapture capture,
        DateOnly date, CancellationToken cancellationToken);
    Task<ChapterWorkspace> SaveOutlineAsync(OpenChapter chapter, long expectedSequence, long expectedRevision,
        ChapterMetadata metadata, CancellationToken cancellationToken);
    Task<BookExport> PrepareBookExportAsync(string documentId, string? checkpointChapterId, CancellationToken cancellationToken);
}
