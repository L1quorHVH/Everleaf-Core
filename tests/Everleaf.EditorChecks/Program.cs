using Everleaf.Editor;
using Everleaf;
using System.Text.Json;

var passed = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    passed++;
}

var buffer = new SpikeTextBuffer();
buffer.Reset("甲原文乙");
buffer.Select(1);
buffer.Select(3, extend: true);
buffer.BeginComposition();
buffer.PreviewComposition("zhong");
Check(buffer.Text == "甲原文乙", "组合中不得改变已提交正文");
Check(buffer.DisplayText == "甲zhong乙", "临时串应替换选区显示");
buffer.Move(-1, false);
buffer.Delete(-1);
Check(buffer.SelectionStart == 1 && buffer.SelectionLength == 2, "组合期间保留原选区");
buffer.EndComposition("");
Check(buffer.Text == "甲原文乙" && buffer.SelectionLength == 2, "取消组合应保留原文与选区");
buffer.BeginComposition();
buffer.PreviewComposition("中文");
var commits = 0;
buffer.Changed += () => { if (!buffer.IsComposing) commits++; };
buffer.EndComposition("中文");
Check(buffer.Text == "甲中文乙" && buffer.Caret == 3, "中文上屏应替换原选区");
Check(commits == 1, "上屏只能提交一次");
buffer.EndComposition("重复");
Check(buffer.Text == "甲中文乙", "重复结束事件不得重复上屏");
buffer.Reset("A👩‍💻e\u0301中");
buffer.Select(2);
Check(buffer.Caret == 1, "定位不能停在 UTF-16 代理对中间");
buffer.Move(1, false);
Check(buffer.Caret == 6, "向右应跨过完整 ZWJ emoji");
buffer.Delete(-1);
Check(buffer.Text == "Ae\u0301中", "删除应移除完整 emoji");
buffer.Delete(1);
Check(buffer.Text == "A中", "删除应移除带组合音标的完整字符");
buffer.SelectAll();
buffer.ReplaceSelection("一\r\n二\r三");
Check(buffer.Text == "一\n二\n三", "统一换行为 LF");
buffer.Select(0);
buffer.Delete(-1);
Check(buffer.Text == "一\n二\n三", "开头退格不得破坏正文");
buffer.Select(buffer.Text.Length);
buffer.Delete(1);
Check(buffer.Text == "一\n二\n三", "末尾 Delete 不得破坏正文");
var requests = new List<(int Anchor, int Caret, string Text, bool Split)>();
buffer.EditRequested += (anchor, caret, text, split) => requests.Add((anchor, caret, text, split));
buffer.ShowView("已保存", 0, 3);
buffer.BeginComposition();
buffer.PreviewComposition("wei");
Check(requests.Count == 0 && buffer.Text == "已保存", "连接章节后，输入法预览仍不能进入保存模型");
buffer.EndComposition("");
Check(requests.Count == 0, "取消组合不能请求替换章节正文");
buffer.BeginComposition();
buffer.PreviewComposition("xin");
buffer.EndComposition("新");
Check(requests.SequenceEqual([(0, 3, "新", false)]), "只向章节模型提交一次输入法确认结果");
var target = new SpikeTextBuffer();
var native = new NativeTextInput(target);
target.Reset("原文");
target.SelectAll();
native.Start("", 0);
native.Preview("zhong", 0, 5);
Check(native.Drain("zhong", true) == InputDrain.None && target.DisplayText == "zhong" && target.Text == "原文", "组合预览不得漏入正文或自动保存");
Check(native.End() && native.Drain("zhong", false) == InputDrain.None && target.IsComposing, "结束回调内不得立即写入仍未同步的拼音");
Check(native.Drain("中", true) == InputDrain.Committed && target.Text == "中" && native.Commits == 1, "应提交队列读取的最终候选一次");
Check(native.Drain("", true) == InputDrain.None && !native.End(), "后续通知不能重复提交候选");
target.SelectAll();
native.Start("", 0);
native.Preview("xin", 0, 3);
native.End();
Check(native.Drain("", true) == InputDrain.Cancelled && target.Text == "中" && target.SelectionLength == 1, "取消组合须保留正文与选区");
target.Select(target.Text.Length);
native.Start("A", 1);
native.Preview("Ani", 1, 2);
native.End();
native.Start("A你hao", 2);
native.Preview("A你hao", 2, 3);
Check(target.Text == "中A你" && target.DisplayText == "中A你hao", "连续组合应保留普通输入与上一轮结果");
native.End();
Check(native.Drain("A你好", true) == InputDrain.Committed && target.Text == "中A你好", "连续选词不可重复提交原生前缀");
native.Start("", 0);
native.Preview("wei", 0, 3);
Check(native.CancelUnfinished() && !target.IsComposing && target.Text == "中A你好", "缺少结束通知时，失焦不能留下悬挂的组合状态");
Console.WriteLine($"PASS: {passed} editor buffer and IME bridge checks");

passed = 0;
var legacyDark = DisplayPreferences.Read("""{"Dark":true,"FontSize":23,"ExcludePunctuation":true}""");
var legacyLight = DisplayPreferences.Read("""{"Dark":false,"FontSize":17}""");
Check(legacyDark == new DisplayPreferences(ThemeChoice.InkNight, 23, true) &&
      legacyLight == new DisplayPreferences(ThemeChoice.PaperWhite, 17), "旧版墨夜、纸白和其他偏好须保留");
foreach (var choice in Enum.GetValues<ThemeChoice>())
{
    var preferences = new DisplayPreferences(choice, 24, true);
    Check(DisplayPreferences.Read(JsonSerializer.Serialize(preferences)) == preferences, $"主题 {choice} 必须可保存与读回");
}
Check(new DisplayPreferences(ThemeChoice.FollowSystem).IsDark(true) && !new DisplayPreferences(ThemeChoice.FollowSystem).IsDark(false) &&
      new DisplayPreferences(ThemeChoice.SystemDark).IsDark(false) && !new DisplayPreferences(ThemeChoice.SystemLight).IsDark(true),
    "固定系统色与跟随系统的行为必须分开");
Check(DisplayPreferences.Read("""{"Theme":"Unknown","FontSize":100}""") == new DisplayPreferences(ThemeChoice.InkNight, 32),
    "未知主题须回退，字号维持有效范围");
Console.WriteLine($"PASS: {passed} display preference checks");
