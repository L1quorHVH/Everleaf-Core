using System.Collections.Immutable;

namespace Everleaf.Core.Domain;

public sealed record ChapterParagraph(string Id, string Order, string Text)
{
    public BlockKind Kind { get; init; } = BlockKind.Paragraph;
    public string? AttributesJson { get; init; }
    public ImmutableArray<MarkRange> Marks { get; init; } = [];
    public BlockBody ToBody() => Marks.IsEmpty ? BlockBody.FromText(Text) : new EditContent(Text, Marks).ToBody();
    internal ChapterParagraph WithContent(EditContent content) => this with { Text = content.Text, Marks = content.Marks };

    public static ChapterParagraph FromSnapshot(BlockSnapshot snapshot)
    {
        var content = EditContent.FromBody(BlockBody.Parse(snapshot.Body.Json));
        return new(snapshot.Id, snapshot.Order, content.Text)
        {
            Kind = snapshot.Kind, AttributesJson = snapshot.AttributesJson, Marks = content.Marks
        };
    }
}
public sealed record ChapterContent(ImmutableList<ChapterParagraph> Paragraphs)
{
    // LF 只是画布坐标的投影。段边界由块列表维护，块内 LF 才是软换行。
    public string Text => string.Join('\n', Paragraphs.Select(p => p.Text));
    public string ExportText => string.Join('\n', Paragraphs.Where(p => p.Kind != BlockKind.Note)
        .Select(p => p.Kind == BlockKind.SceneBreak ? "＊　＊　＊" : p.Text));
}
public enum ChapterStructure { Split, Merge }
public sealed record ChapterTransition(ChapterContent Before, ChapterContent After,
    ChapterStructure Kind, string FirstId, string SecondId, int Offset);
public sealed record ChapterCapture(ChapterContent Content, ImmutableArray<ChapterTransition> Transitions, long TransitionStart = 0);
public sealed record OpenChapter(string DocumentId, string ChapterId, string Title, long Revision, ChapterContent Content, bool IsReadOnly);
public readonly record struct ChapterView(string Text, int Anchor, int Caret);

/// <summary>当前章的编辑会话。快照共享未修改的块，撤销和输入法预览均不访问数据库。</summary>
public sealed class ChapterEditor(ChapterContent initial)
{
    private const int UndoCapacity = 500;
    private readonly List<EditStep> _undo = [];
    private readonly Stack<EditStep> _redo = [];
    private readonly List<ChapterTransition> _transitions = [];
    private long _transitionStart;
    private Guid _typingGroup;
    public ChapterContent Content { get; private set; } = initial;

    private record EditStep(ChapterContent Before, int BeforeAnchor, int BeforeCaret, ChapterContent After, int AfterAnchor, int AfterCaret);

    public ChapterView Replace(int anchor, int caret, string value, bool split = false)
        => ReplaceCore(anchor, caret, value, split, commit: true, out _);

