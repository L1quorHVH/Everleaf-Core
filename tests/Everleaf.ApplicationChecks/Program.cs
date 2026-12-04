using Everleaf.Application;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Everleaf.Hosting;
using Everleaf.Storage.Sqlite;
using Microsoft.Data.Sqlite;

var assertions = 0;
var scenarios = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    assertions++;
}
T Require<T>(WorkspaceResult<T> result)
{
    Check(result.IsSuccess, $"意外失败：{result.Error}");
    return result.Value!;
}
void Error<T>(WorkspaceResult<T> result, WorkspaceErrorCode code) =>
    Check(!result.IsSuccess && result.Error?.Code == code, $"预期 {code}，实际 {result.Error}");
async Task Scenario(string name, Func<Task> run)
{
    await run().WaitAsync(TimeSpan.FromSeconds(20));
    scenarios++;
    Console.WriteLine($"PASS: {name}");
}
static string Database() => Path.GetFullPath(Path.Combine("artifacts", "application-checks", EntityIds.New(), "data.db"));
static EditorSnapshot Editor(Workspace workspace) => workspace.Snapshot.Editor!;
void Type(Workspace workspace, string text)
{
    var editor = Editor(workspace);
    Require(workspace.Edit(editor.Token, new ReplaceText(editor.Content.Text.Length, editor.Content.Text.Length, text)));
}
static (TaskCompletionSource Entered, TaskCompletionSource Release) Barrier() =>
    (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

await Scenario("无 UI 的创建、编辑、章纲、导出、切章和跨运行时重开", async () =>
{
    var path = Database();
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(path)));
    var first = Require(await workspace.CreateBookAsync("会话测试")).Editor!;
    Type(workspace, "甲乙");
    Require(workspace.UpdateMetadata(Editor(workspace).Token, new(" 第一章 ", "摘要", ["起", "承"])));
    var export = Require(await workspace.PrepareBookExportAsync(first.DocumentId));
    Check(export.ToText().Contains("甲乙"), "导出必须包含未显式保存的新稿");
    Check(!Editor(workspace).IsDirty && Editor(workspace).Metadata.Title == "第一章", "导出先完成正文和章纲保存");
    Require(await workspace.CreateChapterAsync(first.DocumentId, "第二章"));
    Type(workspace, "第二章正文");
    var reopened = Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!;
    Check(reopened.Content.Text == "甲乙" && reopened.Metadata.Summary == "摘要", "重新打开保留正文和章纲");
    Check(Require(await workspace.ReadOutlineAsync(first.DocumentId)).Entries.Length == 2, "目录存在两章");
    Check(Require(await workspace.ReadShelfAsync()).Books.Length == 1, "书架存在作品");
    Require(await workspace.TryCloseAsync());
    await using var another = Require(await EverleafRuntime.OpenAsync(new(path)));
    var persisted = Require(await another.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!;
    Check(persisted.Content.Text == "甲乙" && persisted.Metadata.Beats.SequenceEqual(["起", "承"]), "跨运行时重新读取一致");
    Error(workspace.Edit(first.Token, new UndoEdit()), WorkspaceErrorCode.Closed);
    Require(await workspace.TryCloseAsync());
});

await Scenario("会话令牌、编辑代次和 UTF-16 边界保护", async () =>
{
    await using var workspace = new Workspace(new SqliteWorkspaceStore(Database()));
    var first = Require(await workspace.CreateBookAsync("边界")).Editor!;
    Error(workspace.Edit(first.Token, new ReplaceText(-1, 0, "错")), WorkspaceErrorCode.Validation);
    Check(Editor(workspace).Content.Text.Length == 0, "空章越界编辑不能写入");
    Type(workspace, "甲😀乙");
    Error(workspace.Edit(first.Token, new UndoEdit()), WorkspaceErrorCode.StaleGeneration);
    var current = Editor(workspace);
    Error(workspace.Edit(current.Token, new ReplaceText(2, 2, "错")), WorkspaceErrorCode.Validation);
    Check(Editor(workspace).Generation == current.Generation && Editor(workspace).Content.Text == "甲😀乙", "代理对不能拆开且失败不改代次");
    var same = Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!;
    Check(same.SessionId == first.SessionId, "打开同一章不重建会话");
    Require(workspace.Edit(same.Token, new UndoEdit()));
    Check(Editor(workspace).Content.Text == "", "同章重开保留撤销历史");
    Require(workspace.Edit(Editor(workspace).Token, new RedoEdit()));
    Require(await workspace.CreateChapterAsync(first.DocumentId, "另一章"));
    Error(workspace.Edit(current.Token, new UndoEdit()), WorkspaceErrorCode.StaleSession);
});

