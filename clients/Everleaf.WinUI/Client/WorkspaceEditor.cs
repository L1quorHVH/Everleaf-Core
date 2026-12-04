using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Client;

/// <summary>平台编辑视图的命令桥；唯一正文和撤销栈在 Workspace 中。</summary>
public sealed class WorkspaceEditor
{
    private readonly Everleaf.Application.Workspace? _workspace;
    private EditorSnapshot _last;
    public WorkspaceEditor(Everleaf.Application.Workspace workspace)
    {
        _workspace = workspace;
        _last = workspace.Snapshot.Editor ?? throw new InvalidOperationException("尚未打开章节。");
    }
    public WorkspaceEditor(ChapterContent historical)
    {
        _last = new("historical", "", "", 0, 0, historical, new(historical.Text, 0, 0), new("旧稿", null, []),
            true, false, SessionSaveState.Saved, null);
    }
    private EditorSnapshot View
    {
        get
        {
            var current = _workspace?.Snapshot.Editor;
            if (current?.SessionId == _last.SessionId) _last = current;
            // 切章期间允许旧画布绘制最后的不可变视图，但旧命令仍由核心拒绝。
            return _last;
        }
    }
    public ChapterContent Content => View.Content;
    public string SessionId => _last.SessionId;
    public ChapterView Replace(int anchor, int caret, string text, bool split = false) => Execute(new ReplaceText(anchor, caret, text, split));
    public ChapterView ToggleStyle(int anchor, int caret, TextStyle style) => Execute(new ToggleTextStyle(anchor, caret, style));
    public ChapterView SetBlockKind(int anchor, int caret, BlockKind kind) => Execute(new SetParagraphKind(anchor, caret, kind));
    public ChapterView SetBlockAttributes(int anchor, int caret, BlockAttributes attributes) => Execute(new SetParagraphAttributes(anchor, caret, attributes));
    public ChapterView AddComment(int anchor, int caret, string text) => Execute(new AddComment(anchor, caret, text));
    public ChapterView RemoveComment(int anchor, int caret, string id) => Execute(new RemoveComment(anchor, caret, id));
    public ChapterView RemoveBlockAt(int anchor, int caret) => Execute(new DeleteParagraph(anchor, caret));
    public ChapterContent Preview(int anchor, int caret, string text) => new ChapterEditor(Content).Preview(anchor, caret, text);
    public ChapterParagraph? BlockAt(int position) => new ChapterEditor(Content).BlockAt(position);
    public string ParagraphAt(int position) => new ChapterEditor(Content).ParagraphAt(position);
    public ChapterView? Undo() => UndoOrRedo(new UndoEdit());
    public ChapterView? Redo() => UndoOrRedo(new RedoEdit());
    private ChapterView? UndoOrRedo(EditorCommand command)
    {
        var generation = View.Generation;
        var view = Execute(command);
        return generation == _last.Generation ? null : view;
    }
    private ChapterView Execute(EditorCommand command)
    {
        if (_workspace is null) throw new InvalidOperationException("历史稿件只读。");
        var snapshot = WorkspaceClient.Require(_workspace.Edit(View.Token, command));
        _last = snapshot.Editor!;
        return _last.View;
    }
}
