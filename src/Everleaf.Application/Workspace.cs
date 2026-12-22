using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Everleaf.Core.Domain;

namespace Everleaf.Application;

/// <summary>
/// 无界面的单工作区、单可写章节入口。状态操作使用短锁串行化，IO 单独串行，
/// 保存时可继续编辑；切章和关闭时暂停接收编辑。没有隐式 UI 上下文或后台定时器。
/// </summary>
public sealed partial class Workspace : IAsyncDisposable
{
    private readonly IWorkspaceStore _store;
    private WorkspaceStoreInfo _storeInfo;
    private readonly IAsyncDisposable? _lifetime;
    private readonly TimeProvider _clock;
    private readonly AutosaveOptions _autosave;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly HashSet<Channel<WorkspaceSnapshot>> _watchers = [];
    private Session? _session;
    private bool _closed;
    private bool _requiresReopen;
    private bool _transitioning;
    private long _version;

    private sealed record PendingCapture(DateOnly Date, long Generation, ChapterCapture Capture);

    private sealed class Session(ChapterWorkspace stored)
    {
        public readonly string Id = EntityIds.New();
        public readonly OpenChapter Opened = stored.Chapter;
        public readonly ChapterEditor Editor = new(stored.Chapter.Content);
        public ChapterView View = new(stored.Chapter.Content.Text, 0, 0);
        public ChapterMetadata Metadata = ToMetadata(stored.Outline);
        public ChapterMetadata SavedMetadata = ToMetadata(stored.Outline);
        public long OutlineSequence = stored.Outline.Sequence;
        public long Revision = stored.Chapter.Revision;
        public BlockStatus Status = stored.Outline.State;
        public long Generation;
        public long ContentGeneration;
        public long SavedContentGeneration;
        public long LastEdit;
        public long? PendingSince;
        public long? FailedAt;
        public bool Saving;
        public WorkspaceError? Error;
        public readonly LinkedList<PendingCapture> Captures = [];
        public bool IsDirty => ContentGeneration != SavedContentGeneration || !SameMetadata(Metadata, SavedMetadata);
    }

    public Workspace(IWorkspaceStore store, TimeProvider? clock = null, AutosaveOptions? autosave = null,
        IAsyncDisposable? lifetime = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _storeInfo = store.Info;
        _lifetime = lifetime;
        _clock = clock ?? TimeProvider.System;
        _autosave = autosave ?? new();
        if (_autosave.IdleDelay <= TimeSpan.Zero || _autosave.MaximumDelay < _autosave.IdleDelay ||
            _autosave.RetryDelay < TimeSpan.Zero)
            throw new ArgumentException("自动保存窗口无效。", nameof(autosave));
    }

    public WorkspaceSnapshot Snapshot { get { lock (_sync) return SnapshotLocked(); } }

