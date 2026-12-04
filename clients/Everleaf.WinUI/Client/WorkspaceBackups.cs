using Everleaf.Application;

namespace Everleaf.Client;

internal sealed class WorkspaceBackups(WorkspaceClient client)
{
    public void SetMirror(string? directory) => WorkspaceClient.Require(client.Workspace.SetBackupMirrorAsync(directory).GetAwaiter().GetResult());
    public string? ReadMirrorDirectory() => WorkspaceClient.Require(client.Workspace.ReadBackupMirrorAsync().GetAwaiter().GetResult());
    public BackupState Run(WorkspaceClient service, bool atExit = false) =>
        WorkspaceClient.Require(service.Workspace.RunAutomaticBackupsAsync(atExit).GetAwaiter().GetResult());
}
