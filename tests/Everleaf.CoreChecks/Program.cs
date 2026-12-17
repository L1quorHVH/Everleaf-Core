using System.Text.Json;
using Everleaf.Core.Domain;

var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}
void Reject(Action action, string message)
{
    try { action(); } catch (ArgumentException) { checks++; return; }
    throw new InvalidOperationException(message);
}

var body = new BlockBody([new TextSpan("甲"), new TextSpan(""), new TextSpan("乙"),
    new RubySpan("归墟", "guixu", true), new CommentSpan("c1", "批注不计字数"), new BreakSpan(), new TextSpan("abc123，𠀀😀")]);
var evaluated = body.Evaluate();
Check(evaluated.Plain == "甲乙归墟\nabc123，𠀀😀", "投影不能混入注音和批注");
Check(evaluated.WordCount == 7 && evaluated.CharCount == 11, "双口径字数错误");
Check(evaluated.Json.StartsWith("{\"spans\":"), "根对象键必须按字典序排列");
Check(evaluated.Json.Contains("𠀀😀") && !evaluated.Json.Contains("\\u"), "非 ASCII 字符应原样 UTF-8 编码");
Check(BlockBody.Parse(evaluated.Json).Evaluate() == evaluated, "AST 规范化往返错误");
Check(EditContent.FromBody(body).ToBody().Evaluate() == evaluated, "β 表示往返错误");
Check(BlockBody.FromText("甲乙").Evaluate().Hash == new BlockBody([new TextSpan("甲"), new TextSpan("乙")]).Evaluate().Hash, "等价正文应同哈希");
Check(CanonicalJson.Serialize(new { value = "\\u4e2d\"\n😀" }).Contains("\\\\u4e2d\\\"\\n😀"), "JSON 字面转义必须保留");
foreach (var text in new[] { "他推开门。", "第一行\n第二行", "\n开头", "结尾\n", "\n", "甲\n\n乙", "" })
    Check(EditContent.FromBody(BlockBody.FromText(text)).ToBody().Evaluate() == BlockBody.FromText(text).Evaluate(), "软换行字节往返错误");
var bold = new EditContent("甲\n乙", [new(0, 3, new StyleMark(TextStyle.Bold))]).ToBody();
Check(bold.Spans is [{ } first, BreakSpan, { } last] && first is TextSpan { Style: TextStyle.Bold } && last is TextSpan { Style: TextStyle.Bold }, "换行不能吞入加粗 span");
var snap = new EditContent("归墟", [new(0, 2, new RubyMark("guixu")), new(1, 1, new CommentMark("c", "批注"))]);
Check(snap.Marks[0] is { Start: 0, End: 0 }, "等距锚点应吸附到格式起点");
Check(EditContent.FromBody(snap.ToBody()).ToBody().Evaluate() == snap.ToBody().Evaluate(), "注音与吸附批注应可逆");
Reject(() => new EditContent("甲乙", [new(0, 2, new StyleMark(TextStyle.Bold)), new(1, 2, new StyleMark(TextStyle.Italic))]), "必须拒绝重叠格式");
Reject(() => new BlockBody([new RubySpan("甲\n乙", "pinyin")]), "必须拒绝跨换行注音");
Reject(() => BlockBody.FromText("\ud800"), "必须拒绝损坏的 UTF-16");
Reject(() => BlockBody.Parse("{\"v\":1,\"spans\":[],\"unknown\":1}"), "未知字段不能静默丢弃");

var typing = new ChapterEditor(new([]));
var group = Guid.NewGuid();
typing.Type(0, "风", group);
var savedDuringTyping = typing.Capture();
typing.Type(1, "起𠮷", group);
typing.Acknowledge(savedDuringTyping);
Check(savedDuringTyping.Content.Text == "风" && typing.Undo() is { Text: "", Caret: 0 }, "保存中连续输入可整组撤销");
Check(typing.Redo() is { Text: "风起𠮷", Caret: 4 }, "连续输入重做与光标");
typing.Type(4, "。", group);
Check(typing.Undo()?.Text == "风起𠮷", "重做后不能继续合并");
typing.Type(4, "潮", group);
typing.Type(0, "海", group);
Check(typing.Undo()?.Text == "风起𠮷潮", "非相邻输入不合并");
typing.Replace(5, 5, "贴");
typing.Type(6, "云", group);
Check(typing.Undo()?.Text == "风起𠮷潮贴" && typing.Undo()?.Text == "风起𠮷潮", "普通替换保留独立撤销");
Reject(() => typing.Type(0, "\n", group), "换段不能合并为打字");

var random = new Random(20261201);
for (var i = 0; i < 1000; i++)
{
    var spans = new List<InlineSpan>();
    for (var j = 0; j < random.Next(1, 25); j++)
        spans.Add(random.Next(5) switch
        {
            0 => new BreakSpan(), 1 => new RubySpan("归墟", "guixu", random.Next(2) == 0),
            2 => new CommentSpan($"c{j}", "批注😀"),
            _ => new TextSpan("甲😀乙𠀀", (TextStyle)random.Next(5))
        });
    var original = new BlockBody(spans).Evaluate();
    Check(EditContent.FromBody(BlockBody.Parse(original.Json)).ToBody().Evaluate() == original, "随机混排字节往返失败");
}
using (var vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors.json"))))
    foreach (var vector in vectors.RootElement.EnumerateArray())
        Check(FractionalIndex.Between(vector.GetProperty("a").GetString(), vector.GetProperty("b").GetString()) == vector.GetProperty("key").GetString(), "分数索引与上游实现不一致");
Reject(() => FractionalIndex.Between("a0", "a0"), "相同边界必须拒绝");
Reject(() => FractionalIndex.Validate("a00"), "分数部分尾零必须拒绝");
var ids = Enumerable.Range(0, 1000).Select(_ => EntityIds.New()).ToArray();
Check(ids.Distinct().Count() == 1000 && ids.All(id => id.Length == 26 && Ulid.TryParse(id, out _)), "ULID 格式或唯一性错误");
Console.WriteLine($"PASS: {checks} core domain checks");