    /// <summary>Group adjacent committed insertions into one undo step, keeping each edit immediately saveable.</summary>
    public ChapterView Type(int position, string value, Guid group)
    {
        if (group == Guid.Empty || string.IsNullOrEmpty(value) || value.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("连续输入需要非空的分组标识和单行文字。");
        return ReplaceCore(position, position, value, split: false, commit: true, out _, group);
    }

    public ChapterContent Preview(int anchor, int caret, string value)
    {
        ReplaceCore(anchor, caret, value, split: false, commit: false, out var result);
        return result;
    }

    private ChapterView ReplaceCore(int anchor, int caret, string value, bool split, bool commit, out ChapterContent preview, Guid group = default)
    {
        preview = Content;
        var start = Math.Min(anchor, caret);
        var end = Math.Max(anchor, caret);
        CanonicalJson.ValidateText(value);
        value = value.Replace("\r\n", "\n").Replace('\r', '\n');
        if (!split && value.Length == 0 && start == end) return new(Content.Text, anchor, caret);
        var before = Content;
        if (before.Paragraphs.Count == 0)
        {
            // 空章的第一段在第一次编辑时分配 ID，打开空白页不产生写入。
            before = new([new(commit ? EntityIds.New() : "preview", "a0", "")]);
        }
        var paragraphs = before.Paragraphs;
        var (first, from) = Locate(paragraphs, start);
        var (last, to) = Locate(paragraphs, end);
        var left = paragraphs[first];
        var right = paragraphs[last];
        if (left.Kind == BlockKind.SceneBreak && first == last)
        {
            if (!split) throw new InvalidOperationException("场景分隔没有正文。可用回车开始下一段。");
            var nextOrder = first + 1 < paragraphs.Count ? paragraphs[first + 1].Order : null;
            var afterScene = new ChapterContent(paragraphs.Insert(first + 1,
                new(EntityIds.New(), FractionalIndex.Between(left.Order, nextOrder), "")));
            return Record(afterScene, anchor, caret, start + 1, start + 1);
        }
        for (var i = first; i <= last; i++)
        {
            var paragraph = paragraphs[i];
            RichTextEdit.ProtectRuby(paragraph, i == first ? from : 0, i == last ? to : paragraph.Text.Length);
        }
        var prefix = RichTextEdit.Slice(left, 0, from, includeLeadingAnchor: true);
        var suffix = RichTextEdit.Slice(right, to, right.Text.Length, includeLeadingAnchor: first != last && to == 0);
        var result = paragraphs.RemoveRange(first, last - first + 1);
        var afterCaret = start + value.Length;
        ChapterTransition? transition = null;
        if (split)
        {
            var nextOrder = last + 1 < paragraphs.Count ? paragraphs[last + 1].Order : null;
            var createdId = EntityIds.New();
            if (first == last && from == 0 && to == 0 && left.Text.Length > 0)
            {
                var previous = first > 0 ? paragraphs[first - 1].Order : null;
                result = result.Insert(first, new(createdId, FractionalIndex.Between(previous, left.Order), "") { Kind = left.Kind })
                    .Insert(first + 1, left);
            }
            else
            {
                var newParagraph = new ChapterParagraph(createdId, FractionalIndex.Between(left.Order, nextOrder), "")
                    { Kind = left.Kind == BlockKind.SceneBreak ? BlockKind.Paragraph : left.Kind, AttributesJson = "{\"v\":1}" };
                result = result.Insert(first, left.WithContent(prefix)).Insert(first + 1, newParagraph.WithContent(suffix));
                if (start == end && from > 0 && from < left.Text.Length)
                    transition = new(before, new(result), ChapterStructure.Split, left.Id, createdId, from);
            }
            afterCaret = start + 1;
        }
        else if (last == first + 1 && left.Text.Length == 0 && left.Marks.IsEmpty && from == 0 && to == 0 && value.Length == 0)
        {
            // 删除空的前段时，后段继续使用原 ID。
            result = result.Insert(first, right);
        }
        else
        {
            var updated = left.WithContent(RichTextEdit.Join(prefix, value, commit ? RichTextEdit.StyleAt(left, from) : null, suffix));
            if (updated.Kind == BlockKind.SceneBreak && updated.Text.Length > 0) updated = updated with { Kind = BlockKind.Paragraph };
            result = result.Insert(first, updated);
            if (last == first + 1 && from == left.Text.Length && to == 0 && value.Length == 0)
                transition = new(before, new(result), ChapterStructure.Merge, left.Id, right.Id, from);
        }
        if (result.SequenceEqual(Content.Paragraphs)) return new(Content.Text, afterCaret, afterCaret);
        preview = new ChapterContent(result);
        if (!commit) return new(preview.Text, afterCaret, afterCaret);
        if (transition is not null) _transitions.Add(transition);
        return Record(preview, anchor, caret, afterCaret, afterCaret, group);
    }

    private ChapterView Record(ChapterContent after, int anchor, int caret, int afterAnchor, int afterCaret, Guid group = default)
    {
        if (group != Guid.Empty && group == _typingGroup && _undo.Count > 0 && _undo[^1].AfterCaret == anchor)
            _undo[^1] = _undo[^1] with { After = after, AfterAnchor = afterAnchor, AfterCaret = afterCaret };
        else
            _undo.Add(new(Content, anchor, caret, after, afterAnchor, afterCaret));
        _typingGroup = group;
        if (_undo.Count > UndoCapacity) _undo.RemoveAt(0);
        _redo.Clear();
        Content = after;
        return new(Content.Text, afterAnchor, afterCaret);
    }

    public ChapterView ToggleStyle(int anchor, int caret, TextStyle style)
    {
        if (anchor == caret || Content.Paragraphs.IsEmpty) return new(Content.Text, anchor, caret);
        var (first, from) = Locate(Content.Paragraphs, Math.Min(anchor, caret));
        var (last, to) = Locate(Content.Paragraphs, Math.Max(anchor, caret));
        var ranges = new List<(int Index, int Start, int End)>();
        var remove = true;
        for (var i = first; i <= last; i++)
        {
            var paragraph = Content.Paragraphs[i];
            var start = i == first ? from : 0;
            var end = i == last ? to : paragraph.Text.Length;
            if (start == end || paragraph.Text[start..end].All(c => c == '\n')) continue;
            RichTextEdit.ProtectRuby(paragraph, start, end);
            var styles = paragraph.Marks.Where(range => range.Mark is StyleMark && range.Start < end && start < range.End).ToArray();
            if (styles.Any(range => ((StyleMark)range.Mark).Style != style))
                throw new InvalidOperationException("选区已有其他格式。请先取消原格式。");
            var covered = styles.Sum(range => Math.Min(end, range.End) - Math.Max(start, range.Start)
                - paragraph.Text[Math.Max(start, range.Start)..Math.Min(end, range.End)].Count(c => c == '\n'));
            remove &= covered == end - start - paragraph.Text[start..end].Count(c => c == '\n');
            ranges.Add((i, start, end));
        }
        if (ranges.Count == 0) return new(Content.Text, anchor, caret);
        var result = Content.Paragraphs;
        foreach (var (index, start, end) in ranges)
            result = result.SetItem(index, RichTextEdit.SetStyle(result[index], start, end, style, remove));
        return Record(new(result), anchor, caret, anchor, caret);
    }

    public ChapterView SetBlockKind(int anchor, int caret, BlockKind kind)
    {
        if (!BlockNames.IsWritingBlock(kind)) throw new ArgumentException("不能将正文段落转换成卷或章。");
        return ChangeBlock(anchor, caret, paragraph =>
        {
            if (kind == BlockKind.SceneBreak && (paragraph.Text.Length != 0 || !paragraph.Marks.IsEmpty))
                throw new InvalidOperationException("请在空段落中插入场景分隔。");
            return paragraph with { Kind = kind };
        });
    }

    public ChapterView SetBlockAttributes(int anchor, int caret, BlockAttributes attributes) =>
        ChangeBlock(anchor, caret, paragraph => paragraph with { AttributesJson = attributes.ToJson() });

    public ChapterView AddComment(int anchor, int caret, string text)
    {
        CanonicalJson.ValidateText(text);
        if (string.IsNullOrWhiteSpace(text) || Content.Paragraphs.IsEmpty) return new(Content.Text, anchor, caret);
        var (index, position) = Locate(Content.Paragraphs, Math.Max(anchor, caret));
        var paragraph = Content.Paragraphs[index];
        if (paragraph.Kind == BlockKind.SceneBreak) throw new InvalidOperationException("场景分隔没有批注锚点。");
        var mark = new MarkRange(position, position, new CommentMark(EntityIds.New(), text));
        // EditContent 统一处理在格式内部新增锚点，以及新增格式覆盖已有锚点。
        var changed = paragraph.WithContent(new(paragraph.Text, paragraph.Marks.Add(mark)));
        return Record(new(Content.Paragraphs.SetItem(index, changed)), anchor, caret, anchor, caret);
    }

    public ChapterView EditComment(int anchor, int caret, string id, string text, bool reanchor)
    {
        CanonicalJson.ValidateText(text);
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("请填写批注。");
        var paragraphs = Content.Paragraphs;
        for (int i = 0; i < paragraphs.Count; i++)
        {
            var p = paragraphs[i];
            var original = p.Marks.FirstOrDefault(m => m.Mark is CommentMark c && c.Id == id);
            if (original == null) continue;
            var (index, pos) = reanchor ? Locate(paragraphs, Math.Max(anchor, caret)) : (i, original.Start);
            if (paragraphs[index].Kind == BlockKind.SceneBreak) throw new InvalidOperationException("场景分隔没有批注锚点。");
            paragraphs = paragraphs.SetItem(i, p with { Marks = p.Marks.Remove(original) });
            var target = paragraphs[index];
            var updated = target.WithContent(new(target.Text, target.Marks.Add(new(pos, pos, new CommentMark(id, text)))));
            return Record(new(paragraphs.SetItem(index, updated)), anchor, caret, anchor, caret);
        }
        throw new KeyNotFoundException("批注已经移除。");
    }

    public ChapterView RemoveComment(int anchor, int caret, string id)
    {
        for (var i = 0; i < Content.Paragraphs.Count; i++)
        {
            var paragraph = Content.Paragraphs[i];
            var marks = paragraph.Marks.RemoveAll(range => range.Mark is CommentMark comment && comment.Id == id);
            if (marks.Length == paragraph.Marks.Length) continue;
            return Record(new(Content.Paragraphs.SetItem(i, paragraph with { Marks = marks })), anchor, caret, anchor, caret);
        }
        return new(Content.Text, anchor, caret);
    }

    private ChapterView ChangeBlock(int anchor, int caret, Func<ChapterParagraph, ChapterParagraph> change)
    {
        var blocks = Content.Paragraphs;
        if (blocks.IsEmpty) blocks = blocks.Add(new(EntityIds.New(), "a0", ""));
        var (index, _) = Locate(blocks, caret);
        var paragraph = change(blocks[index]);
        if (paragraph == blocks[index] && !Content.Paragraphs.IsEmpty) return new(Content.Text, anchor, caret);
        return Record(new(blocks.SetItem(index, paragraph)), anchor, caret, anchor, caret);
    }

    public ChapterParagraph? BlockAt(int position) => Content.Paragraphs.IsEmpty
        ? null : Content.Paragraphs[Locate(Content.Paragraphs, position).Index];

    public ChapterView RemoveBlockAt(int anchor, int caret)
    {
        if (Content.Paragraphs.IsEmpty) return new(Content.Text, anchor, caret);
        var (index, offset) = Locate(Content.Paragraphs, caret);
        var result = new ChapterContent(Content.Paragraphs.RemoveAt(index));
        var nextCaret = Math.Min(caret - offset, result.Text.Length);
        return Record(result, anchor, caret, nextCaret, nextCaret);
    }

    public ChapterView? Undo()
    {
        _typingGroup = default;
        if (_undo.Count == 0) return null;
        var edit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(edit);
        Content = edit.Before;
        return new(Content.Text, edit.BeforeAnchor, edit.BeforeCaret);
    }

    public ChapterView? Redo()
    {
        _typingGroup = default;
        if (!_redo.TryPop(out var edit)) return null;
        _undo.Add(edit);
        Content = edit.After;
        return new(Content.Text, edit.AfterAnchor, edit.AfterCaret);
    }

    public string ParagraphAt(int offset)
    {
        if (Content.Paragraphs.Count == 0) return "";
        return Content.Paragraphs[Locate(Content.Paragraphs, offset).Index].Id;
    }

    public ChapterCapture Capture() => new(Content, [.. _transitions], _transitionStart);

    // 保存期间允许继续编辑。只移除已经提交的那批结构变化。
    public void Acknowledge(ChapterCapture saved)
    {
        var end = saved.TransitionStart + saved.Transitions.Length;
        _transitions.RemoveRange(0, checked((int)(end - _transitionStart)));
        _transitionStart = end;
    }

    internal ChapterCapture SkipSavedTransitions(ChapterCapture capture)
    {
        var skip = checked((int)(_transitionStart - capture.TransitionStart));
        return skip == 0 ? capture : capture with
        {
            Transitions = capture.Transitions.RemoveRange(0, skip),
            TransitionStart = _transitionStart
        };
    }

    private static (int Index, int Offset) Locate(ImmutableList<ChapterParagraph> paragraphs, int offset)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        for (var index = 0; index < paragraphs.Count; index++)
        {
            var length = paragraphs[index].Text.Length;
            if (offset <= length) return (index, offset);
            offset -= length + 1;
        }
        throw new ArgumentOutOfRangeException(nameof(offset));
    }
}
