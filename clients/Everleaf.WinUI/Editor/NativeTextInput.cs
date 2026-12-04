namespace Everleaf.Editor;

internal enum InputDrain { None, Ordinary, Committed, Cancelled }

/// <summary>把原生缓冲中的普通输入和 IME 结果交给稿纸。此类从不直接改写 TextBox。</summary>
internal sealed class NativeTextInput(SpikeTextBuffer buffer)
{
    private int _consumedPrefix;
    private bool _ending;
    internal int Starts { get; private set; }
    internal int Commits { get; private set; }

    internal void Start(string text, int startIndex)
    {
        if (buffer.IsComposing && !_ending) return;
        var start = Math.Clamp(startIndex, 0, text.Length);
        // 有些输入法连续选词时，下一轮开始早于派发队列清理缓冲。
        // 新组合的起点以前属于上一轮，只交付一次。
        if (_ending) Complete(text, start);
        if (start > _consumedPrefix) buffer.ReplaceSelection(text[_consumedPrefix..start]);
        _consumedPrefix = start;
        Starts++;
        buffer.BeginComposition();
    }

    internal void Preview(string text, int startIndex, int length)
    {
        if (!buffer.IsComposing || _ending) return;
        var start = Math.Clamp(startIndex, 0, text.Length);
        var count = Math.Clamp(length, 0, text.Length - start);
        buffer.PreviewComposition(text.Substring(start, count));
    }

    internal bool End()
    {
        if (!buffer.IsComposing || _ending) return false;
        _ending = true;
        return true;
    }

    internal bool CancelUnfinished()
    {
        if (!buffer.IsComposing || _ending) return false;
        _consumedPrefix = 0;
        buffer.EndComposition("");
        return true;
    }

    internal InputDrain Drain(string text, bool allowCompositionResult)
    {
        if (_ending && allowCompositionResult)
        {
            var result = Complete(text, text.Length);
            _consumedPrefix = 0;
            return result;
        }
        if (buffer.IsComposing || text.Length == 0) return InputDrain.None;
        var pending = text[Math.Min(_consumedPrefix, text.Length)..];
        _consumedPrefix = 0;
        if (pending.Length > 0) buffer.ReplaceSelection(pending);
        return InputDrain.Ordinary;
    }

    private InputDrain Complete(string text, int end)
    {
        var confirmed = text[Math.Min(_consumedPrefix, end)..end];
        _consumedPrefix = end;
        _ending = false;
        if (confirmed.Length > 0) Commits++;
        buffer.EndComposition(confirmed);
        return confirmed.Length > 0 ? InputDrain.Committed : InputDrain.Cancelled;
    }
}