await Scenario("保存旧捕获时继续分段和输入，提交代次不覆盖新稿", async () =>
{
    var path = Database();
    var store = new ControlledStore(new SqliteWorkspaceStore(path));
    await using var workspace = new Workspace(store);
    var first = Require(await workspace.CreateBookAsync("交错")).Editor!;
    Type(workspace, "甲乙");
    Require(await workspace.FlushAsync());
    Require(workspace.Edit(Editor(workspace).Token, new ReplaceText(1, 1, "", true)));
    var barrier = Barrier();
    store.BeforeSave = async () => { barrier.Entered.TrySetResult(); await barrier.Release.Task; };
    var saving = workspace.FlushAsync();
    await barrier.Entered.Task;
    Check(Editor(workspace).SaveState == SessionSaveState.Saving, "持久化期间显示保存中");
    Type(workspace, "丙");
    Check(Editor(workspace).Content.Text == "甲\n乙丙", "保存期间可继续编辑");
    store.BeforeSave = null;
    barrier.Release.SetResult();
    Require(await saving);
    Check(!Editor(workspace).IsDirty, "Flush 追上最新代次");
    Check(new ManuscriptService(path).OpenChapter(first.DocumentId, first.ChapterId).Content.Text == "甲\n乙丙", "两个捕获正确处理已提交结构变化");
    Require(workspace.Edit(Editor(workspace).Token, new UndoEdit()));
    Check(Editor(workspace).Content.Text == "甲\n乙", "保存不清空撤销历史");
});

await Scenario("保存失败阻止切章、关闭与 Dispose，保留稿件和撤销栈", async () =>
{
    var store = new ControlledStore(new SqliteWorkspaceStore(Database()));
    var workspace = new Workspace(store);
    var first = Require(await workspace.CreateBookAsync("失败")).Editor!;
    Type(workspace, "不能丢的稿件");
    store.SaveError = new(WorkspaceErrorCode.Io, "模拟磁盘不可用");
    Error(await workspace.CreateChapterAsync(first.DocumentId, "不应创建"), WorkspaceErrorCode.Io);
    Check(store.CreatedChapters == 0 && Editor(workspace).SessionId == first.SessionId, "保存失败不能开始目标操作");
    Error(await workspace.TryCloseAsync(), WorkspaceErrorCode.Io);
    try { await workspace.DisposeAsync(); throw new InvalidOperationException("Dispose 应拒绝丢稿"); }
    catch (WorkspaceCloseException error) { Check(error.Error.Code == WorkspaceErrorCode.Io, "Dispose 返回结构化错误"); }
    Check(!workspace.Snapshot.IsClosed && Editor(workspace).Content.Text == "不能丢的稿件", "失败后工作区仍可编辑");
    Require(workspace.Edit(Editor(workspace).Token, new UndoEdit()));
    Check(Editor(workspace).Content.Text == "", "失败后仍能撤销");
    Require(workspace.Edit(Editor(workspace).Token, new RedoEdit()));
    store.SaveError = null;
    Require(await workspace.TryCloseAsync());
    Check(workspace.Snapshot.IsClosed && !Editor(workspace).IsDirty, "恢复存储后可安全关闭");
});

await Scenario("切章读取失败保留已保存的当前会话及撤销栈", async () =>
{
    await using var workspace = new Workspace(new SqliteWorkspaceStore(Database()));
    var first = Require(await workspace.CreateBookAsync("导航失败")).Editor!;
    Type(workspace, "原稿");
    Error(await workspace.OpenChapterAsync(first.DocumentId, "missing"), WorkspaceErrorCode.NotFound);
    Check(Editor(workspace).SessionId == first.SessionId && !Editor(workspace).IsDirty, "目标读取失败不替换原会话");
    Require(workspace.Edit(Editor(workspace).Token, new UndoEdit()));
    Check(Editor(workspace).Content.Text == "", "读取失败后撤销仍可用");
});

