using Everleaf.Core.Domain;
using Everleaf.Core.Services;

internal static class AutosaveChecks
{
    internal static async Task RunAsync()
    {
        var clock = new ManualClock();
        var editor = new ChapterEditor(new([]));
        var saved = new List<string>();
        var blockSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockNext = false;
        var failNext = false;
        var autosave = new ChapterAutosave(editor, 0, (revision, capture) =>
        {
            if (failNext) throw new IOException("模拟写入失败");
            if (blockNext)
            {
                blockSave.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            saved.Add(capture.Content.Text);
            return revision + 1;
        }, clock);
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            count++;
        }
        void Type(string value)
        {
            var end = editor.Content.Text.Length;
            editor.Replace(end, end, value);
            autosave.MarkEdited();
        }
        Type("甲");
        clock.Advance(1);
        await autosave.SaveIfDueAsync();
        Check(saved.Count == 0 && autosave.Status == SaveStatus.Pending, "满两秒前不应启动空闲保存");
        clock.Advance(1);
        await autosave.SaveIfDueAsync();
        Check(saved.SequenceEqual(["甲"]) && autosave.Status == SaveStatus.Saved, "空闲两秒应提交");
        for (var second = 0; second < 14; second++)
        {
            Type("乙");
            clock.Advance(1);
            await autosave.SaveIfDueAsync();
        }
        Check(saved.Count == 1, "连续写作时应等到最长窗口");
        Type("丙");
        clock.Advance(1);
        await autosave.SaveIfDueAsync();
        Check(saved.Count == 2 && saved[^1].EndsWith("丙"), "达到 15 秒应保存，即使继续输入");

        blockNext = true;
        Type("旧");
        clock.Advance(2);
        var firstSave = autosave.SaveIfDueAsync();
        Check(autosave.Status == SaveStatus.Saving, "提交中不能显示已保存");
        Type("新");
        blockSave.SetResult();
        await firstSave;
        Check(autosave.IsDirty && autosave.Status == SaveStatus.Pending && saved[^1].EndsWith("旧"), "提交中后续输入应归入下一批");
        blockNext = false;
        await autosave.FlushAsync();
        Check(saved[^1].EndsWith("旧新") && !autosave.IsDirty, "关闭保存应等待最新代次");
        failNext = true;
        Type("保留");
        Check(!await autosave.FlushAsync() && autosave.IsDirty && autosave.Status == SaveStatus.Failed, "保存失败应阻止关闭");
        Check(editor.Content.Text.EndsWith("保留") && !saved[^1].EndsWith("保留"), "失败后内存稿仍可导出");
        failNext = false;
        Check(await autosave.FlushAsync() && saved[^1].EndsWith("保留"), "失败后可以重试");
        Console.WriteLine($"PASS: {count} autosave checks");
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(int seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
    }
}
