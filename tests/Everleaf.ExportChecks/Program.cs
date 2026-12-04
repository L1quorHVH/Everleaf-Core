using System.Collections.Immutable;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Everleaf.Application;
using Everleaf.Application.Export;
using Everleaf.Core.Domain;
using Everleaf.Core.Export;
using Everleaf.Export.Docx;

var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}
T Require<T>(WorkspaceResult<T> result)
{
    Check(result.IsSuccess, $"意外错误：{result.Error}");
    return result.Value!;
}
void Error<T>(WorkspaceResult<T> result, WorkspaceErrorCode code) =>
    Check(result.Error?.Code == code, $"预期 {code}，实际 {result.Error}");
void Reject(Action action)
{
    try { action(); } catch (ArgumentException) { checks++; return; }
    throw new InvalidOperationException("应拒绝无效注册");
}
static BlockSnapshot Block(string id, string? parent, string order, BlockKind kind, BlockBody body) =>
    new(id, "book", parent, order, kind, body.Evaluate(), null, null, null, BlockStatus.Draft, null, 1, 1);

var chapter = Block("chapter", null, "a0", BlockKind.Chapter, BlockBody.FromText("第一章")) with
{
    Summary = "不进入投稿稿件的摘要",
    BeatsJson = "[\"情节点\"]"
};
var paragraph = Block("paragraph", chapter.Id, "a0", BlockKind.Paragraph, new([
    new TextSpan("甲", TextStyle.Bold), new RubySpan("乙", "yǐ"), new CommentSpan("comment", "私有批注"), new BreakSpan(), new TextSpan("丙")]))
    with { AttributesJson = new BlockAttributes(Align: "center").ToJson() };
var note = Block("note", chapter.Id, "a1", BlockKind.Note, BlockBody.FromText("作者私有备注"));
var book = new BookExport("导出测试", [chapter, paragraph, note]);
var plugin = new JsonExporter();
var catalog = new ExportCatalog([new TextManuscriptExporter(), new DocxManuscriptExporter(), plugin]);
Check(catalog.Formats.Length == 3, "显式注册内置与外部导出器");
Reject(() => new ExportCatalog([new TextManuscriptExporter(), new TextManuscriptExporter()]));
Error(catalog.Prepare(book, new("missing")), WorkspaceErrorCode.NotFound);
var emptyAttributes = Require(catalog.Prepare(book with { Blocks = [paragraph with { AttributesJson = "{\"v\":1}" }] }, new("everleaf.txt")));
Check(!emptyAttributes.Warnings.Any(warning => warning.Kind == ExportLossKind.ParagraphLayout), "空属性版本标记不误报排版损失");

var textPlan = Require(catalog.Prepare(book, new("everleaf.txt")));
foreach (var loss in new[] { ExportLossKind.OutlineMetadata, ExportLossKind.ParagraphLayout,
    ExportLossKind.CharacterFormatting, ExportLossKind.RubyReading, ExportLossKind.Comments, ExportLossKind.AuthorNotes })
    Check(textPlan.Warnings.Any(warning => warning.Kind == loss), $"TXT 报告实际损失：{loss}");
using (var output = new MemoryStream())
{
    var receipt = Require(await textPlan.WriteAsync(output));
    var text = Encoding.UTF8.GetString(output.ToArray());
    Check(text.Contains("甲乙\r\n丙") && !text.Contains("私有") && !text.Contains("yǐ"), "TXT 输出正文并报告被省略内容");
    Check(receipt.Warnings == textPlan.Warnings && output.CanWrite, "返回相同报告且保留调用者流");
}
Error(catalog.Prepare(book, new("everleaf.txt") { Options = ImmutableDictionary<string, string>.Empty.Add("unknown", "x") }), WorkspaceErrorCode.Validation);
Error(catalog.Prepare(book, new("everleaf.docx") { Options = ImmutableDictionary<string, string>.Empty.Add("style", "不存在") }), WorkspaceErrorCode.Validation);
Error(catalog.Prepare(book, new("everleaf.docx") { Options = ImmutableDictionary<string, string>.Empty.Add("unknown", "x") }), WorkspaceErrorCode.Validation);

foreach (var style in StylePack.Presets)
{
    var plan = Require(catalog.Prepare(book, new("everleaf.docx") { Options = ImmutableDictionary<string, string>.Empty.Add("style", style.Name) }));
    Check(!plan.Warnings.Any(warning => warning.Kind is ExportLossKind.CharacterFormatting or ExportLossKind.RubyReading), "DOCX 保留格式和注音");
    Check(plan.Warnings.Any(warning => warning.Kind == ExportLossKind.Comments) && plan.Warnings.Any(warning => warning.Kind == ExportLossKind.AuthorNotes), "DOCX 报告私有内容省略");
    using var output = new NonSeekableOutput();
    Require(await plan.WriteAsync(output));
    Check(output.CanWrite, "DOCX 适配器支持不可定位输出且不关闭流");
    using var bytes = new MemoryStream(output.Bytes);
    using var document = WordprocessingDocument.Open(bytes, false);
    Check(!new OpenXmlValidator().Validate(document).Any(), "DOCX 通过 OpenXML schema 校验");
    var xml = (document.MainDocumentPart?.Document ?? throw new InvalidDataException("DOCX 缺少主文档。")).OuterXml;
    Check(xml.Contains("yǐ") && xml.Contains("甲") && !xml.Contains("私有"), "DOCX 实际保留注音、正文并排除私有内容");
}