await Scenario("正文已提交但章纲失败时只重试未提交部分", async () =>
{
    var path = Database();
    var store = new ControlledStore(new SqliteWorkspaceStore(path));
    await using var workspace = new Workspace(store);
    var first = Require(await workspace.CreateBookAsync("部分提交")).Editor!;
    Type(workspace, "正文");
    Require(workspace.UpdateMetadata(Editor(workspace).Token, new("新标题", "新摘要", [])));
    store.OutlineError = new(WorkspaceErrorCode.Io, "模拟章纲失败");
    Error(await workspace.FlushAsync(), WorkspaceErrorCode.Io);
    var persisted = new ManuscriptService(path).OpenChapterWorkspace(first.DocumentId, first.ChapterId);
    Check(persisted.Chapter.Content.Text == "正文" && persisted.Outline.Title == "第一章", "报告真实的部分提交状态");
    Check(Editor(workspace).IsDirty && Editor(workspace).Metadata.Title == "新标题", "未提交的章纲留在内存");
    var saves = store.SuccessfulSaves;
    store.OutlineError = null;
    Require(await workspace.FlushAsync());
    Check(store.SuccessfulSaves == saves && !Editor(workspace).IsDirty, "重试不会重复保存已确认正文");
});

await Scenario("章纲持久化期间继续编辑正文和章纲", async () =>
{
    var path = Database();
    var store = new ControlledStore(new SqliteWorkspaceStore(path));
    await using var workspace = new Workspace(store);
    var first = Require(await workspace.CreateBookAsync("章纲交错")).Editor!;
    Require(workspace.UpdateMetadata(first.Token, new("旧标题", "旧摘要", [])));
    var barrier = Barrier();
    store.BeforeOutline = async () => { barrier.Entered.TrySetResult(); await barrier.Release.Task; };
    var flushing = workspace.FlushAsync();
    await barrier.Entered.Task;
    Type(workspace, "新正文");
    Require(workspace.UpdateMetadata(Editor(workspace).Token, new("最终标题", "最终摘要", ["新情节点"])));
    store.BeforeOutline = null;
    barrier.Release.SetResult();
    Require(await flushing);
    var persisted = new ManuscriptService(path).OpenChapterWorkspace(first.DocumentId, first.ChapterId);
    Check(persisted.Chapter.Content.Text == "新正文" && persisted.Outline.Title == "最终标题" && persisted.Outline.Summary == "最终摘要",
        "旧章纲提交确认不能覆盖新正文或新章纲");
});

await Scenario("外部正文和章纲修改均返回冲突，显式重载前保留本地内容", async () =>
{
    var path = Database();
    await using var workspace = new Workspace(new SqliteWorkspaceStore(path));
    var first = Require(await workspace.CreateBookAsync("冲突")).Editor!;
    var external = new ManuscriptService(path);
    var loaded = external.OpenChapterWorkspace(first.DocumentId, first.ChapterId);
    external.SaveChapterOutline(first.DocumentId, first.ChapterId, loaded.Outline.Sequence, loaded.Chapter.Revision,
        "外部标题", "外部摘要", []);
    Require(workspace.UpdateMetadata(first.Token, new("本地标题", "本地摘要", [])));
    Error(await workspace.FlushAsync(), WorkspaceErrorCode.Conflict);
    Check(Editor(workspace).Metadata.Title == "本地标题", "冲突不覆盖本地章纲");
    Error(await workspace.ReloadChapterAsync(Editor(workspace).Token), WorkspaceErrorCode.Conflict);
    var reloaded = Require(await workspace.ReloadChapterAsync(Editor(workspace).Token, true)).Editor!;
    Check(reloaded.Metadata.Title == "外部标题", "显式重载读取外部内容");
    var outside = external.OpenChapter(first.DocumentId, first.ChapterId);
    var editor = new ChapterEditor(outside.Content);
    editor.Replace(0, 0, "外部正文");
    external.SaveChapter(outside, outside.Revision, editor.Capture());
    Type(workspace, "本地正文");
    Error(await workspace.FlushAsync(), WorkspaceErrorCode.Conflict);
    Check(Editor(workspace).Content.Text == "本地正文" && Editor(workspace).IsDirty, "正文冲突保留本地稿");
    Require(await workspace.ReloadChapterAsync(Editor(workspace).Token, true));
    Check(Editor(workspace).Content.Text == "外部正文", "显式舍弃后读取外部正文");
});

