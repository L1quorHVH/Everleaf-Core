using Everleaf.Core.Services;
using Microsoft.UI.Dispatching;

namespace Everleaf.Client;

/// <summary>把核心状态投递回窗口 Dispatcher，不在 UI 重新实现保存算法。</summary>
internal sealed class WorkspaceAutosave : IDisposable
{
    private readonly Everleaf.Application.Workspace _workspace;
    private readonly DispatcherQueue _dispatcher;
    private readonly CancellationTokenSource _cancel = new();
    private bool _disposed;
    private Exception? _operationError;
    public event Action? Changed;
    public WorkspaceAutosave(Everleaf.Application.Workspace workspace, DispatcherQueue dispatcher)
    {
        _workspace = workspace;
        _dispatcher = dispatcher;
        _ = ObserveAsync(_cancel.Token);
    }
    public bool IsDirty => _workspace.Snapshot.Editor?.IsDirty == true;
    public long Revision => _workspace.Snapshot.Editor?.Revision ?? 0;
    public SaveStatus Status => _workspace.Snapshot.Editor?.SaveState switch
    {
        null or Everleaf.Application.SessionSaveState.Saved => SaveStatus.Saved,
        Everleaf.Application.SessionSaveState.Pending => SaveStatus.Pending,
        Everleaf.Application.SessionSaveState.Saving => SaveStatus.Saving,
        _ => SaveStatus.Failed
    };
    public Exception? Error => _workspace.Snapshot.Editor?.SaveError is { } error ? new WorkspaceClientException(error) : _operationError;
    public void MarkEdited() => Changed?.Invoke();
    public void AdoptRevision(long revision)
    {
        if (revision > Revision) throw new InvalidOperationException("核心会话尚未确认目录修订。");
    }
    public async Task<bool> SaveIfDueAsync() => Result(await _workspace.SaveIfDueAsync());
    public async Task<bool> FlushAsync() => Result(await _workspace.FlushAsync());
    private bool Result(Everleaf.Application.WorkspaceResult<Everleaf.Application.WorkspaceSnapshot> result)
    {
        _operationError = result.Error is { } error ? new WorkspaceClientException(error) : null;
        return result.IsSuccess;
    }
    private async Task ObserveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var _ in _workspace.WatchAsync(cancellationToken).ConfigureAwait(false))
                if (!_dispatcher.TryEnqueue(() => { if (!_disposed) Changed?.Invoke(); })) break;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancel.Cancel();
        _cancel.Dispose();
    }
}