    /// <summary>每个订阅只缓存最新状态；慢订阅者不会阻塞编辑。消费方自行切回 UI 线程。</summary>
    public async IAsyncEnumerable<WorkspaceSnapshot> WatchAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateBounded<WorkspaceSnapshot>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            AllowSynchronousContinuations = false
        });
        lock (_sync)
        {
            channel.Writer.TryWrite(SnapshotLocked());
            if (_closed) channel.Writer.TryComplete();
            else _watchers.Add(channel);
        }
        try
        {
            await foreach (var state in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return state;
        }
        finally { lock (_sync) _watchers.Remove(channel); }
    }

    public WorkspaceResult<WorkspaceSnapshot> Edit(SessionToken token, EditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(command);
        lock (_sync)
        {
            if (CheckEditLocked(token) is { } error) return WorkspaceResult<WorkspaceSnapshot>.Failure(error);
            var session = _session!;
            var before = session.Editor.Content;
            try
            {
                var view = ApplyCommand(session, command);
                if (view is not null) session.View = view.Value;
                if (!ReferenceEquals(before, session.Editor.Content))
                {
                    session.Generation++;
                    session.ContentGeneration++;
                    MarkEditedLocked(session);
                    var capture = new PendingCapture(DateOnly.FromDateTime(_clock.GetLocalNow().DateTime),
                        session.ContentGeneration, session.Editor.Capture());
                    if (session.Captures.Last is { } last && last.Value.Date == capture.Date) last.Value = capture;
                    else session.Captures.AddLast(capture);
                    PublishLocked();
                }
                return WorkspaceResult<WorkspaceSnapshot>.Success(SnapshotLocked());
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return WorkspaceResult<WorkspaceSnapshot>.Failure(new(WorkspaceErrorCode.Validation, exception.Message));
            }
        }
    }

    public WorkspaceResult<WorkspaceSnapshot> UpdateMetadata(SessionToken token, ChapterMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(metadata);
        lock (_sync)
        {
            if (CheckEditLocked(token) is { } error) return WorkspaceResult<WorkspaceSnapshot>.Failure(error);
            try
            {
                CanonicalJson.ValidateText(metadata.Title);
                var title = metadata.Title.Trim();
                if (title.Length == 0 || title.IndexOfAny(['\r', '\n']) >= 0 || metadata.Beats.IsDefault)
                    throw new ArgumentException("章节标题或情节点无效。");
                if (metadata.Summary is not null) CanonicalJson.ValidateText(metadata.Summary);
                foreach (var beat in metadata.Beats) CanonicalJson.ValidateText(beat);
                var normalized = metadata with { Title = title };
                var session = _session!;
                if (!SameMetadata(session.Metadata, normalized))
                {
                    session.Metadata = normalized;
                    session.Generation++;
                    MarkEditedLocked(session);
                    if (!session.IsDirty) session.PendingSince = null;
                    PublishLocked();
                }
                return WorkspaceResult<WorkspaceSnapshot>.Success(SnapshotLocked());
            }
            catch (ArgumentException exception)
            {
                return WorkspaceResult<WorkspaceSnapshot>.Failure(new(WorkspaceErrorCode.Validation, exception.Message));
            }
        }
    }

    public Task<WorkspaceResult<WorkspaceSnapshot>> CreateBookAsync(string title, string? seriesId = null,
        CancellationToken cancellationToken = default) => NavigateAsync(
            () => _store.CreateBookAsync(title, seriesId, cancellationToken), cancellationToken);

    public Task<WorkspaceResult<WorkspaceSnapshot>> CreateChapterAsync(string documentId, string title,
        string? volumeId = null, CancellationToken cancellationToken = default) => NavigateAsync(
            () => _store.CreateChapterAsync(documentId, volumeId, title, cancellationToken), cancellationToken);

    public async Task<WorkspaceResult<WorkspaceSnapshot>> OpenChapterAsync(string documentId, string chapterId,
        CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(async () =>
        {
            lock (_sync)
            {
                // 重开同一章保留未保存稿及撤销栈，显式重载使用 ReloadChapterAsync。
                if (_session?.Opened is { } current && current.DocumentId == documentId && current.ChapterId == chapterId)
                    return true;
            }
            await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            var next = await _store.OpenChapterAsync(documentId, chapterId, cancellationToken).ConfigureAwait(false);
            lock (_sync) { _session = new(next); PublishLocked(); }
            return true;
        }, true, cancellationToken).ConfigureAwait(false);
        return StateResult(outcome.State, outcome.Error);
    }

    /// <summary>显式丢弃必须同时提供当前会话令牌；读取失败仍保留原会话。</summary>
    public async Task<WorkspaceResult<WorkspaceSnapshot>> ReloadChapterAsync(SessionToken token,
        bool discardUnsavedChanges = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        var outcome = await RunAsync(async () =>
        {
            OpenChapter opened;
            lock (_sync)
            {
                if (CheckTokenLocked(token) is { } error) throw new WorkspaceStoreException(error);
                if (_session!.IsDirty && !discardUnsavedChanges)
                    throw new WorkspaceStoreException(new(WorkspaceErrorCode.Conflict, "重载会丢弃未保存内容，必须显式选择丢弃。"));
                opened = _session.Opened;
            }
            var next = await _store.OpenChapterAsync(opened.DocumentId, opened.ChapterId, cancellationToken).ConfigureAwait(false);
            lock (_sync) { _session = new(next); PublishLocked(); }
            return true;
        }, true, cancellationToken).ConfigureAwait(false);
        return StateResult(outcome.State, outcome.Error);
    }

    public async Task<WorkspaceResult<WorkspaceSnapshot>> FlushAsync(CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(async () =>
        {
            await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, false, cancellationToken).ConfigureAwait(false);
        return StateResult(outcome.State, outcome.Error);
    }

    /// <summary>由宿主定时调用。每次至多保存一个捕获或一份章纲，手动 Flush 不受重试延迟限制。</summary>
    public async Task<WorkspaceResult<WorkspaceSnapshot>> SaveIfDueAsync(CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(async () =>
        {
            bool due;
            lock (_sync)
            {
                var session = _session;
                var now = _clock.GetTimestamp();
                due = session is { IsDirty: true } &&
                    (session.FailedAt is null || _clock.GetElapsedTime(session.FailedAt.Value, now) >= _autosave.RetryDelay) &&
                    (session.Captures.First is { } first && first.Value.Date != DateOnly.FromDateTime(_clock.GetLocalNow().DateTime) ||
                     _clock.GetElapsedTime(session.LastEdit, now) >= _autosave.IdleDelay ||
                     _clock.GetElapsedTime(session.PendingSince!.Value, now) >= _autosave.MaximumDelay);
            }
            if (due) await SaveOnceAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, false, cancellationToken).ConfigureAwait(false);
        return StateResult(outcome.State, outcome.Error);
    }

    /// <summary>创建整书导出快照。可选章节 ID 仅用于导出前检查点命名，不筛选导出范围。</summary>
    public async Task<WorkspaceResult<BookExport>> PrepareBookExportAsync(string documentId, string? checkpointChapterId = null,
        CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(async () =>
        {
            await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            return await _store.PrepareBookExportAsync(documentId, checkpointChapterId, cancellationToken).ConfigureAwait(false);
        }, true, cancellationToken).ConfigureAwait(false);
        return outcome.Error is { } error ? WorkspaceResult<BookExport>.Failure(error) : WorkspaceResult<BookExport>.Success(outcome.Value!);
    }

    public async Task<WorkspaceResult<LibraryShelf>> ReadShelfAsync(CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(() => _store.ReadShelfAsync(cancellationToken), false, cancellationToken).ConfigureAwait(false);
        return outcome.Error is { } error ? WorkspaceResult<LibraryShelf>.Failure(error) : WorkspaceResult<LibraryShelf>.Success(outcome.Value!);
    }

    public async Task<WorkspaceResult<BookOutline>> ReadOutlineAsync(string documentId, CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(() => _store.ReadOutlineAsync(documentId, cancellationToken), false, cancellationToken).ConfigureAwait(false);
        return outcome.Error is { } error ? WorkspaceResult<BookOutline>.Failure(error) : WorkspaceResult<BookOutline>.Success(outcome.Value!);
    }

    public async Task<WorkspaceResult<WorkspaceSnapshot>> TryCloseAsync(CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync(async () =>
        {
            await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            if (_lifetime is not null) await _lifetime.DisposeAsync().ConfigureAwait(false);
            lock (_sync)
            {
                _closed = true;
                _transitioning = false;
                PublishLocked();
                foreach (var watcher in _watchers) watcher.Writer.TryComplete();
                _watchers.Clear();
            }
            return true;
        }, true, cancellationToken, allowReopen: true).ConfigureAwait(false);
        return StateResult(outcome.State, outcome.Error?.Code == WorkspaceErrorCode.Closed ? null : outcome.Error);
    }

    public async ValueTask DisposeAsync()
    {
        var result = await TryCloseAsync().ConfigureAwait(false);
        if (result.Error is { } error) throw new WorkspaceCloseException(error);
    }

    private async Task<WorkspaceResult<WorkspaceSnapshot>> NavigateAsync(Func<Task<ChapterWorkspace>> open,
        CancellationToken cancellationToken)
    {
        var outcome = await RunAsync(async () =>
        {
            await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            var next = await open().ConfigureAwait(false);
            lock (_sync) { _session = new(next); PublishLocked(); }
            return true;
        }, true, cancellationToken).ConfigureAwait(false);
        return StateResult(outcome.State, outcome.Error);
    }

    private async Task FlushCoreAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_sync) if (_session is not { IsDirty: true }) return;
            cancellationToken.ThrowIfCancellationRequested();
            await SaveOnceAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SaveOnceAsync(CancellationToken cancellationToken)
    {
        Session session;
        PendingCapture? pending;
        ChapterCapture? capture;
        ChapterMetadata metadata;
        long revision;
        long outlineSequence;
        lock (_sync)
        {
            session = _session!;
            if (!session.IsDirty) return;
            pending = session.Captures.First?.Value;
            capture = pending is null ? null : session.Editor.SkipSavedTransitions(pending.Capture);
            metadata = session.Metadata;
            revision = session.Revision;
            outlineSequence = session.OutlineSequence;
            session.Saving = true;
            PublishLocked();
        }
        try
        {
            if (capture is not null)
            {
                var committed = await _store.SaveChapterAsync(session.Opened, revision, capture, pending!.Date,
                    cancellationToken).ConfigureAwait(false);
                lock (_sync)
                {
                    session.Revision = committed;
                    session.Editor.Acknowledge(capture);
                    session.SavedContentGeneration = pending.Generation;
                    // 保存期间同日的新输入可能已替换队尾，只删除确已保存的捕获。
                    if (session.Captures.First?.Value.Generation == pending.Generation) session.Captures.RemoveFirst();
                }
            }
            else
            {
                var committed = await _store.SaveOutlineAsync(session.Opened, outlineSequence, revision, metadata,
                    cancellationToken).ConfigureAwait(false);
                lock (_sync)
                {
                    session.Revision = committed.Chapter.Revision;
                    session.OutlineSequence = committed.Outline.Sequence;
                    session.SavedMetadata = ToMetadata(committed.Outline);
                    if (SameMetadata(session.Metadata, metadata)) session.Metadata = session.SavedMetadata;
                }
            }
            lock (_sync)
            {
                session.Error = null;
                session.FailedAt = null;
                if (!session.IsDirty) session.PendingSince = null;
            }
        }
        catch (Exception exception)
        {
            lock (_sync)
            {
                session.Error = exception switch
                {
                    WorkspaceStoreException failure => failure.Error,
                    OperationCanceledException => new(WorkspaceErrorCode.Cancelled, "保存已在提交前取消。"),
                    _ => new(WorkspaceErrorCode.Unexpected, exception.Message)
                };
                session.FailedAt = _clock.GetTimestamp();
            }
            throw;
        }
        finally { lock (_sync) { session.Saving = false; PublishLocked(); } }
    }

    private async Task<(T? Value, WorkspaceSnapshot State, WorkspaceError? Error)> RunAsync<T>(
        Func<Task<T>> action, bool transition, CancellationToken cancellationToken, bool allowReopen = false)
    {
        try { await _operations.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return (default, Snapshot, new(WorkspaceErrorCode.Cancelled, "操作已取消。")); }
        T? value = default;
        WorkspaceError? error = null;
        WorkspaceSnapshot state;
        try
        {
            lock (_sync)
            {
                if (_closed) error = new(WorkspaceErrorCode.Closed, "工作区已关闭。");
                else if (_requiresReopen && !allowReopen) error = new(WorkspaceErrorCode.ReopenRequired, "请关闭并重新打开工作区。");
                else if (transition) { _transitioning = true; PublishLocked(); }
            }
            if (error is null) value = await action().ConfigureAwait(false);
        }
        catch (WorkspaceStoreException exception) { error = exception.Error; }
        catch (OperationCanceledException) { error = new(WorkspaceErrorCode.Cancelled, "操作已取消；已提交的内容仍保留。"); }
        finally
        {
            lock (_sync)
            {
                if (transition && !_closed) { _transitioning = false; PublishLocked(); }
                state = SnapshotLocked();
            }
            _operations.Release();
        }
        return (value, state, error);
    }

    private WorkspaceError? CheckEditLocked(SessionToken token)
    {
        if (_closed) return new(WorkspaceErrorCode.Closed, "工作区已关闭。");
        if (_requiresReopen) return new(WorkspaceErrorCode.ReopenRequired, "请重新打开工作区。");
        if (_transitioning) return new(WorkspaceErrorCode.Busy, "正在切换或关闭工作区。");
        if (CheckTokenLocked(token) is { } error) return error;
        return _session!.Opened.IsReadOnly ? new(WorkspaceErrorCode.ReadOnly, "当前章节只读。") : null;
    }

    private WorkspaceError? CheckTokenLocked(SessionToken token)
    {
        if (_session is null) return new(WorkspaceErrorCode.NoChapter, "尚未打开章节。");
        if (_session.Id != token.SessionId) return new(WorkspaceErrorCode.StaleSession, "命令来自已替换的编辑会话。");
        return _session.Generation != token.Generation ? new(WorkspaceErrorCode.StaleGeneration, "命令基于过期的内容代次。") : null;
    }

    private static ChapterView? ApplyCommand(Session session, EditorCommand command)
    {
        void Validate(int anchor, int caret)
        {
            var text = session.View.Text;
            foreach (var position in new[] { anchor, caret })
                if (position < 0 || position > text.Length ||
                    position > 0 && position < text.Length && char.IsHighSurrogate(text[position - 1]) && char.IsLowSurrogate(text[position]))
                    throw new ArgumentException("编辑位置越界或拆开了 UTF-16 代理对。");
        }
        switch (command)
        {
            case TypeText edit:
                Validate(edit.Position, edit.Position);
                return session.Editor.Type(edit.Position, edit.Text, edit.Group);
            case ReplaceText edit:
                Validate(edit.Anchor, edit.Caret);
                return session.Editor.Replace(edit.Anchor, edit.Caret, edit.Text, edit.SplitParagraph);
            case ToggleTextStyle edit:
                Validate(edit.Anchor, edit.Caret);
                if (!Enum.IsDefined(edit.Style)) throw new ArgumentException("未知文字格式。");
                return session.Editor.ToggleStyle(edit.Anchor, edit.Caret, edit.Style);
            case SetParagraphKind edit:
                Validate(edit.Anchor, edit.Caret);
                return session.Editor.SetBlockKind(edit.Anchor, edit.Caret, edit.Kind);
            case SetParagraphAttributes edit:
                Validate(edit.Anchor, edit.Caret);
                ArgumentNullException.ThrowIfNull(edit.Attributes);
                return session.Editor.SetBlockAttributes(edit.Anchor, edit.Caret, edit.Attributes);
            case AddComment edit:
                Validate(edit.Anchor, edit.Caret);
                return session.Editor.AddComment(edit.Anchor, edit.Caret, edit.Text);
            case EditComment edit:
                Validate(edit.Anchor, edit.Caret);
                return session.Editor.EditComment(edit.Anchor, edit.Caret, edit.CommentId, edit.Text, edit.Reanchor);
            case RemoveComment edit:
                Validate(edit.Anchor, edit.Caret);
                return session.Editor.RemoveComment(edit.Anchor, edit.Caret, edit.CommentId);
            case DeleteParagraph edit:
                Validate(edit.Anchor, edit.Caret);
                return session.Editor.RemoveBlockAt(edit.Anchor, edit.Caret);
            case UndoEdit: return session.Editor.Undo();
            case RedoEdit: return session.Editor.Redo();
            default: throw new ArgumentException("未知编辑命令。", nameof(command));
        }
    }

    private void MarkEditedLocked(Session session)
    {
        session.LastEdit = _clock.GetTimestamp();
        session.PendingSince ??= session.LastEdit;
    }

    private WorkspaceSnapshot SnapshotLocked()
    {
        EditorSnapshot? editor = null;
        if (_session is { } session)
            editor = new(session.Id, session.Opened.DocumentId, session.Opened.ChapterId, session.Generation,
                session.Revision, session.Editor.Content, session.View, session.Metadata, session.Opened.IsReadOnly,
                session.IsDirty, session.Saving ? SessionSaveState.Saving : !session.IsDirty ? SessionSaveState.Saved :
                    session.Error is not null ? SessionSaveState.Failed : SessionSaveState.Pending, session.Error) { ChapterStatus = session.Status };
        return new(_version, _closed, _transitioning, editor, _storeInfo) { RequiresReopen = _requiresReopen };
    }

    private void PublishLocked()
    {
        _version++;
        var state = SnapshotLocked();
        foreach (var watcher in _watchers) watcher.Writer.TryWrite(state);
    }

    private static ChapterMetadata ToMetadata(OutlineEntry outline) => new(outline.Title, outline.Summary, outline.Beats);
    private static bool SameMetadata(ChapterMetadata first, ChapterMetadata second) =>
        first.Title == second.Title && first.Summary == second.Summary && first.Beats.SequenceEqual(second.Beats);
    private static WorkspaceResult<WorkspaceSnapshot> StateResult(WorkspaceSnapshot state, WorkspaceError? error) =>
        error is null ? WorkspaceResult<WorkspaceSnapshot>.Success(state) : WorkspaceResult<WorkspaceSnapshot>.Failure(error);
}
