using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Everleaf.Core.Storage;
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

await Scenario("创作资料升级回滚、跨章引用与统计隔离", async () =>
{
    var db = Database();
    var dir = Path.GetDirectoryName(db)!;
    await using var w = Require(await EverleafRuntime.OpenAsync(new(db)));
    var first = Require(await w.CreateBookAsync("海岸")).Editor!;
    var doc = first.DocumentId;
    Type(w, "开头");
    Require(w.Edit(Editor(w).Token, new ReplaceText(2, 2, "", true)));
    Type(w, "𠮷信，同句，同句");
    Require(await w.FlushAsync());
    var content = Editor(w).Content;
    var quote = ManuscriptReference.Capture(doc, first.ChapterId, content, content.Text.Length, content.Text.Length - 2, ReferenceRole.Plant);
    Check(quote.Resolve(doc, first.ChapterId, content)?.Start == content.Text.Length - 2, "反向选中第二处同句");
    var span = ManuscriptReference.Capture(doc, first.ChapterId, content, 1, 5, ReferenceRole.Mention);
    Check(span.Quote == "头\n𠮷" && span.Resolve(doc, first.ChapterId, content)?.End == 5, "跨段与代理对");
    Check(quote.Resolve("other", first.ChapterId, content) == null, "引用隔离");
    Check(Require(await w.ReadCardsAsync(doc)).IsEmpty, "旧库按需启用");
    var card = new CreativeCard(EntityIds.New(), doc, CreativeKind.Clue, "邮戳", "已埋设", "", "", "", null, [], [quote]);
    Check(!(await w.SaveCardAsync(card with { Links = ["missing"] })).IsSuccess, "非法关系触发回滚");
    Sql(db, "CREATE TABLE creative_cards (id TEXT); DROP TABLE creative_cards;");
    var saved = Require(await w.SaveCardAsync(card));
    Check(Directory.GetFiles(Path.Combine(dir, "backups"), "before-creative-*.zip").Length > 0, "首次升级先备份");
    Check(!(await w.SaveCardAsync(card)).IsSuccess, "过期写入被拒绝");
    var day = DateOnly.FromDateTime(DateTime.Today);
    var initial = Require(await w.ReadWritingAsync(doc, day, day)).Single().Net;
    Check(Require(await w.ReadChapterCountsAsync(doc))[first.ChapterId] == initial, "按章读取缓存字数");
    Require(await w.ArrangeAsync(Editor(w).Token, new SplitChapter(2, "下一章")));
    Check(quote.Resolve(doc, Editor(w).ChapterId, Editor(w).Content) != null, "段落随拆章重新定位");
    var second = Editor(w).ChapterId;
    Check(Require(await w.ReadCardsAsync(doc)).Single().References.Single().ChapterId == second, "拆章迁移引用归属");
    Require(await w.OpenChapterAsync(doc, first.ChapterId));
    Require(await w.ArrangeAsync(Editor(w).Token, new MergeNextChapter(second)));
    saved = Require(await w.ReadCardsAsync(doc)).Single();
    quote = saved.References.Single();
    Check(quote.ChapterId == first.ChapterId && quote.Resolve(doc, first.ChapterId, Editor(w).Content) != null, "合并引用指向新段落");
    Require(await w.ArrangeAsync(Editor(w).Token, new DuplicateChapter("副本")));
    Check(quote.Resolve(doc, Editor(w).ChapterId, Editor(w).Content) == null, "不能误指副本");
    Type(w, "文");
    Require(await w.FlushAsync());
    Check(Require(await w.ReadWritingAsync(null, day, day)).Single().Net == initial + 1, "拆章复制不算新创作");
    var zip = Path.Combine(dir, "cards.zip");
    Require(await w.CreateBackupAsync(zip));
    Require(await w.SaveCardAsync(saved with { Name = "改名" }));
    Require(await w.RestoreBackupAsync(zip));
    var restored = Require(await w.ReadCardsAsync(doc)).Single();
    Check(restored.Name == "邮戳" && restored.References.Single() == quote, "资料与引用随备份恢复");
    var older = Directory.GetFiles(Path.Combine(dir, "backups"), "before-creative-*.zip").First();
    Require(await w.RestoreBackupAsync(older));
    Check(Require(await w.ReadCardsAsync(doc)).IsEmpty, "旧格式备份可回退");
});