await Scenario("切章期间拒绝延迟输入，排队关闭按顺序完成", async () =>
{
    var store = new ControlledStore(new SqliteWorkspaceStore(Database()));
    await using var workspace = new Workspace(store);
    var first = Require(await workspace.CreateBookAsync("串行")).Editor!;
    Type(workspace, "待保存");
    var barrier = Barrier();
    store.BeforeSave = async () => { barrier.Entered.TrySetResult(); await barrier.Release.Task; };
    var navigating = workspace.CreateChapterAsync(first.DocumentId, "第二章");
    await barrier.Entered.Task;
    Error(workspace.Edit(Editor(workspace).Token, new ReplaceText(0, 0, "延迟")), WorkspaceErrorCode.Busy);
    var closing = workspace.TryCloseAsync();
    store.BeforeSave = null;
    barrier.Release.SetResult();
    var next = Require(await navigating);
    Require(await closing);
    Check(next.Editor!.ChapterId != first.ChapterId && !next.IsTransitioning, "返回切章结果时已结束过渡");
    Check(workspace.Snapshot.IsClosed, "关闭排在切章后执行");
});

await Scenario("提交前取消不写数据，提交后取消仍确认已提交代次", async () =>
{
    var unopened = Database();
    using var early = new CancellationTokenSource();
    early.Cancel();
    Error(await EverleafRuntime.OpenAsync(new(unopened), early.Token), WorkspaceErrorCode.Cancelled);
    Check(!File.Exists(unopened), "预取消不创建数据库");
    var store = new ControlledStore(new SqliteWorkspaceStore(Database()));
    await using var workspace = new Workspace(store);
    Require(await workspace.CreateBookAsync("取消"));
    Type(workspace, "持久化正文");
    using var cancelled = new CancellationTokenSource();
    Error(await workspace.FlushAsync(early.Token), WorkspaceErrorCode.Cancelled);
    Check(Editor(workspace).IsDirty, "取消前未提交仍为脏");
    store.AfterSave = cancelled.Cancel;
    Require(await workspace.FlushAsync(cancelled.Token));
    Check(cancelled.IsCancellationRequested && !Editor(workspace).IsDirty, "提交后的取消不隐藏成功");
});

await Scenario("无同步上下文依赖，状态订阅合并并在关闭时结束", async () =>
{
    await using var workspace = new Workspace(new SqliteWorkspaceStore(Database()));
    var previous = SynchronizationContext.Current;
    var rejecting = new RejectingContext();
    Task<WorkspaceResult<WorkspaceSnapshot>> creating;
    try
    {
        SynchronizationContext.SetSynchronizationContext(rejecting);
        creating = workspace.CreateBookAsync("上下文");
    }
    finally { SynchronizationContext.SetSynchronizationContext(previous); }
    Require(await creating);
    Check(rejecting.Posts == 0, "创建流程不向调用方同步上下文派发");
    await using var watcher = workspace.WatchAsync().GetAsyncEnumerator();
    Check(await watcher.MoveNextAsync(), "订阅提供初始状态");
    var initial = watcher.Current.Version;
    Type(workspace, "甲");
    Type(workspace, "乙");
    Check(await watcher.MoveNextAsync() && watcher.Current.Editor!.Content.Text == "甲乙" && watcher.Current.Version > initial,
        "慢订阅者只收到最新状态且不阻塞写入");
    Require(await workspace.TryCloseAsync());
    Check(await watcher.MoveNextAsync() && watcher.Current.IsClosed, "订阅收到关闭状态");
    Check(!await watcher.MoveNextAsync(), "关闭结束状态流");
});

await Scenario("取消排队操作不会取消另一个正在提交的保存", async () =>
{
    var store = new ControlledStore(new SqliteWorkspaceStore(Database()));
    await using var workspace = new Workspace(store);
    Require(await workspace.CreateBookAsync("排队取消"));
    Type(workspace, "正在提交");
    var barrier = Barrier();
    store.BeforeSave = async () => { barrier.Entered.TrySetResult(); await barrier.Release.Task; };
    var first = workspace.FlushAsync();
    await barrier.Entered.Task;
    using var cancel = new CancellationTokenSource();
    var waiting = workspace.FlushAsync(cancel.Token);
    cancel.Cancel();
    Error(await waiting, WorkspaceErrorCode.Cancelled);
    Check(Editor(workspace).SaveState == SessionSaveState.Saving && Editor(workspace).IsDirty, "排队取消不打断已有保存");
    store.BeforeSave = null;
    barrier.Release.SetResult();
    Require(await first);
    Check(!Editor(workspace).IsDirty, "原提交正常完成并确认");
});

