using System.Collections.Immutable;
using Everleaf.Core.Domain;

namespace Everleaf.Application;

public enum WorkspaceErrorCode
{
    Closed, Busy, NoChapter, ReadOnly, StaleSession, StaleGeneration,
    Validation, Conflict, NotFound, Io, UnsupportedFormat, InvalidData, Cancelled, Unexpected, UnsupportedCapability, ReopenRequired
}

/// <param name="Diagnostic">诊断文本；客户端应根据 Code 本地化，不匹配此文本判断业务分支。</param>
public sealed record WorkspaceError(WorkspaceErrorCode Code, string Diagnostic);

public sealed class WorkspaceResult<T>
{
    private WorkspaceResult(T? value, WorkspaceError? error) { Value = value; Error = error; }
    public T? Value { get; }
    public WorkspaceError? Error { get; }
    public bool IsSuccess => Error is null;
    public static WorkspaceResult<T> Success(T value) => new(value, null);
    public static WorkspaceResult<T> Failure(WorkspaceError error) => new(default, error);
}

public enum SessionSaveState { Saved, Pending, Saving, Failed }

public sealed record ChapterMetadata(string Title, string? Summary, ImmutableArray<string> Beats);
public sealed record SessionToken(string SessionId, long Generation);

public sealed record EditorSnapshot(
    string SessionId, string DocumentId, string ChapterId, long Generation, long Revision,
    ChapterContent Content, ChapterView View, ChapterMetadata Metadata, bool IsReadOnly,
    bool IsDirty, SessionSaveState SaveState, WorkspaceError? SaveError)
{
    public SessionToken Token => new(SessionId, Generation);
    public BlockStatus ChapterStatus { get; init; } = BlockStatus.Draft;
}

public sealed record WorkspaceStoreInfo(bool IsReadOnly, ImmutableArray<string> StartupWarnings)
{
    public int DatabaseSchemaVersion { get; init; } = ManuscriptFormats.DatabaseSchema;
}
public sealed record WorkspaceSnapshot(long Version, bool IsClosed, bool IsTransitioning, EditorSnapshot? Editor,
    WorkspaceStoreInfo StoreInfo)
{
    public bool RequiresReopen { get; init; }
}

public sealed record AutosaveOptions
{
    public TimeSpan IdleDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaximumDelay { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>适配器将预期的持久化失败映射为此异常，保留内部异常供诊断。</summary>
public sealed class WorkspaceStoreException(WorkspaceError error, Exception? innerException = null)
    : Exception(error.Diagnostic, innerException)
{
    public WorkspaceError Error { get; } = error;
}

/// <summary>Dispose 无法安全保存时会失败，工作区仍保持打开，不会静默丢弃稿件。</summary>
public sealed class WorkspaceCloseException(WorkspaceError error) : Exception(error.Diagnostic)
{
    public WorkspaceError Error { get; } = error;
}