await Scenario("系列、作品、卷章、章纲与检索通过统一入口完成", async () =>
{
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(Database())));
    Check(workspace.Capabilities == (WorkspaceCapabilities.Library | WorkspaceCapabilities.Search | WorkspaceCapabilities.History |
        WorkspaceCapabilities.Backups | WorkspaceCapabilities.OpenArchive | WorkspaceCapabilities.BookImport | WorkspaceCapabilities.LibraryTrash |
        WorkspaceCapabilities.ChapterRecovery | WorkspaceCapabilities.Composition | WorkspaceCapabilities.Creative | WorkspaceCapabilities.WritingStatistics), "默认适配器公开完整业务能力");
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

await Scenario("作品资料、批注重定位、拆并、复制、跨卷顺序和事务回滚", async () =>
{
    var path = Database();
    await using var w = Require(await EverleafRuntime.OpenAsync(new(path)));
    var first = Require(await w.CreateBookAsync("新书")).Editor!;
    string doc = first.DocumentId, a = first.ChapterId;
    Require(await w.SetBookDetailsAsync(doc, new("山海", null, "作者", "简介", true, "系列")));
    var shelf = Require(await w.ReadShelfAsync());
    Check(shelf.Books.Single() is { Author: "作者", Pinned: true, Title: "山海", Description: "简介" } &&
        shelf.Books.Single().SeriesId == shelf.Series.Single().Id, "系列及书目属性");
    Type(w, "岸边𠮷信件\n尾段");
    Require(w.Edit(Editor(w).Token, new AddComment(0, 1, "初稿")));
    CommentMark Note() => Editor(w).Content.Paragraphs.SelectMany(p => p.Marks).Select(m => m.Mark).OfType<CommentMark>().Single();
    var note = Note().Id;
    Require(w.Edit(Editor(w).Token, new EditComment(4, 5, note, "修订", true)));
    Require(w.UpdateMetadata(Editor(w).Token, new("上", "甲", ["一"])));
    async Task<CompositionResult> Apply(ChapterChange c) => Require(await w.ArrangeAsync(Editor(w).Token, c));
    Error(await w.ArrangeAsync(Editor(w).Token, new SplitChapter(3, "错")), WorkspaceErrorCode.Validation);
    var token = Editor(w).Token;
    var b = (await Apply(new SplitChapter(2, "下"))).Opened.Chapter.ChapterId;
    Check(Editor(w).View.Text == "𠮷信件\n尾段" && Note().Id == note && Note().Text == "修订", "按光标拆分，锚点随正文移动");
    Check(!w.Edit(token, new ReplaceText(0, 0, "过期")).IsSuccess, "原会话不能覆盖");
    Require(w.UpdateMetadata(Editor(w).Token, new("下", "乙", ["二"])));
    var v = Require(await w.CreateVolumeAsync(doc, "卷一"));
    await Apply(new MoveChapters([a,b], v.Id));
    await Apply(new MoveChapters([b], v.Id, a));
    Check(Require(await w.ReadOutlineAsync(doc)).Entries.First(e => e.Kind == BlockKind.Chapter).Id == b, "调整同卷顺序");
    Check(!(await w.ArrangeAsync(Editor(w).Token, new MoveChapters([b, "missing"], null))).IsSuccess, "无效批量移动失败");
    Check(Require(await w.ReadOutlineAsync(doc)).Entries.Single(e => e.Id == b).VolumeId == v.Id, "已移动的首项一起回滚");
    await Apply(new MoveChapters([b], v.Id));
    Require(await w.OpenChapterAsync(doc, a));
    var merge = await Apply(new MergeNextChapter(b));
    Check(Editor(w).View.Text == "岸边\n𠮷信件\n尾段" && Note().Id == merge.CommentIds[note] &&
        Editor(w).Metadata.Summary == "甲\n乙" && Editor(w).Metadata.Beats.SequenceEqual(["一","二"]), "合并正文、批注和章纲");
    var old = Require(await w.ReadVersionsAsync(doc)).First();
    Check(Require(await w.ReadVersionAsync(doc, old.Id)).Blocks.Any(x => x.Id == b && x.Body.Plain == "下"), "保留合并前版本");
    Require(await w.RestoreLibraryItemAsync(Require(await w.ReadLibraryTrashAsync()).Single()));
    Require(await w.OpenChapterAsync(doc, b));
    Check(Note().Id == note && Editor(w).View.Text == "𠮷信件\n尾段", "合并后回收站中是完整旧章");
    var copy = await Apply(new DuplicateChapter("下副本"));
    Check(Note().Id == copy.CommentIds[note] && Editor(w).Metadata.Summary == "乙", "复制批注独立");
    await Apply(new ChangeChapterStatus(BlockStatus.Revised));
    Check(Editor(w).ChapterStatus == BlockStatus.Revised, "待修改状态");
});

