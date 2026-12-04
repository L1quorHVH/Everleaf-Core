using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Everleaf.Hosting;
using Everleaf.Storage.Sqlite;
using Microsoft.Data.Sqlite;

if (args is ["--hold-workspace", var heldPath])
{
    var opened = await EverleafRuntime.OpenAsync(new(heldPath));
    if (!opened.IsSuccess) throw new InvalidOperationException(opened.Error!.ToString());
    await using var held = opened.Value!;
    Console.WriteLine("ready");
    Console.ReadLine();
    return;
}

var assertions = 0;
var scenarios = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    assertions++;
}
T Require<T>(WorkspaceResult<T> result)
{
    Check(result.IsSuccess, $"意外错误：{result.Error}");
    return result.Value!;
}
void Error<T>(WorkspaceResult<T> result, WorkspaceErrorCode code) =>
    Check(result.Error?.Code == code, $"预期 {code}，实际 {result.Error}");
async Task Scenario(string name, Func<Task> action)
{
    await action().WaitAsync(TimeSpan.FromSeconds(30));
    scenarios++;
    Console.WriteLine($"PASS: {name}");
}
static string Database() => Path.GetFullPath(Path.Combine("artifacts", "workspace-checks", EntityIds.New(), "workspace", "data.db"));
static EditorSnapshot Editor(Workspace workspace) => workspace.Snapshot.Editor!;
void Type(Workspace workspace, string value)
{
    var current = Editor(workspace);
    Require(workspace.Edit(current.Token, new ReplaceText(current.Content.Text.Length, current.Content.Text.Length, value)));
}
static void Sql(string database, string sql)
{
    using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
}

await Scenario("系列、作品、卷章、章纲与检索通过统一入口完成", async () =>
{
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(Database())));
    Check(workspace.Capabilities == (WorkspaceCapabilities.Library | WorkspaceCapabilities.Search | WorkspaceCapabilities.History |
        WorkspaceCapabilities.Backups | WorkspaceCapabilities.OpenArchive), "默认适配器公开完整业务能力");
    var series = Require(await workspace.CreateSeriesAsync("系列甲"));
    var first = Require(await workspace.CreateBookAsync("作品甲", series.Id)).Editor!;
    var volume = Require(await workspace.CreateVolumeAsync(first.DocumentId, "上卷"));
    var second = Require(await workspace.CreateChapterAsync(first.DocumentId, "第二章", volume.Id)).Editor!;
    Require(await workspace.EditOutlineAsync(first.DocumentId, volume.Id, volume.Sequence, new("卷一", "卷摘要", [])));
    Type(workspace, "待保存的独特正文");
    Require(workspace.UpdateMetadata(Editor(workspace).Token, new("第二章", "章摘要", ["起承转合"])));
    var search = Require(await workspace.SearchAsync(first.DocumentId, "独特"));
    Check(search.Body.Length == 1 && !Editor(workspace).IsDirty, "检索前保存最新正文及章纲");
    var outline = Require(await workspace.ReadOutlineAsync(first.DocumentId));
    var current = outline.Entries.Single(entry => entry.Id == second.ChapterId);
    Require(await workspace.EditOutlineAsync(first.DocumentId, second.ChapterId, current.Sequence, new("新章名", "新摘要", [])));
    Check(Editor(workspace).Metadata.Title == "新章名", "修改当前目录项同步会话但保留正文");
    Type(workspace, "后续");
    Require(await workspace.FlushAsync());
    Require(await workspace.EditBookAsync(first.DocumentId, "作品乙", null));
    Check(Require(await workspace.ReadShelfAsync()).Books.Single() is { Title: "作品乙", SeriesId: null }, "作品编辑和系列归属生效");
    Check(Require(await workspace.ReadProgressAsync(first.DocumentId, DateOnly.FromDateTime(DateTime.Today))).Words > 0, "统计查询可用");
});

