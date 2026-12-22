using Everleaf.Core.Domain;

namespace Everleaf.Application;

/// <summary>坐标均为 UTF-16 code unit。客户端在 IME 确认后才提交命令。</summary>
public abstract record EditorCommand;
public sealed record ReplaceText(int Anchor, int Caret, string Text, bool SplitParagraph = false) : EditorCommand;
/// <summary>一次已确认的连续输入。客户端在停顿或移动光标时更换组 ID，粘贴和选区替换仍使用 ReplaceText。</summary>
public sealed record TypeText(int Position, string Text, Guid Group) : EditorCommand;
public sealed record ToggleTextStyle(int Anchor, int Caret, TextStyle Style) : EditorCommand;
public sealed record SetParagraphKind(int Anchor, int Caret, BlockKind Kind) : EditorCommand;
public sealed record SetParagraphAttributes(int Anchor, int Caret, BlockAttributes Attributes) : EditorCommand;
public sealed record AddComment(int Anchor, int Caret, string Text) : EditorCommand;
public sealed record EditComment(int Anchor, int Caret, string CommentId, string Text, bool Reanchor = false) : EditorCommand;
public sealed record RemoveComment(int Anchor, int Caret, string CommentId) : EditorCommand;
public sealed record DeleteParagraph(int Anchor, int Caret) : EditorCommand;
public sealed record UndoEdit : EditorCommand;
public sealed record RedoEdit : EditorCommand;