await Scenario("迁移副本核对卷章、版本、字数和附件，原文件不变且拒绝未来库", async () =>
{
    var path = Database();
    var parent = Path.GetDirectoryName(path)!;
    string doc;
    await using (var old = Require(await EverleafRuntime.OpenAsync(new(path))))
    {
        doc = Require(await old.ImportBookAsync("旧书", [new ImportedChapter("旧章", ["一行", "二行"]) { Volume = "第一卷" }]));
        Require(await old.CreateNamedVersionAsync(doc, "旧版本"));
        try { using var bad = WinUiMigration.Inspect(path); throw new Exception("不应允许使用中的数据库"); }
        catch (IOException) { assertions++; }
    }
    var attachment = Directory.CreateDirectory(Path.Combine(parent, "attachments"));
    File.WriteAllText(Path.Combine(attachment.FullName, "sample.txt"), "附件");
    var original = SHA256.HashData(File.ReadAllBytes(path));
    using var plan = WinUiMigration.Inspect(path);
    Check(plan.Shelf.Books.Single().Words == 4 && plan.AttachmentCount == 1, "迁移前核对");
    foreach (var unsafeParent in new[] { parent, attachment.FullName })
    {
        try { plan.SaveCopy(unsafeParent); throw new Exception("迁移副本不能写入旧库或其附件"); }
        catch (IOException) { Check(!Directory.EnumerateDirectories(unsafeParent, "*everleaf*", SearchOption.TopDirectoryOnly).Any(), "拒绝时不创建临时目录"); }
    }
    var dir = plan.SaveCopy(Path.GetDirectoryName(parent)!);
    await using (var copy = Require(await EverleafRuntime.OpenAsync(new(Path.Combine(dir, "data.db")))))
    {
        var outline = Require(await copy.ReadOutlineAsync(doc));
        var c = outline.Entries.Single(e => e.Kind == BlockKind.Chapter);
        Check(c.VolumeId == outline.Entries.Single(e => e.Kind == BlockKind.Volume).Id, "卷章关系未变");
        Check(Require(await copy.ReadVersionsAsync(doc)).Single().Label == "旧版本", "版本迁移");
        Check(Require(await copy.OpenChapterAsync(doc, c.Id)).Editor!.View.Text == "一行\n二行", "正文迁移");
        Type(copy, "新内容");
    }
    Check(File.ReadAllText(Path.Combine(dir, "attachments", "sample.txt")) == "附件" &&
        original.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "修改副本不影响原库");
    Sql(path, "UPDATE meta SET value='100' WHERE key='schema_version'");
    try { using var bad = WinUiMigration.Inspect(path); throw new Exception("不应迁移未来库"); }
    catch (NotSupportedException) { assertions++; }
});