await Scenario("未预期的适配器异常不毒化会话与操作队列", async () =>
{
    var store = new ControlledStore(new SqliteWorkspaceStore(Database()));
    await using var workspace = new Workspace(store);
    Require(await workspace.CreateBookAsync("异常恢复"));
    Type(workspace, "保留");
    store.BeforeSave = () => throw new FormatException("模拟适配器缺陷");
    try { await workspace.FlushAsync(); throw new InvalidOperationException("未预期异常应向调用方传播"); }
    catch (FormatException)
    {
        Check(Editor(workspace).SaveError?.Code == WorkspaceErrorCode.Unexpected && Editor(workspace).IsDirty,
            "异常仍记录失败状态并保留稿件");
    }
    store.BeforeSave = null;
    Require(await workspace.FlushAsync());
    Check(!Editor(workspace).IsDirty && Editor(workspace).SaveError is null, "队列释放后可重试并清除失败状态");
});

await Scenario("自动保存防抖、最长窗口、失败退避与午夜日期归属", async () =>
{
    var clock = new ManualClock(new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
    var store = new ControlledStore(new SqliteWorkspaceStore(Database()));
    await using var workspace = new Workspace(store, clock);
    Require(await workspace.CreateBookAsync("时间"));
    Type(workspace, "甲");
    clock.Advance(1);
    Require(await workspace.SaveIfDueAsync());
    Check(store.SuccessfulSaves == 0, "两秒前不保存");
    clock.Advance(1);
    Require(await workspace.SaveIfDueAsync());
    Check(store.SuccessfulSaves == 1, "空闲两秒保存");
    for (var i = 0; i < 15; i++) { Type(workspace, "乙"); clock.Advance(1); Require(await workspace.SaveIfDueAsync()); }
    Check(store.SuccessfulSaves == 2, "连续输入十五秒仍保存");
    Type(workspace, "失败待重试");
    clock.Advance(2);
    store.SaveError = new(WorkspaceErrorCode.Io, "故障");
    Error(await workspace.SaveIfDueAsync(), WorkspaceErrorCode.Io);
    var attempts = store.SaveAttempts;
    Require(await workspace.SaveIfDueAsync());
    Check(store.SaveAttempts == attempts, "失败后不会立即重复自动保存");
    store.SaveError = null;
    Require(await workspace.FlushAsync());
    Check(!Editor(workspace).IsDirty, "手动 Flush 不受退避限制");

    clock.Set(new(2026, 12, 4, 23, 59, 59, TimeSpan.Zero));
    Type(workspace, "旧日");
    clock.Advance(2);
    Type(workspace, "新日");
    var count = store.SavedDates.Count;
    Require(await workspace.SaveIfDueAsync());
    Check(store.SavedDates.Count == count + 1 && store.SavedDates[^1] == new DateOnly(2026, 12, 4), "午夜先保存旧日捕获");
    Require(await workspace.FlushAsync());
    Check(store.SavedDates[^1] == new DateOnly(2026, 12, 5) && !Editor(workspace).IsDirty, "新日内容按新日期确认");
});

await Scenario("同 schema 的未知属性只读保留，低层接口也不能覆盖", async () =>
{
    var path = Database();
    var service = new ManuscriptService(path);
    var first = service.CreateBook("未来属性", null);
    var paragraph = service.AddBlock(first.DocumentId, first.ChapterId, "a0", new(BlockKind.Paragraph, BlockBody.FromText("保留正文")));
    const string future = "{\"v\":1,\"future\":42}";
    using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
    {
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "UPDATE blocks SET attrs_json=$attrs WHERE id=$id";
        sql.Parameters.AddWithValue("$attrs", future);
        sql.Parameters.AddWithValue("$id", paragraph.Id);
        sql.ExecuteNonQuery();
    }
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(path)));
    var opened = Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!;
    Check(opened.IsReadOnly && opened.Content.Paragraphs[0].AttributesJson == future, "未知字段原样保留并只读打开");
    Error(workspace.Edit(opened.Token, new ReplaceText(0, 0, "禁止")), WorkspaceErrorCode.ReadOnly);
    try { service.UpdateBlock(first.DocumentId, paragraph.Id, paragraph.Sequence, new(BlockKind.Paragraph, BlockBody.FromText("覆盖"))); }
    catch (NotSupportedException) { Check(service.ReadCurrent(first.DocumentId).Single(block => block.Id == paragraph.Id).AttributesJson == future, "底层写接口拒绝丢失未知属性"); return; }
    throw new InvalidOperationException("底层接口不应覆盖未知字段");
});