var xmlCharacters = paragraph with { Body = BlockBody.FromText("甲\u0001乙").Evaluate() };
var xmlPlan = Require(catalog.Prepare(book with { Blocks = [chapter, xmlCharacters] }, new("everleaf.docx")));
Check(xmlPlan.Warnings.Any(warning => warning.Kind == ExportLossKind.XmlCharacters), "XML 不可表达字符必须报告替换");
using (var output = new MemoryStream())
{
    Require(await xmlPlan.WriteAsync(output));
    output.Position = 0;
    using var document = WordprocessingDocument.Open(output, false);
    Check((document.MainDocumentPart?.Document ?? throw new InvalidDataException("DOCX 缺少主文档。")).InnerText.Contains("甲\uFFFD乙"), "XML 字符替换与报告一致");
}

var externalPlan = Require(catalog.Prepare(book, new("example.json")));
using (var output = new MemoryStream())
{
    Require(await externalPlan.WriteAsync(output));
    using var json = System.Text.Json.JsonDocument.Parse(output.ToArray());
    Check(json.RootElement.GetProperty("title").GetString() == "导出测试", "第三方导出器通过统一接口执行");
}

var assessments = plugin.Assessments;
var unknown = paragraph with { AttributesJson = "{\"v\":1,\"future\":42}" };
Error(catalog.Prepare(book with { Blocks = [chapter, unknown] }, new("example.json")), WorkspaceErrorCode.UnsupportedFormat);
unknown = paragraph with { AttributesJson = "{\"v\":2}" };
Error(catalog.Prepare(book with { Blocks = [chapter, unknown] }, new("example.json")), WorkspaceErrorCode.UnsupportedFormat);
unknown = paragraph with { Body = paragraph.Body with { Hash = "wrong" } };
Error(catalog.Prepare(book with { Blocks = [chapter, unknown] }, new("example.json")), WorkspaceErrorCode.InvalidData);
Error(catalog.Prepare(book with { Blocks = [chapter, paragraph, paragraph] }, new("example.json")), WorkspaceErrorCode.InvalidData);
Error(catalog.Prepare(book with { Blocks = [chapter with { ParentId = paragraph.Id }, paragraph] }, new("example.json")), WorkspaceErrorCode.InvalidData);
unknown = paragraph with { Kind = (BlockKind)999 };
Error(catalog.Prepare(book with { Blocks = [unknown] }, new("example.json")), WorkspaceErrorCode.UnsupportedFormat);
Check(plugin.Assessments == assessments, "快照不兼容时不进入插件，也不产生输出副作用");
Reject(() => BlockAttributes.FromJson("{\"v\":1,\"v\":1}"));
Reject(() => BlockAttributes.FromJson("{\"v\":1,\"indentChars\":-1}"));
Reject(() => BlockAttributes.FromJson("{\"align\":\"center\"}"));

using (var output = new MemoryStream())
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    Error(await textPlan.WriteAsync(output, cancelled.Token), WorkspaceErrorCode.Cancelled);
    Check(output.Length == 0, "提交前取消不写入输出");
}
using (var output = new FailingOutput()) Error(await textPlan.WriteAsync(output), WorkspaceErrorCode.Io);
using (var output = new MemoryStream([], false)) Error(await textPlan.WriteAsync(output), WorkspaceErrorCode.Validation);

Console.WriteLine($"PASS: {checks} export extension checks");

sealed class JsonExporter : IManuscriptExporter
{
    public int Assessments;
    public ExportDescriptor Descriptor { get; } = new("example.json", "第三方示例", ".json", "application/json", new(1, 0));
    public ImmutableArray<ExportWarning> Assess(BookExport snapshot, ImmutableDictionary<string, string> options)
    {
        Assessments++;
        return [];
    }
    public ValueTask WriteAsync(BookExport snapshot, ImmutableDictionary<string, string> options, Stream output, CancellationToken ct) =>
        output.WriteAsync(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { title = snapshot.Title }), ct);
}

sealed class NonSeekableOutput : Stream
{
    private readonly MemoryStream _inner = new();
    private bool _disposed;
    public byte[] Bytes => _inner.ToArray();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_disposed;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
    protected override void Dispose(bool disposing) { _disposed = true; if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}

sealed class FailingOutput : MemoryStream
{
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => throw new IOException("模拟磁盘故障");
}
