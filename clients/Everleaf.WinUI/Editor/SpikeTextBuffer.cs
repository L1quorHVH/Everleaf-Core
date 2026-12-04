using System.Globalization;

namespace Everleaf.Editor;

/// <summary>
/// P0 的纯文本试验模型。索引使用 WinUI / DirectWrite 的 UTF-16 坐标；
/// 移动和删除按文本元素边界执行，避免拆开代理对、组合音标与 emoji。
/// 这不是 P1 的 AST，也不承担持久化、历史和格式行为。
/// </summary>
public sealed class SpikeTextBuffer
{
    public string Text { get; private set; } = string.Empty;
    public int Anchor { get; private set; }
    public int Caret { get; private set; }
    public int SelectionStart => Math.Min(Anchor, Caret);
    public int SelectionLength => Math.Abs(Anchor - Caret);
    public bool IsComposing { get; private set; }
    public string Composition { get; private set; } = string.Empty;
    public string DisplayText => IsComposing
        ? Text[..SelectionStart] + Composition + Text[(SelectionStart + SelectionLength)..]
        : Text;
    public int DisplayCaret => IsComposing ? SelectionStart + Composition.Length : Caret;
    public event Action? Changed;
    public event Action<int, int, string, bool>? EditRequested;

    public void ShowView(string text, int anchor, int caret)
    {
        Text = text;
        Anchor = anchor;
        Caret = caret;
        Changed?.Invoke();
    }

    public void Reset(string text)
    {
        if (IsComposing) return;
        Text = Normalize(text);
        Anchor = Caret = Text.Length;
        Changed?.Invoke();
    }

    public void Select(int position, bool extend = false)
    {
        if (IsComposing) return;
        Caret = BoundaryAtOrBefore(position);
        if (!extend) Anchor = Caret;
        Changed?.Invoke();
    }

    public void SelectAll()
    {
        if (IsComposing) return;
        Anchor = 0;
        Caret = Text.Length;
        Changed?.Invoke();
    }

    public void Move(int direction, bool extend)
    {
        if (IsComposing) return;
        if (!extend && SelectionLength > 0)
            Select(direction < 0 ? SelectionStart : SelectionStart + SelectionLength);
        else
            Select(AdjacentBoundary(Caret, direction), extend);
    }

    public void Delete(int direction)
    {
        if (IsComposing) return;
        var anchor = SelectionLength == 0 ? AdjacentBoundary(Caret, direction) : Anchor;
        Replace(anchor, Caret, string.Empty, false);
    }

    public void ReplaceSelection(string text, bool split = false)
    {
        if (IsComposing) return;
        Replace(Anchor, Caret, text, split);
    }

    private void Replace(int anchor, int caret, string text, bool split)
    {
        if (EditRequested is { } edit)
        {
            edit(anchor, caret, text, split);
            return;
        }
        var start = Math.Min(anchor, caret);
        var end = Math.Max(anchor, caret);
        var normalized = Normalize(text);
        Text = Text[..start] + normalized + Text[end..];
        Anchor = Caret = start + normalized.Length;
        Changed?.Invoke();
    }

    public void BeginComposition()
    {
        if (IsComposing) return;
        // 保留原选区与已提交正文。取消组合时，无需从临时串反推原文。
        IsComposing = true;
        Composition = string.Empty;
        Changed?.Invoke();
    }

    public void PreviewComposition(string text)
    {
        if (!IsComposing) return;
        Composition = Normalize(text);
        Changed?.Invoke();
    }

    public void EndComposition(string committedText)
    {
        if (!IsComposing) return;
        IsComposing = false;
        Composition = string.Empty;
        // 空串表示取消：不能删除原选区。上屏只做一次 ReplaceSelection。
        if (committedText.Length > 0) ReplaceSelection(committedText);
        else Changed?.Invoke();
    }

    private int BoundaryAtOrBefore(int position)
    {
        position = Math.Clamp(position, 0, Text.Length);
        if (position == Text.Length) return position;
        var result = 0;
        foreach (var boundary in StringInfo.ParseCombiningCharacters(Text))
        {
            if (boundary > position) break;
            result = boundary;
        }
        return result;
    }

    private int AdjacentBoundary(int position, int direction)
    {
        var previous = 0;
        foreach (var boundary in StringInfo.ParseCombiningCharacters(Text))
        {
            if (direction < 0 && boundary >= position) return previous;
            if (direction > 0 && boundary > position) return boundary;
            previous = boundary;
        }
        return direction < 0 ? previous : Text.Length;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