await Scenario("TXT 预览识别编码、标题、缩进与不同换行，拒绝空白和非文本", () =>
{
    const string sample = "序言\r\n第一章 雾港\r\n　风停了\r\r第二章：来信\n末段𠮷\n";
    foreach (var encoding in new[] { System.Text.Encoding.UTF8, System.Text.Encoding.Unicode,
        System.Text.Encoding.BigEndianUnicode, System.Text.CodePagesEncodingProvider.Instance.GetEncoding(54936)! })
    {
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(sample)).ToArray();
        var plan = PlainTextImport.Parse(bytes);
        Check(plan.Chapters.Select(x => x.Title).SequenceEqual(["前言", "第一章 雾港", "第二章：来信"]), "分章及前言");
        Check(plan.Chapters[1].Paragraphs.SequenceEqual(["　风停了", ""]) &&
            plan.Chapters[2].Paragraphs.SequenceEqual(["末段𠮷", ""]), "空行、缩进、特殊字符");
        Check(PlainTextImport.Parse(bytes, split: false).Chapters.Single().Paragraphs.Length == 7, "禁止分章");
    }
    Check(PlainTextImport.Parse("第 12 章 海风\n第十三章的内容"u8).Chapters.Single().Paragraphs.Single() == "第十三章的内容", "仅匹配标题行");
    foreach (var bad in new byte[][] { [], [32, 10], [65, 0, 66], [255], [0xFF, 0xFE, 1], new byte[PlainTextImport.MaxBytes + 1] })
    {
        try { PlainTextImport.Parse(bad); throw new InvalidOperationException("错误的文件未被拒绝"); }
        catch (InvalidDataException) { Check(true, "拒绝无效文件"); }
    }
    return Task.CompletedTask;
});

await Scenario("导入新书保持分段、历史与原会话，任一章失败回滚整书", async () =>
{
    var path = Database();
    await using var workspace = Require(await EverleafRuntime.OpenAsync(new(path)));
    var prior = Require(await workspace.CreateBookAsync("同名")).Editor!;
    Type(workspace, "原稿");
    Error(await workspace.ImportBookAsync("无效", [new("正常", ["一"]), new(" ", ["二"])]), WorkspaceErrorCode.Validation);
    Check(Require(await workspace.ReadShelfAsync()).Books.Length == 1, "失败不留半本书");
    var id = Require(await workspace.ImportBookAsync("同名", [new("序", ["　海边", "", "𠮷"]), new("第二章", ["灯塔"])]));
    Check(id != prior.DocumentId && Editor(workspace).Content.Text == "原稿" && !Editor(workspace).IsDirty, "保留原稿和会话");
    var chapters = Require(await workspace.ReadOutlineAsync(id)).Entries;
    Check(chapters.Select(c => c.Title).SequenceEqual(["序", "第二章"]), "顺序");
    Check(Require(await workspace.ReadProgressAsync(id, DateOnly.FromDateTime(DateTime.Today))) is { Words: > 0, TodayNet: 0 }, "导入不算今日创作");
    Check(Require(await workspace.SearchAsync(id, "灯塔")).Body.Single().ChapterId == chapters[1].Id, "检索导入稿");
    var v = Require(await workspace.CreateNamedVersionAsync(id, "导入"));
    Check(Require(await workspace.ReadVersionAsync(id, v.Id)).Blocks.Any(b => b.Body.Plain == "𠮷"), "历史包含导入内容");
    var first = Require(await workspace.OpenChapterAsync(id, chapters[0].Id)).Editor!;
    Check(first.Content.Text == "　海边\n\n𠮷" && first.Content.Paragraphs.Count == 3, "保留空行与缩进");
    Type(workspace, "续写");
    Require(await workspace.TryCloseAsync());
    await using var reopened = Require(await EverleafRuntime.OpenAsync(new(path)));
    Check(Require(await reopened.OpenChapterAsync(id, chapters[0].Id)).Editor!.Content.Text.EndsWith("𠮷续写"), "续写重开");
});

