using Everleaf.Application;
using Everleaf.Application.Export;
using Everleaf.Hosting;

// 每次默认使用新目录，不接触用户正式稿件。可通过第一个参数指定一个演示数据库。
var database = args.FirstOrDefault() ?? Path.Combine("artifacts", "headless", Guid.NewGuid().ToString("N"), "data.db");
static T Require<T>(WorkspaceResult<T> result) => result.IsSuccess ? result.Value! :
    throw new InvalidOperationException($"{result.Error!.Code}: {result.Error.Diagnostic}");

await using var workspace = Require(await EverleafRuntime.OpenAsync(new(database)));
var first = Require(await workspace.CreateBookAsync("无界面示例作品")).Editor!;
Require(workspace.Edit(first.Token, new ReplaceText(0, 0, "文字从核心生长。")));
var editor = workspace.Snapshot.Editor!;
Require(workspace.UpdateMetadata(editor.Token, new("第一章", "演示独立核心的保存与重开。", ["开始写作"])));
Require(await workspace.FlushAsync());
Require(await workspace.CreateChapterAsync(first.DocumentId, "第二章"));
var reopened = Require(await workspace.OpenChapterAsync(first.DocumentId, first.ChapterId)).Editor!;
Console.WriteLine($"正文：{reopened.Content.Text}");
Console.WriteLine($"摘要：{reopened.Metadata.Summary}");
Console.WriteLine($"修订：{reopened.Revision}；状态：{reopened.SaveState}");
Console.WriteLine($"数据库：{Path.GetFullPath(database)}");

var snapshot = Require(await workspace.PrepareBookExportAsync(first.DocumentId));
var exporters = new ExportCatalog([new TextManuscriptExporter()]);
var export = Require(exporters.Prepare(snapshot, new("everleaf.txt")));
using var textOutput = new MemoryStream();
var receipt = Require(await export.WriteAsync(textOutput));
Console.WriteLine($"TXT 导出：{textOutput.Length} 字节；内容损失提示：{receipt.Warnings.Length} 项");