await Scenario("较新 schema 的只读章节可查看，禁止编辑及新建", async () =>
{
    var path = Database();
    var service = new ManuscriptService(path);
    var first = service.CreateBook("只读", null);
    using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
    {
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "UPDATE meta SET value='3' WHERE key='schema_version'";
        sql.ExecuteNonQuery();
    }
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(path)));
    Check(workspace.Snapshot.StoreInfo.IsReadOnly && !workspace.Snapshot.StoreInfo.StartupWarnings.IsEmpty,
        "工作区必须暴露只读状态和启动警告");
    var opened = Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!;
    Check(opened.IsReadOnly, "已知布局的新 schema 只读打开");
    Error(workspace.Edit(opened.Token, new ReplaceText(0, 0, "禁止")), WorkspaceErrorCode.ReadOnly);
    Error(workspace.UpdateMetadata(opened.Token, new("禁止", null, [])), WorkspaceErrorCode.ReadOnly);
    Error(await workspace.CreateBookAsync("禁止"), WorkspaceErrorCode.ReadOnly);
    Require(await workspace.FlushAsync());
});

Console.WriteLine($"PASS: {scenarios} application scenarios, {assertions} assertions");

sealed class RejectingContext : SynchronizationContext
{
    public int Posts;
    public override void Post(SendOrPostCallback callback, object? state)
    {
        Posts++;
        throw new InvalidOperationException("不应派发到 UI 上下文");
    }
}

sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private long _timestamp;
    private DateTimeOffset _now = now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _timestamp;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(int seconds) { _timestamp += TimeSpan.FromSeconds(seconds).Ticks; _now = _now.AddSeconds(seconds); }
    public void Set(DateTimeOffset value) => _now = value;
}

sealed class ControlledStore(IWorkspaceStore inner) : IWorkspaceStore
{
    public WorkspaceStoreInfo Info => inner.Info;
    public Func<Task>? BeforeSave;
    public Func<Task>? BeforeOutline;
    public Action? AfterSave;
    public WorkspaceError? SaveError;
    public WorkspaceError? OutlineError;
    public int CreatedChapters;
    public int SuccessfulSaves;
    public int SaveAttempts;
    public readonly List<DateOnly> SavedDates = [];
    public Task<ChapterWorkspace> CreateBookAsync(string title, string? series, CancellationToken ct) => inner.CreateBookAsync(title, series, ct);
    public Task<ChapterWorkspace> OpenChapterAsync(string doc, string chapter, CancellationToken ct) => inner.OpenChapterAsync(doc, chapter, ct);
    public Task<ChapterWorkspace> CreateChapterAsync(string doc, string? volume, string title, CancellationToken ct)
    {
        CreatedChapters++;
        return inner.CreateChapterAsync(doc, volume, title, ct);
    }
    public Task<LibraryShelf> ReadShelfAsync(CancellationToken ct) => inner.ReadShelfAsync(ct);
    public Task<BookOutline> ReadOutlineAsync(string doc, CancellationToken ct) => inner.ReadOutlineAsync(doc, ct);
    public async Task<long> SaveChapterAsync(OpenChapter chapter, long revision, ChapterCapture capture, DateOnly date, CancellationToken ct)
    {
        SaveAttempts++;
        if (BeforeSave is { } before) await before();
        if (SaveError is { } error) throw new WorkspaceStoreException(error);
        var committed = await inner.SaveChapterAsync(chapter, revision, capture, date, ct);
        SuccessfulSaves++;
        SavedDates.Add(date);
        AfterSave?.Invoke();
        return committed;
    }
    public async Task<ChapterWorkspace> SaveOutlineAsync(OpenChapter chapter, long sequence, long revision, ChapterMetadata metadata, CancellationToken ct)
    {
        if (BeforeOutline is { } before) await before();
        if (OutlineError is { } error) throw new WorkspaceStoreException(error);
        return await inner.SaveOutlineAsync(chapter, sequence, revision, metadata, ct);
    }
    public Task<BookExport> PrepareBookExportAsync(string doc, string? checkpointChapter, CancellationToken ct) => inner.PrepareBookExportAsync(doc, checkpointChapter, ct);
}