await Scenario("作品与章节可恢复，删除后无残留正文或失效会话回写", async () =>
{
    var path = Database();
    await using var ws = Require(await EverleafRuntime.OpenAsync(new(path)));
    var doc = Require(await ws.ImportBookAsync("新书", [new("甲", ["原有"]), new("乙", ["删除测试"]), new("丙", ["后续"])]));
    var list = Require(await ws.ReadOutlineAsync(doc)).Entries;
    var chapter = list[1];
    Require(await ws.OpenChapterAsync(doc, chapter.Id));
    Type(ws, "尚未保存");
    var token = Editor(ws).Token;
    var version = Require(await ws.CreateNamedVersionAsync(doc, "删除前"));
    Error(await ws.DeleteChapterAsync(doc, chapter.Id, chapter.Sequence + 1), WorkspaceErrorCode.Conflict);
    Check(Editor(ws).Token == token, "冲突不切换会话");
    Type(ws, "末尾");
    Require(await ws.DeleteChapterAsync(doc, chapter.Id, chapter.Sequence));
    Check(ws.Snapshot.Editor == null, "已删除的章节失效");
    Error(ws.Edit(token, new ReplaceText(0, 0, "回写")), WorkspaceErrorCode.NoChapter);
    Check(Require(await ws.ReadOutlineAsync(doc)).Entries.Select(c => c.Title).SequenceEqual(["甲", "丙"]), "相邻章节仍按原顺序");
    Check(Require(await ws.ReadShelfAsync()).Books.Single() is { ChapterCount: 2, TrashCount: 0 }, "目录计数排除整章");
    Check(Require(await ws.ReadTrashAsync(doc)).Length == 0, "整章不混入段落回收站");
    Check(Require(await ws.SearchAsync(doc, "删除测试")).Body.Length == 0, "删除的正文不可搜索");
    Check(Require(await ws.ReadVersionAsync(doc, version.Id)).Blocks.Any(b => b.Body.Plain.Contains("删除测试")), "历史仍可读");
    var trash = Require(await ws.ReadLibraryTrashAsync()).Single();
    var first = Require(await ws.OpenChapterAsync(doc, list[0].Id)).Editor!;
    Require(await ws.DeleteChapterAsync(doc, list[2].Id, list[2].Sequence));
    Check(Editor(ws).Token == first.Token, "删除其他章节保留会话");
    Require(await ws.CreateChapterAsync(doc, "新章"));
    Require(await ws.RestoreLibraryItemAsync(trash));
    Error(await ws.RestoreLibraryItemAsync(trash), WorkspaceErrorCode.Conflict);
    Check(Require(await ws.ReadOutlineAsync(doc)).Entries.Select(c => c.Title).SequenceEqual(["甲", "乙", "新章"]), "重用排序位置后仍可恢复");
    Check(Require(await ws.OpenChapterAsync(doc, chapter.Id)).Editor!.Content.Text.EndsWith("尚未保存末尾"), "删除时保存未落盘稿");
    Require(await ws.DeleteBookAsync(doc));
    Check(ws.Snapshot.Editor == null && Require(await ws.ReadShelfAsync()).Books.Length == 0, "删除整书并清空活动章");
    Require(await ws.TryCloseAsync());
    await using var again = Require(await EverleafRuntime.OpenAsync(new(path)));
    var book = Require(await again.ReadLibraryTrashAsync()).Single();
    Check(book.EntryId == null, "已删除整书不单列其中章节");
    Require(await again.RestoreLibraryItemAsync(book));
    Check(Require(await again.ReadLibraryTrashAsync()).Single().EntryId == list[2].Id, "先前删除的章节未被自动恢复");
    Check(Require(await again.OpenChapterAsync(doc, chapter.Id)).Editor!.Content.Text.EndsWith("末尾"), "重启后恢复原书");
    var only = Require(await again.CreateBookAsync("单章")).Editor!;
    var leaf = Require(await again.ReadOutlineAsync(only.DocumentId)).Entries.Single();
    Require(await again.DeleteChapterAsync(only.DocumentId, leaf.Id, leaf.Sequence));
    var blank = Require(await again.ReadOutlineAsync(only.DocumentId)).Entries.Single();
    Check(blank.Id != leaf.Id && Require(await again.OpenChapterAsync(only.DocumentId, blank.Id)).Editor!.Content.Text == "", "最后一章替换为空白章");
});

