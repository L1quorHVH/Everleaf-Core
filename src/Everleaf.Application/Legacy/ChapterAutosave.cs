using Everleaf.Core.Domain;

namespace Everleaf.Core.Services;

public enum SaveStatus { Saved, Pending, Saving, Failed }

/// <summary>
/// 由编辑器所属线程驱动。后台线程只拿不可变快照，提交后回到调用线程确认保存代次。
/// </summary>
public sealed class ChapterAutosave
{
    private readonly ChapterEditor _editor;
    private readonly Func<long, ChapterCapture, DateOnly, long> _save;
    private readonly TimeProvider _clock;
    private long _revision;
    private long _generation;
    private long _savedGeneration;
    private long? _pendingSince;
    private long _lastEdit;
    private long? _failedAt;
    private TaskCompletionSource<bool>? _inFlight;
    private readonly LinkedList<DatedCapture> _earlierDays = new();
    private DatedCapture? _latest;
    private long _savingGeneration;
    private sealed record DatedCapture(DateOnly Date, long Generation, ChapterCapture Capture);

    public SaveStatus Status { get; private set; } = SaveStatus.Saved;
    public Exception? Error { get; private set; }
    public bool IsDirty => _generation != _savedGeneration;
    public long Revision => _revision;
    public event Action? Changed;

    public void AdoptRevision(long sequence)
    {
        if (IsDirty || _inFlight is not null) throw new InvalidOperationException("请先保存正文再更新目录。");
        _revision = Math.Max(_revision, sequence);
    }

    public ChapterAutosave(ChapterEditor editor, long revision, Func<long, ChapterCapture, long> save, TimeProvider? clock = null)
        : this(editor, revision, (sequence, capture, _) => save(sequence, capture), clock) { }

    public ChapterAutosave(ChapterEditor editor, long revision, Func<long, ChapterCapture, DateOnly, long> save, TimeProvider? clock = null)
    {
        _editor = editor;
        _revision = revision;
        _save = save;
        _clock = clock ?? TimeProvider.System;
    }

    public void MarkEdited()
    {
        _generation++;
        var date = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        // 日界按编辑发生的日期。午夜前的快照优先提交，即使它当时还未达防抖时长。
        if (_latest is { } latest && latest.Date != date && latest.Generation > Math.Max(_savedGeneration, _savingGeneration))
            _earlierDays.AddLast(latest);
        _latest = new(date, _generation, _editor.Capture());
        _lastEdit = _clock.GetTimestamp();
        _pendingSince ??= _lastEdit;
        if (Status == SaveStatus.Saved) SetStatus(SaveStatus.Pending);
    }

    public Task<bool> SaveIfDueAsync()
    {
        if (_inFlight is not null || !IsDirty) return Task.FromResult(true);
        var now = _clock.GetTimestamp();
        if (_failedAt is { } failed && _clock.GetElapsedTime(failed, now) < TimeSpan.FromSeconds(5))
            return Task.FromResult(false);
        if (_clock.GetElapsedTime(_lastEdit, now) < TimeSpan.FromSeconds(2) &&
            _clock.GetElapsedTime(_pendingSince!.Value, now) < TimeSpan.FromSeconds(15)) return Task.FromResult(true);
        return SaveOnceAsync();
    }

    public async Task<bool> FlushAsync()
    {
        while (IsDirty)
            if (!await (_inFlight?.Task ?? SaveOnceAsync())) return false;
        return true;
    }

    private async Task<bool> SaveOnceAsync()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _inFlight = completion;
        var earlier = _earlierDays.First?.Value;
        var current = earlier ?? _latest!;
        var generation = current.Generation;
        _savingGeneration = generation;
        var since = _pendingSince;
        var capture = _editor.SkipSavedTransitions(current.Capture);
        var revision = _revision;
        if (generation == _generation) _pendingSince = null;
        SetStatus(SaveStatus.Saving);
        var success = false;
        try
        {
            _revision = await Task.Run(() => _save(revision, capture, current.Date));
            _editor.Acknowledge(capture);
            if (earlier is not null) _earlierDays.RemoveFirst();
            _savedGeneration = generation;
            _failedAt = null;
            Error = null;
            success = true;
        }
        catch (Exception error)
        {
            if (earlier is null && _latest!.Date != current.Date) _earlierDays.AddFirst(current);
            _failedAt = _clock.GetTimestamp();
            _pendingSince = since ?? _pendingSince;
            Error = error;
        }
        finally
        {
            _inFlight = null;
            _savingGeneration = 0;
            completion.SetResult(success);
            SetStatus(success ? (IsDirty ? SaveStatus.Pending : SaveStatus.Saved) : SaveStatus.Failed);
        }
        return success;
    }

    private void SetStatus(SaveStatus status)
    {
        Status = status;
        Changed?.Invoke();
    }
}
