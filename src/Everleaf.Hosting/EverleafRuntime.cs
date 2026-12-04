using Everleaf.Application;
using Everleaf.Storage.Sqlite;

namespace Everleaf.Hosting;

public sealed record EverleafOptions(string DatabasePath)
{
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    public AutosaveOptions Autosave { get; init; } = new();
}
public sealed record RecoveredWorkspace(Workspace Workspace, string RetainedDirectory);

/// <summary>默认 SQLite 组合入口。显式指定数据路径；不替客户端决定平台目录。</summary>
public static class EverleafRuntime
{
    public static async Task<WorkspaceResult<Workspace>> OpenAsync(EverleafOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        SqliteWorkspaceLease? lease = null;
        try
        {
            ValidateOptions(options);
            lease = await SqliteWorkspaceLease.AcquireAsync(options.DatabasePath, cancellationToken).ConfigureAwait(false);
            var store = await SqliteWorkspaceStore.OpenAsync(options.DatabasePath, cancellationToken).ConfigureAwait(false);
            var workspace = new Workspace(store, options.Clock, options.Autosave, lease);
            lease = null; // 所有权交给工作区，保存失败时不会释放租约。
            return WorkspaceResult<Workspace>.Success(workspace);
        }
        catch (WorkspaceStoreException exception) { return WorkspaceResult<Workspace>.Failure(exception.Error); }
        catch (ArgumentException exception) { return WorkspaceResult<Workspace>.Failure(new(WorkspaceErrorCode.Validation, exception.Message)); }
        catch (OperationCanceledException) { return WorkspaceResult<Workspace>.Failure(new(WorkspaceErrorCode.Cancelled, "工作区打开已取消。")); }
        finally { if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false); }
    }

    /// <summary>显式恢复无法正常打开的数据库，保留旧文件并直接返回持有租约的新工作区。</summary>
    public static async Task<WorkspaceResult<RecoveredWorkspace>> RecoverAsync(EverleafOptions options, string archive,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        SqliteWorkspaceLease? lease = null;
        try
        {
            ValidateOptions(options);
            ArgumentException.ThrowIfNullOrWhiteSpace(archive);
            lease = await SqliteWorkspaceLease.AcquireAsync(options.DatabasePath, cancellationToken).ConfigureAwait(false);
            var recovered = await SqliteWorkspaceStore.RecoverAsync(options.DatabasePath, archive, cancellationToken).ConfigureAwait(false);
            var workspace = new Workspace(recovered.Store, options.Clock, options.Autosave, lease);
            lease = null;
            return WorkspaceResult<RecoveredWorkspace>.Success(new(workspace, recovered.RetainedDirectory));
        }
        catch (WorkspaceStoreException error) { return WorkspaceResult<RecoveredWorkspace>.Failure(error.Error); }
        catch (ArgumentException error) { return WorkspaceResult<RecoveredWorkspace>.Failure(new(WorkspaceErrorCode.Validation, error.Message)); }
        catch (OperationCanceledException) { return WorkspaceResult<RecoveredWorkspace>.Failure(new(WorkspaceErrorCode.Cancelled, "恢复已在启动前取消。")); }
        finally { if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false); }
    }

    private static void ValidateOptions(EverleafOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DatabasePath);
        ArgumentNullException.ThrowIfNull(options.Clock);
        ArgumentNullException.ThrowIfNull(options.Autosave);
        if (options.Autosave.IdleDelay <= TimeSpan.Zero || options.Autosave.MaximumDelay < options.Autosave.IdleDelay ||
            options.Autosave.RetryDelay < TimeSpan.Zero)
            throw new ArgumentException("自动保存窗口无效。", nameof(options));
    }
}
