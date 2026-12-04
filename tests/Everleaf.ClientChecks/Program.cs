using System.IO.Compression;
using Everleaf.Client;
using Everleaf.Core.Domain;
using Everleaf.Core.Export;

var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}
var database = Path.GetFullPath(Path.Combine("artifacts", "client-checks", EntityIds.New(), "data.db"));
using var client = WorkspaceClient.Open(database);
var first = client.CreateBook("窗口命令桥", null);
var editor = new WorkspaceEditor(client.Workspace);
var preview = editor.Preview(0, 0, "输入法临时预览");
Check(preview.Text == "输入法临时预览" && editor.Content.Text == "" && !client.Workspace.Snapshot.Editor!.IsDirty, "IME 预览不改核心正文或保存代次");
editor.Replace(0, 0, "甲乙");
Check(client.Workspace.Snapshot.Editor!.IsDirty, "窗口输入由核心记录待保存状态");
editor.Undo();
Check(editor.Content.Text == "", "撤销使用核心唯一撤销栈");
editor.Redo();
Check(editor.Content.Text == "甲乙", "重做还原正文");
var version = client.CreateNamedVersion(first.DocumentId, "桥接版本");
editor.Replace(2, 2, "丙");
Check(client.CompareVersion(first.DocumentId, version.Id).Any(change => change.Change.HasFlag(BlockChange.Text)), "窗口历史比较使用核心最新稿");
var volume = client.CreateOutlineEntry(first.DocumentId, null, BlockKind.Volume, "卷一");
Check(volume.Kind == BlockKind.Volume, "卷创建适配不更换编辑会话");
client.CreateOutlineEntry(first.DocumentId, volume.Id, BlockKind.Chapter, "另一章");
Check(editor.Content.Text == "甲乙丙", "画布在切章期间仍可读旧不可变视图");
try { editor.Replace(0, 0, "不能写入新章"); throw new Exception("旧命令不应通过"); }
catch (WorkspaceClientException error) { Check(error.Error.Code == Everleaf.Application.WorkspaceErrorCode.StaleSession, "旧画布命令被核心拒绝"); }
client.OpenChapter(first.DocumentId, first.ChapterId);
editor = new WorkspaceEditor(client.Workspace);
Check(editor.Content.Text == "甲乙丙", "窗口重新打开读取已保存稿");
var snapshot = client.PrepareBookExport(first.DocumentId);
using (var text = new MemoryStream())
{
    client.WriteExport(snapshot, null, text);
    Check(System.Text.Encoding.UTF8.GetString(text.ToArray()).Contains("甲乙丙"), "窗口 TXT 使用导出目录");
}
using (var docx = new MemoryStream())
{
    client.WriteExport(snapshot, StylePack.Presets[0], docx);
    docx.Position = 0;
    using var zip = new ZipArchive(docx, ZipArchiveMode.Read, true);
    Check(zip.GetEntry("word/document.xml") is not null, "窗口 DOCX 使用可选适配器");
}
var readonlyEditor = new WorkspaceEditor(editor.Content);
try { readonlyEditor.Replace(0, 0, "禁止"); throw new Exception("历史视图不应能写"); }
catch (InvalidOperationException) { Check(true, "历史视图不创建第二套可写会话"); }

var archive = Path.Combine(Path.GetDirectoryName(database)!, "backup.zip");
client.CreateBackup(archive);
editor.Replace(3, 3, "恢复前的新稿");
var retained = client.RestoreBackup(archive);
Check(Directory.Exists(retained) && client.Workspace.Snapshot.Editor is null, "客户端恢复保留旧库并清空活动章节");
try { editor.Replace(0, 0, "旧画布"); throw new Exception("恢复前画布不应能写"); }
catch (WorkspaceClientException error) { Check(error.Error.Code == Everleaf.Application.WorkspaceErrorCode.NoChapter, "恢复后必须重新打开章节"); }
client.OpenChapter(first.DocumentId, first.ChapterId);
Check(new WorkspaceEditor(client.Workspace).Content.Text == "甲乙丙", "恢复后使用同一运行时重新打开备份稿");

var broken = Path.Combine(Path.GetDirectoryName(database)!, "broken", "data.db");
Directory.CreateDirectory(Path.GetDirectoryName(broken)!);
File.WriteAllText(broken, "broken startup database");
var recovered = WorkspaceClient.Recover(broken, archive);
using (var recovery = recovered.Client)
{
    recovery.OpenChapter(first.DocumentId, first.ChapterId);
    Check(new WorkspaceEditor(recovery.Workspace).Content.Text == "甲乙丙" && Directory.Exists(recovered.RetainedDirectory),
        "客户端启动救援取得新运行时并保留损坏原文件");
}
Console.WriteLine($"PASS: {checks} WinUI client bridge checks");