await Scenario("命名版本、差异、标记完成及收工里程碑不会破坏编辑会话", async () =>
{
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(Database())));
    var first = Require(await workspace.CreateBookAsync("版本")).Editor!;
    Type(workspace, "甲乙");
    var version = Require(await workspace.CreateNamedVersionAsync(first.DocumentId, "第一稿", "说明"));
    Type(workspace, "丙");
    var changes = Require(await workspace.CompareVersionAsync(first.DocumentId, version.Id));
    Check(changes.Any(change => change.Change.HasFlag(BlockChange.Text)), "差异包含尚未显式保存的新字");
    var historical = Require(await workspace.ReadVersionAsync(first.DocumentId, version.Id));
    Check(historical.Blocks.Single(block => block.Kind == BlockKind.Paragraph).Body.Plain == "甲乙", "旧稿内容固定");
    Check(Require(await workspace.ReadVersionsAsync(first.DocumentId)).Any(item => item.Id == version.Id), "版本分页入口可用");
    var completed = Require(await workspace.MarkChapterDoneAsync(Editor(workspace).Token));
    Check(completed.Version is not null && Editor(workspace).ChapterStatus == BlockStatus.Done, "完成状态与修订号一致返回");
    Check(Require(await workspace.MarkChapterDoneAsync(Editor(workspace).Token)).Version is null, "重复标记不重复创建版本");
    Require(workspace.Edit(Editor(workspace).Token, new UndoEdit()));
    Check(Editor(workspace).Content.Text == "甲乙", "标记完成后仍保留原撤销栈");
    Check(Require(await workspace.CreateMilestoneAsync(Editor(workspace).Token, Milestone.Closeout)) is not null, "收工先保存当前稿");
    Check(Require(await workspace.CreateMilestoneAsync(Editor(workspace).Token, Milestone.Closeout)) is null, "同日收工去重");
    Type(workspace, "续写");
    Require(await workspace.FlushAsync());
});

await Scenario("回收站恢复刷新活动会话并作废旧令牌", async () =>
{
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(Database())));
    var first = Require(await workspace.CreateBookAsync("回收站")).Editor!;
    Type(workspace, "取回正文");
    Require(await workspace.FlushAsync());
    Require(workspace.Edit(Editor(workspace).Token, new DeleteParagraph(0, 0)));
    var trash = Require(await workspace.ReadTrashAsync(first.DocumentId));
    Check(trash.Length == 1 && Editor(workspace).Content.Text == "", "读取回收站前提交删除");
    var oldToken = Editor(workspace).Token;
    Require(await workspace.RestoreBlockAsync(first.DocumentId, trash[0].Id, trash[0].Sequence));
    Check(Editor(workspace).Content.Text == "取回正文" && Editor(workspace).SessionId != oldToken.SessionId, "恢复后重建正文会话");
    Error(workspace.Edit(oldToken, new UndoEdit()), WorkspaceErrorCode.StaleSession);
    Type(workspace, "后续");
    Require(await workspace.FlushAsync());
});

await Scenario("整库备份恢复先保全当前稿，成功后不再使用旧会话", async () =>
{
    var database = Database();
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(database)));
    var first = Require(await workspace.CreateBookAsync("备份")).Editor!;
    Type(workspace, "初稿");
    var backup = Path.Combine(Path.GetDirectoryName(database)!, "manual.zip");
    Require(await workspace.CreateBackupAsync(backup));
    Type(workspace, "新稿");
    var oldToken = Editor(workspace).Token;
    var restored = Require(await workspace.RestoreBackupAsync(backup));
    Check(workspace.Snapshot.Editor is null && !workspace.Snapshot.RequiresReopen, "恢复后切回无章状态，旧内存稿不再可写");
    Check(new ManuscriptService(Path.Combine(restored.RetainedDirectory, "data.db")).OpenChapter(first.DocumentId, first.ChapterId).Content.Text == "初稿新稿",
        "恢复前保留目录包含刚刚提交的新稿");
    Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId));
    Check(Editor(workspace).Content.Text == "初稿", "新存储实例读取备份时的正文");
    Error(workspace.Edit(oldToken, new UndoEdit()), WorkspaceErrorCode.StaleSession);
    Type(workspace, "重新开始");
    Require(await workspace.FlushAsync());
});

