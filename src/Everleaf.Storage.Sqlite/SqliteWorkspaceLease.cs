using Everleaf.Application;

namespace Everleaf.Storage.Sqlite;

/// <summary>工作区目录级会话租约，与旧 WinUI 的 session.lock 约定兼容。</summary>
public sealed class SqliteWorkspaceLease : IAsyncDisposable
{
    private FileStream? _stream;
    private SqliteWorkspaceLease(FileStream stream) => _stream = stream;

    public static Task<SqliteWorkspaceLease> AcquireAsync(string databasePath, CancellationToken cancellationToken = default) =>
        SqliteWorkspaceStore.RunAsync(() =>
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
            Directory.CreateDirectory(directory);
            try
            {
                return new SqliteWorkspaceLease(new FileStream(Path.Combine(directory, "session.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33)
            {
                throw new WorkspaceStoreException(new(WorkspaceErrorCode.Busy, "工作区目录已被其他会话占用，无法再次打开。"), error);
            }
        }, cancellationToken);

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _stream, null)?.Dispose();
        return ValueTask.CompletedTask;
    }
}