await Scenario("跨卷章节恢复保留批注、章纲和单独删除的段落", async () =>
{
    await using var ws = Require(await EverleafRuntime.OpenAsync(new(Database())));
    var doc = Require(await ws.CreateBookAsync("分卷")).Editor!.DocumentId;
    var vol = Require(await ws.CreateVolumeAsync(doc, "卷二"));
    var ch = Require(await ws.CreateChapterAsync(doc, "潮声", vol.Id)).Editor!;
    Type(ws, "旧段");
    Require(ws.Edit(Editor(ws).Token, new ReplaceText(2, 2, "", true)));
    Type(ws, "保留段");
    Require(await ws.FlushAsync());
    Require(ws.Edit(Editor(ws).Token, new DeleteParagraph(0, 0)));
    Require(ws.Edit(Editor(ws).Token, new AddComment(0, 2, "批注内容")));
    Require(ws.UpdateMetadata(Editor(ws).Token, new("潮声", "摘要", ["情节点"])));
    var paragraph = Require(await ws.ReadTrashAsync(doc)).Single();
    var entry = Require(await ws.ReadOutlineAsync(doc)).Entries.Single(x => x.Id == ch.ChapterId);
    Require(await ws.DeleteChapterAsync(doc, entry.Id, entry.Sequence));
    Check(Require(await ws.ReadTrashAsync(doc)).Length == 0, "整章回收后隐藏其段落");
    Require(await ws.RestoreLibraryItemAsync(Require(await ws.ReadLibraryTrashAsync()).Single()));
    Check(Require(await ws.ReadTrashAsync(doc)).Single().Id == paragraph.Id, "恢复整章不复活旧段落");
    var opened = Require(await ws.OpenChapterAsync(doc, entry.Id)).Editor!;
    Check(opened.Content.Text == "保留段" && opened.Metadata.Summary == "摘要" && opened.Metadata.Beats.Single() == "情节点", "保留正文和章纲");
    Check(opened.Content.Paragraphs.Single().Marks.Any(m => m.Mark is CommentMark { Text: "批注内容" }), "保留批注");
    Check(Require(await ws.ReadOutlineAsync(doc)).Entries.Single(x => x.Id == entry.Id).VolumeId == vol.Id, "恢复到原卷");
});