await Scenario("损坏备份拒绝恢复，仍保留原会话及撤销历史", async () =>
{
    var database = Database();
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(database)));
    Require(await workspace.CreateBookAsync("坏备份"));
    Type(workspace, "保留");
    var oldToken = Editor(workspace).Token;
    var bad = Path.Combine(Path.GetDirectoryName(database)!, "bad.zip");
    File.WriteAllText(bad, "损坏压缩包");
    Error(await workspace.RestoreBackupAsync(bad), WorkspaceErrorCode.InvalidData);
    Check(!workspace.Snapshot.RequiresReopen && Editor(workspace).SessionId == oldToken.SessionId, "输入校验失败不替换会话");
    Require(workspace.Edit(Editor(workspace).Token, new UndoEdit()));
    Check(Editor(workspace).Content.Text == "", "恢复失败后仍可撤销");
});

await Scenario("镜像、自动备份和开放归档共同覆盖未保存的新稿", async () =>
{
    var database = Database();
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(database)));
    var first = Require(await workspace.CreateBookAsync("开放导出")).Editor!;
    Type(workspace, "开放正文");
    var mirror = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(database))!, "mirror");
    Directory.CreateDirectory(mirror);
    Require(await workspace.SetBackupMirrorAsync(mirror));
    Check(Require(await workspace.ReadBackupMirrorAsync()) == mirror, "镜像配置读回一致");
    var backup = Require(await workspace.RunAutomaticBackupsAsync(atExit: true));
    Check(backup.LocalError is null && backup.MirrorError is null && Directory.GetFiles(mirror, "*.zip").Length == 1, "备份策略在核心中运行");
    Type(workspace, "新增");
    using var output = new MemoryStream();
    Require(await workspace.ExportOpenArchiveAsync(output));
    Check(output.CanWrite, "归档不关闭调用者流");
    output.Position = 0;
    using var zip = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
    using var text = new StreamReader(zip.GetEntry($"作品/{first.DocumentId}.txt")!.Open());
    Check((await text.ReadToEndAsync()).Contains("开放正文新增") && zip.GetEntry("data/ops.jsonl") is not null, "开放归档包含最新正文和历史日志");
});

await Scenario("默认运行时独占目录，安全关闭后释放且与旧 WinUI 锁约定一致", async () =>
{
    var database = Database();
    var first = Require(await EverleafRuntime.OpenAsync(new(database)));
    Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.Busy);
    Require(await first.CreateBookAsync("租约"));
    Type(first, "保全");
    Require(await first.TryCloseAsync());
    await first.DisposeAsync();
    using (var legacy = new FileStream(Path.Combine(Path.GetDirectoryName(database)!, "session.lock"), FileMode.Open,
        FileAccess.ReadWrite, FileShare.None)) Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.Busy);
    await using var next = Require(await EverleafRuntime.OpenAsync(new(database)));
    Check(Require(await next.ReadShelfAsync()).Books.Single().Title == "租约", "释放后可重新打开原稿");
});

await Scenario("进程被终止后目录租约由操作系统释放", async () =>
{
    var database = Database();
    var executable = Environment.ProcessPath!;
    var start = new ProcessStartInfo(executable)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
    };
    if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
    start.ArgumentList.Add("--hold-workspace");
    start.ArgumentList.Add(database);
    using var worker = Process.Start(start)!;
    try
    {
        Check(await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12)) == "ready", "辅助进程持有真实租约");
        Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.Busy);
    }
    finally { if (!worker.HasExited) worker.Kill(); await worker.WaitForExitAsync(); }
    await using var reopened = Require(await EverleafRuntime.OpenAsync(new(database)));
    Require(await reopened.CreateBookAsync("终止后可用"));
});

await Scenario("保存失败不会释放真实租约，重试成功后才允许再次打开", async () =>
{
    var database = Database();
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(database)));
    Require(await workspace.CreateBookAsync("关闭失败"));
    Type(workspace, "不能丢");
    using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
    {
        connection.Open();
        using var transaction = connection.BeginTransaction();
        Error(await workspace.TryCloseAsync(), WorkspaceErrorCode.Busy);
        Check(!workspace.Snapshot.IsClosed && Editor(workspace).IsDirty, "失败后保留未保存稿");
        Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.Busy);
        transaction.Rollback();
    }
    Require(await workspace.TryCloseAsync());
    await using var reopened = Require(await EverleafRuntime.OpenAsync(new(database)));
    Check(Require(await reopened.ReadShelfAsync()).Books.Single().Title == "关闭失败", "重试完成且释放租约");
});

await Scenario("故障恢复要求重新打开时停用旧会话，精简适配器明确报告缺少能力", async () =>
{
    var store = new FaultingStore(new SqliteWorkspaceStore(Database()));
    var lifetime = new CountingLifetime();
    await using var workspace = new Workspace(store, lifetime: lifetime);
    var first = Require(await workspace.CreateBookAsync("故障隔离")).Editor!;
    Type(workspace, "保全");
    Error(await workspace.SearchAsync(first.DocumentId, "保全"), WorkspaceErrorCode.UnsupportedCapability);
    Check(Editor(workspace).IsDirty, "不支持的能力不执行隐式保存");
    store.FailSave = true;
    Error(await workspace.CreateBackupAsync("unused.zip"), WorkspaceErrorCode.Io);
    Error(await workspace.RestoreBackupAsync("unused.zip"), WorkspaceErrorCode.Io);
    Check(store.RestoreCalls == 0 && lifetime.Disposals == 0, "保存失败不进入恢复，也不释放资源");
    store.FailSave = false;
    Require(await workspace.FlushAsync());
    Error(await workspace.RestoreBackupAsync("unused.zip"), WorkspaceErrorCode.ReopenRequired);
    Check(workspace.Snapshot.RequiresReopen && workspace.Snapshot.Editor is null, "明确故障后不能再提交旧稿");
    Error(await workspace.ReadShelfAsync(), WorkspaceErrorCode.ReopenRequired);
    Error(workspace.Edit(first.Token, new UndoEdit()), WorkspaceErrorCode.ReopenRequired);
    Require(await workspace.TryCloseAsync());
    Check(lifetime.Disposals == 1, "故障工作区仍可安全关闭并释放租约");
});

await Scenario("启动打不开的损坏数据库可显式恢复，原文件仍保留", async () =>
{
    var database = Database();
    var backup = Path.Combine(Path.GetDirectoryName(database)!, "recover.zip");
    var initial = Require(await EverleafRuntime.OpenAsync(new(database)));
    var first = Require(await initial.CreateBookAsync("救援")).Editor!;
    Type(initial, "救援正文");
    Require(await initial.CreateBackupAsync(backup));
    Require(await initial.TryCloseAsync());
    File.WriteAllText(database, "损坏原文件");
    Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.InvalidData);
    var recovered = Require(await EverleafRuntime.RecoverAsync(new(database), backup));
    await using var workspace = recovered.Workspace;
    Check(File.ReadAllText(Path.Combine(recovered.RetainedDirectory, "data.db")) == "损坏原文件", "故障原文件按原字节保留");
    Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId));
    Check(Editor(workspace).Content.Text == "救援正文", "恢复后立即可以读取正文");
    Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.Busy);
});