await Scenario("整卷回收和恢复保留章名、顺序、正文及单独回收的章节", async () =>
{
    await using var ws = Require(await EverleafRuntime.OpenAsync(new(Database())));
    var first = Require(await ws.CreateBookAsync("整卷")).Editor!;
    var doc = first.DocumentId;
    var volume = Require(await ws.CreateVolumeAsync(doc, "原卷名"));
    var a = Require(await ws.CreateChapterAsync(doc, "第九章 初见", volume.Id)).Editor!;
    Type(ws, "旧章");
    var b = Require(await ws.CreateChapterAsync(doc, "第十二章 重逢", volume.Id)).Editor!;
    var outline = Require(await ws.ReadOutlineAsync(doc));
    Require(await ws.DeleteChapterAsync(doc, a.ChapterId, outline.Entries.Single(e => e.Id == a.ChapterId).Sequence));
    Type(ws, "整卷尚未保存的内容");
    var renamed = Require(await ws.EditOutlineAsync(doc, volume.Id, volume.Sequence, new("新卷名", null, [])));
    Error(await ws.DeleteVolumeAsync(doc, volume.Id, volume.Sequence), WorkspaceErrorCode.Conflict);
    Check(Editor(ws).ChapterId == b.ChapterId, "冲突保留编辑会话");
    Require(await ws.DeleteVolumeAsync(doc, volume.Id, renamed.Sequence));
    Check(ws.Snapshot.Editor == null, "整卷删除使活动章节失效");
    Check(Require(await ws.ReadOutlineAsync(doc)).Entries.Single().Id == first.ChapterId, "其余章节不变");
    var deleted = Require(await ws.ReadLibraryTrashAsync()).Single();
    Check(deleted.Kind == BlockKind.Volume && deleted.EntryTitle == "新卷名", "整卷仅显示一个回收项");
    var fresh = Require(await ws.CreateVolumeAsync(doc, "后续卷"));
    Require(await ws.RestoreLibraryItemAsync(deleted));
    var restored = Require(await ws.ReadOutlineAsync(doc));
    Check(restored.Entries.Where(e => e.Kind == BlockKind.Volume).Select(e => e.Id).SequenceEqual([volume.Id, fresh.Id]), "卷顺序保留");
    Check(restored.Entries.Single(e => e.VolumeId == volume.Id).Title == "第十二章 重逢", "不重排章号，不复活已删章节");
    Check(Require(await ws.OpenChapterAsync(doc, b.ChapterId)).Editor!.Content.Text == "整卷尚未保存的内容", "恢复未保存正文");
    Require(await ws.RestoreLibraryItemAsync(Require(await ws.ReadLibraryTrashAsync()).Single()));
    Check(Require(await ws.ReadOutlineAsync(doc)).Entries.Where(x => x.VolumeId == volume.Id).Select(x => x.Id).SequenceEqual([a.ChapterId, b.ChapterId]), "单独恢复到原位置");
    Require(await ws.DeleteVolumeAsync(doc, fresh.Id, fresh.Sequence));
    Check(Editor(ws).ChapterId == b.ChapterId, "删除空卷保持当前会话");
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

await Scenario("历史版本恢复为独立章节，保留旧批注、章纲和当前稿", async () =>
{
    await using var ws = Require(await EverleafRuntime.OpenAsync(new(Database())));
    var first = Require(await ws.CreateBookAsync("时间线")).Editor!;
    Type(ws, "旧正文");
    Require(ws.Edit(Editor(ws).Token, new AddComment(0, 2, "引文批注")));
    Require(ws.UpdateMetadata(Editor(ws).Token, new("原章", "旧摘要", ["旧情节"])));
    var v = Require(await ws.CreateNamedVersionAsync(first.DocumentId, "旧稿"));
    Type(ws, "新增");
    var live = Editor(ws);
    Error(await ws.CopyVersionChapterAsync(first.Token, v.Id, "旧快照"), WorkspaceErrorCode.StaleGeneration);
    var copy = Require(await ws.CopyVersionChapterAsync(live.Token, v.Id, "复原稿"));
    Check(Editor(ws).Content.Text == "旧正文新增" && Editor(ws).Token == live.Token, "恢复操作不覆盖当前会话");
    var restored = Require(await ws.OpenChapterAsync(first.DocumentId, copy.ChapterId)).Editor!;
    Check(restored.Metadata.Title == "复原稿" && restored.Metadata.Summary == "旧摘要" &&
        restored.Metadata.Beats.Single() == "旧情节" && restored.Content.Text == "旧正文", "按版本恢复章纲和正文");
    var comment = (CommentMark)restored.Content.Paragraphs.Single().Marks.Single().Mark;
    Check(copy.CommentIds.Values.Single() == comment.Id && !copy.CommentIds.ContainsKey(comment.Id) && comment.Text == "引文批注", "副本使用独立批注 ID");
    Error(await ws.CopyVersionChapterAsync(restored.Token, v.Id, "不存在"), WorkspaceErrorCode.NotFound);
    Check(Require(await ws.ReadShelfAsync()).Books.Single().ChapterCount == 2, "失败没有空章");
    Check(Require(await ws.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!.Content.Text == "旧正文新增", "原稿未改变");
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

await Scenario("自动备份期间继续写作，随后保存不丢字", async () =>
{
    var store = new FaultingStore(new SqliteWorkspaceStore(Database()));
    await using var ws = new Workspace(store);
    var first = Require(await ws.CreateBookAsync("边写边备份")).Editor!;
    Type(ws, "先保存");
    var job = ws.RunAutomaticBackupsAsync();
    await store.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    try
    {
        Check(!Editor(ws).IsDirty, "压缩前保存已有编辑");
        Type(ws, "继续写");
    }
    finally { store.Resume.SetResult(); }
    Check(Require(await job).LocalError == null && Editor(ws).IsDirty, "备份完成不会清掉新编辑的待保存状态");
    Require(await ws.FlushAsync());
    Check(Require(await ws.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!.View.Text == "先保存继续写", "新输入可重开");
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
    public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<BackupState> RunAutomaticBackupsAsync(bool atExit, CancellationToken ct)
    {
        Started.SetResult();
        await Resume.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        return await ((IBackupWorkspaceStore)inner).RunAutomaticBackupsAsync(atExit, ct);
    }
    public Task<string?> ReadBackupMirrorAsync(CancellationToken ct) => ((IBackupWorkspaceStore)inner).ReadBackupMirrorAsync(ct);
}