await Scenario("最低读取版本和未来结构在只读打开前验证，失败不占用目录", async () =>
{
    var database = Database();
    var service = new ManuscriptService(database);
    service.CreateBook("兼容", null);
    Sql(database, "INSERT INTO meta(key,value) VALUES('minimum_reader_version','3')");
    var fingerprint = SHA256.HashData(File.ReadAllBytes(database));
    Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.UnsupportedFormat);
    Check(fingerprint.SequenceEqual(SHA256.HashData(File.ReadAllBytes(database))), "拒绝打开不改原文件");
    Sql(database, "DELETE FROM meta WHERE key='minimum_reader_version'; UPDATE meta SET value='3' WHERE key='schema_version'; ALTER TABLE versions RENAME TO newer_versions");
    Error(await EverleafRuntime.OpenAsync(new(database)), WorkspaceErrorCode.UnsupportedFormat);
    Sql(database, "ALTER TABLE newer_versions RENAME TO versions");
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(database)));
    Check(workspace.Snapshot.StoreInfo is { IsReadOnly: true, DatabaseSchemaVersion: 3 }, "已知兼容布局可只读打开");
    Error(await workspace.CreateNamedVersionAsync(Require(await workspace.ReadShelfAsync()).Books.Single().Id, "禁止"), WorkspaceErrorCode.ReadOnly);
    using var archive = new MemoryStream();
    Require(await workspace.ExportOpenArchiveAsync(archive));
});

Console.WriteLine($"PASS: {scenarios} complete workspace scenarios, {assertions} assertions");

sealed class CountingLifetime : IAsyncDisposable
{
    public int Disposals;
    public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
}

sealed class FaultingStore(IWorkspaceStore inner) : IWorkspaceStore, IBackupWorkspaceStore
{
    public bool FailSave;
    public int RestoreCalls;
    public WorkspaceStoreInfo Info => inner.Info;
    public Task<ChapterWorkspace> CreateBookAsync(string title, string? series, CancellationToken ct) => inner.CreateBookAsync(title, series, ct);
    public Task<ChapterWorkspace> OpenChapterAsync(string doc, string chapter, CancellationToken ct) => inner.OpenChapterAsync(doc, chapter, ct);
    public Task<ChapterWorkspace> CreateChapterAsync(string doc, string? volume, string title, CancellationToken ct) => inner.CreateChapterAsync(doc, volume, title, ct);
    public Task<LibraryShelf> ReadShelfAsync(CancellationToken ct) => inner.ReadShelfAsync(ct);
    public Task<BookOutline> ReadOutlineAsync(string doc, CancellationToken ct) => inner.ReadOutlineAsync(doc, ct);
    public Task<long> SaveChapterAsync(OpenChapter chapter, long revision, ChapterCapture capture, DateOnly date, CancellationToken ct) =>
        FailSave ? Task.FromException<long>(new WorkspaceStoreException(new(WorkspaceErrorCode.Io, "模拟保存故障"))) :
        inner.SaveChapterAsync(chapter, revision, capture, date, ct);
    public Task<ChapterWorkspace> SaveOutlineAsync(OpenChapter chapter, long sequence, long revision, ChapterMetadata metadata, CancellationToken ct) =>
        inner.SaveOutlineAsync(chapter, sequence, revision, metadata, ct);
    public Task<BookExport> PrepareBookExportAsync(string doc, string? chapter, CancellationToken ct) => inner.PrepareBookExportAsync(doc, chapter, ct);
    public Task CreateBackupAsync(string path, CancellationToken ct) => ((IBackupWorkspaceStore)inner).CreateBackupAsync(path, ct);
    public Task<BackupRestore> RestoreBackupAsync(string path, CancellationToken ct)
    {
        RestoreCalls++;
        return Task.FromException<BackupRestore>(new WorkspaceStoreException(new(WorkspaceErrorCode.ReopenRequired, "模拟恢复已提交但无法接管")));
    }
    public Task SetBackupMirrorAsync(string? path, CancellationToken ct) => ((IBackupWorkspaceStore)inner).SetBackupMirrorAsync(path, ct);
    public Task<BackupState> RunAutomaticBackupsAsync(bool atExit, CancellationToken ct) => ((IBackupWorkspaceStore)inner).RunAutomaticBackupsAsync(atExit, ct);
    public Task<string?> ReadBackupMirrorAsync(CancellationToken ct) => ((IBackupWorkspaceStore)inner).ReadBackupMirrorAsync(ct);
}
