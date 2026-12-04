using Everleaf.Client;
using System.Diagnostics;
using Everleaf.Core.Domain;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Text.Core;

namespace Everleaf.Editor;

/// <summary>单画布和原生输入桥。输入法暂态只存在于画布的编辑视图。</summary>
public sealed partial class EditorHost : UserControl
{
    private readonly SpikeTextBuffer _buffer = new();
    private readonly NativeTextInput _nativeInput;
    private WorkspaceEditor? _chapter;
    private bool _writable;
    private float _fontSize = 20;
    private float LineHeight => PaperTextFormat.LineHeight(_fontSize);
    private Windows.UI.Color _ink = Windows.UI.Color.FromArgb(255, 52, 61, 53);
    private Windows.UI.Color _selection = Windows.UI.Color.FromArgb(90, 153, 178, 155);
    private Windows.UI.Color _quiet = Windows.UI.Color.FromArgb(255, 108, 99, 87);
    private Windows.UI.Color _accent = Windows.UI.Color.FromArgb(255, 179, 60, 40);
    private Windows.UI.Color _paper = Windows.UI.Color.FromArgb(255, 250, 247, 240);
    private Windows.UI.Color _surround = Windows.UI.Color.FromArgb(255, 238, 233, 224);
    private Windows.UI.Color _paperEdge = Windows.UI.Color.FromArgb(255, 218, 209, 196);
    private bool _immersive;
    public bool IsComposing => _buffer.IsComposing;
    public void FocusInput()
    {
        if (!InputProxy.Focus(FocusState.Programmatic)) TraceInput("焦点请求未成功");
    }
    private string? _focusedParagraph;
    private PaperLayout? _layout;
    private ChapterContent? _layoutSource;
    private bool _shownComposition;
    private string? _layoutText;
    private float _layoutWidth;
    private bool _layoutComposing;
    private int _layoutCompositionStart;
    private bool _clearingProxy;
    private bool _dragging;
    private bool _drainQueued;
    private bool _caretVisible = true;
    private bool _revealCaret;
    private readonly DispatcherTimer _caretTimer = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private string _coreTextProbe = "A 尚未探测";
    private double _layoutMilliseconds;
    private float PaperWidth => (float)Math.Clamp(Surface.ActualWidth - 24, 0, 768);
    private float TextColumnWidth
    {
        get
        {
            var margin = Math.Min(Math.Clamp((PaperWidth - 620) / 2, 52, 74), Math.Max(0, (PaperWidth - 80) / 2));
            return Math.Clamp(PaperWidth - margin * 2, 1, 620);
        }
    }
    private float OriginX => Math.Max(0, ((float)Surface.ActualWidth - TextColumnWidth) / 2);
    private float HeaderInset => _immersive ? 56 : 76;
    private float BodyInset => ChapterHeader is null ? 40 : HeaderInset + (float)HeaderPresenter.ActualHeight + 16;
    private float OriginY => BodyInset - (float)VerticalScroll.Value;

    public static readonly DependencyProperty ChapterHeaderProperty = DependencyProperty.Register(
        nameof(ChapterHeader), typeof(FrameworkElement), typeof(EditorHost), new PropertyMetadata(null, ChapterHeaderChanged));

    public FrameworkElement? ChapterHeader
    {
        get => (FrameworkElement?)GetValue(ChapterHeaderProperty);
        set => SetValue(ChapterHeaderProperty, value);
    }

    private static void ChapterHeaderChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
    {
        var host = (EditorHost)owner;
        host.HeaderPresenter.Content = args.NewValue;
        host.UpdateHeaderPosition();
    }

    public event Action<string>? DiagnosticsChanged;
    public event Action? ChapterEdited;
    public event Action? CheckpointRequested;
    public event Action<string>? EditRejected;

    public EditorHost()
    {
        _nativeInput = new(_buffer);
        InitializeComponent();
        InputProxy.FontFamily = new FontFamily(PaperTextFormat.ManuscriptFont);
        _buffer.Changed += BufferChanged;
        _caretTimer.Tick += (_, _) => { _caretVisible = !_caretVisible; Surface.Invalidate(); };
        Loaded += (_, _) =>
        {
            if (DiagnosticsChanged is not null) ProbeCoreText();
            _caretTimer.Start();
            Surface.Invalidate();
        };
        Unloaded += (_, _) =>
        {
            _caretTimer.Stop();
            _layout?.Dispose();
            _layout = null;
            _layoutText = null;
        };
    }

    public void LoadSample(bool longSample)
    {
        if (_buffer.IsComposing) return;
        var seed = "雨停以后，窗外的树叶仍在轻轻摇晃。她翻开笔记，写下故事的第一行。";
        _buffer.Reset(longSample ? string.Concat(Enumerable.Repeat(seed, 160))[..5000] : seed);
        _buffer.Select(0);
        VerticalScroll.Value = 0;
        FocusInput();
    }

    public void OpenChapter(WorkspaceEditor chapter, bool writable)
    {
        if (_chapter is null) _buffer.EditRequested += ApplyEdit;
        _chapter = chapter;
        _writable = writable;
        InputProxy.IsReadOnly = !writable;
        InputProxy.IsTabStop = true;
        _focusedParagraph = null;
        VerticalScroll.Value = 0;
        _buffer.ShowView(chapter.Content.Text, 0, 0);
        FocusInput();
    }

    internal void SetAppearance(ThemePalette palette, int fontSize)
    {
        _fontSize = fontSize;
        _paper = palette.Paper;
        _surround = palette.Shell;
        _paperEdge = palette.Rule;
        _ink = palette.ManuscriptInk;
        _quiet = palette.Quiet;
        _accent = palette.Accent;
        _selection = palette.Selection;
        UpdatePaperColors();
        InputProxy.FontSize = fontSize;
        InputProxy.Height = Math.Max(32, LineHeight);
        _layoutText = null;
        Surface.Invalidate();
    }

    public void SetImmersive(bool enabled)
    {
        if (_immersive == enabled) return;
        _immersive = enabled;
        UpdatePaperColors();
        UpdateScrollRange();
        UpdateHeaderPosition();
        Surface.Invalidate();
    }

    private void UpdatePaperColors()
    {
        var background = _immersive ? _paper : _surround;
        Viewport.Background = new SolidColorBrush(background);
        Surface.ClearColor = background;
    }

    private void UpdateHeaderPosition()
    {
        // 标题、情节点和正文共用一个横向度量和一个纵向滚动偏移。
        var top = HeaderInset - VerticalScroll.Value;
        HeaderPresenter.Width = TextColumnWidth;
        HeaderPresenter.IsHitTestVisible = top + HeaderPresenter.ActualHeight > 0;
        Canvas.SetLeft(HeaderPresenter, OriginX);
        Canvas.SetTop(HeaderPresenter, top);
    }

    private void UpdateScrollRange()
    {
        if (_layout is null) return;
        VerticalScroll.Maximum = Math.Max(0, BodyInset + _layout.Height + 40 - Surface.ActualHeight);
        VerticalScroll.ViewportSize = Surface.ActualHeight;
        VerticalScroll.LargeChange = Math.Max(36, Surface.ActualHeight - 72);
    }

    private void HeaderPresenter_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateHeaderPosition();
        UpdateScrollRange();
        Surface.Invalidate();
    }

    public bool DrainCommittedInput()
    {
        DrainOrdinaryInput();
        return !_buffer.IsComposing;
    }

    public void ToggleInputProxyPreview()
    {
        Canvas.SetZIndex(InputLayer, Canvas.GetZIndex(InputLayer) == 0 ? 1 : 0);
        FocusInput();
    }

    private void ApplyEdit(int anchor, int caret, string value, bool split)
    {
        if (!_writable || _chapter is null) return;
        RunEdit(chapter => chapter.Replace(anchor, caret, value, split));
    }

    private void RunEdit(Func<WorkspaceEditor, ChapterView> edit)
    {
        if (!_writable || _chapter is null) return;
        var before = _chapter.Content;
        try { ShowChapterView(edit(_chapter), before); }
        catch (InvalidOperationException error)
        {
            EditRejected?.Invoke(error.Message);
            Surface.Invalidate();
        }
    }

    private void ShowChapterView(ChapterView view, ChapterContent before)
    {
        if (!ReferenceEquals(before, _chapter!.Content)) ChapterEdited?.Invoke();
        _buffer.ShowView(view.Text, view.Anchor, view.Caret);
    }

    private void UndoOrRedo(bool redo)
    {
        if (!_writable || _chapter is null) return;
        var before = _chapter.Content;
        var view = redo ? _chapter.Redo() : _chapter.Undo();
        if (view is { } restored) ShowChapterView(restored, before);
    }

    private void ProbeCoreText()
    {
        try
        {
            // 路线 A 的最小可用性探测。成功创建不等于完成候选窗与事件接入验收。
            var manager = CoreTextServicesManager.GetForCurrentView();
            var context = manager?.CreateEditContext();
            _coreTextProbe = context is null ? "A 无可用上下文" : "A 可创建，事件接入待验证";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _coreTextProbe = $"A 不可用 (0x{ex.HResult:X8})";
        }
        PublishDiagnostics();
    }

    private void BufferChanged()
    {
        _caretVisible = true;
        _revealCaret = !_buffer.IsComposing;
        Surface.Invalidate();
        PublishDiagnostics();
        if (_chapter is not null && !_buffer.IsComposing)
        {
            var paragraph = _chapter.ParagraphAt(_buffer.Caret);
            var leftParagraph = _focusedParagraph is not null && _focusedParagraph != paragraph;
            _focusedParagraph = paragraph;
            if (leftParagraph) CheckpointRequested?.Invoke();
        }
    }

    private void EnsureLayout()
    {
        var width = TextColumnWidth;
        var text = _buffer.DisplayText;
        var content = _chapter?.Content;
        if (_layout is not null && _layoutText == text && Math.Abs(width - _layoutWidth) < .5 &&
            ReferenceEquals(_layoutSource, content) && _layoutComposing == _buffer.IsComposing &&
            (!_buffer.IsComposing || _layoutCompositionStart == _buffer.SelectionStart)) return;
        var watch = Stopwatch.StartNew();
        _shownComposition = _buffer.IsComposing;
        var display = content;
        if (_buffer.IsComposing && _chapter is not null)
        {
            try { display = _chapter.Preview(_buffer.Anchor, _buffer.Caret, _buffer.Composition); }
            catch (InvalidOperationException)
            {
                // 注音或场景分隔受保护时，显示原始排版，确认输入时再提示原因。
                _shownComposition = false;
            }
        }
        IEnumerable<ChapterParagraph> paragraphs = display is not null && !display.Paragraphs.IsEmpty
            ? display.Paragraphs : [new ChapterParagraph("", "", content is null ? text : "")];
        _layout ??= new PaperLayout();
        _layout.Rebuild(Surface, paragraphs, width, _fontSize, lab: _chapter is null);
        _layoutMilliseconds = watch.Elapsed.TotalMilliseconds;
        _layoutText = text;
        _layoutSource = content;
        _layoutWidth = width;
        _layoutComposing = _buffer.IsComposing;
        _layoutCompositionStart = _buffer.SelectionStart;
        UpdateScrollRange();
        PublishDiagnostics();
    }

    private void Surface_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        EnsureLayout();
        if (_layout is null) return;
        var (caret, caretHeight) = _layout.Caret(_shownComposition ? _buffer.DisplayCaret : _buffer.Caret);
        if (_revealCaret)
        {
            _revealCaret = false;
            var top = OriginY + caret.Y;
            if (top < 16) VerticalScroll.Value += top - 16;
            else if (top + caretHeight > Surface.ActualHeight - 16)
                VerticalScroll.Value += top + caretHeight - Surface.ActualHeight + 16;
        }
        var drawing = args.DrawingSession;
        if (!_immersive && PaperWidth > 0)
        {
            var left = ((float)Surface.ActualWidth - PaperWidth) / 2;
            var height = (float)Surface.ActualHeight;
            drawing.FillRectangle(left, 0, PaperWidth, height, _paper);
            drawing.DrawLine(left, 0, left, height, _paperEdge, .6f);
            drawing.DrawLine(left + PaperWidth, 0, left + PaperWidth, height, _paperEdge, .6f);
        }
        _layout.Draw(drawing, OriginX, OriginY, (float)Surface.ActualHeight, _ink, _quiet, _accent, _selection,
            _buffer.SelectionStart, _buffer.IsComposing ? 0 : _buffer.SelectionLength,
            _buffer.SelectionStart, _shownComposition ? _buffer.Composition.Length : 0);
        UpdateFormatBar();
        var x = OriginX + caret.X;
        var y = OriginY + caret.Y;
        if (InputProxy.FocusState != FocusState.Unfocused && (_caretVisible || _buffer.IsComposing))
            drawing.DrawLine(x, y, x, y + caretHeight, _ink, 1.5f);

        // 保证代理位于窗口内。组合期间保持原定位，避免候选窗随预览重排跳动。
        if (!_buffer.IsComposing)
        {
            Canvas.SetLeft(InputProxy, Math.Clamp(x, 0, Math.Max(0, Surface.ActualWidth - 48)));
            Canvas.SetTop(InputProxy, Math.Clamp(y, 0, Math.Max(0, Surface.ActualHeight - InputProxy.Height)));
            InputProxy.Width = Math.Clamp(Surface.ActualWidth - x, 48, 240);
        }
    }

    private int HitPosition(Windows.Foundation.Point point)
    {
        if (_layout is null) return 0;
        return Math.Clamp(_layout.Hit((float)point.X - OriginX, (float)point.Y - OriginY), 0, _buffer.Text.Length);
    }

    private void Surface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_buffer.IsComposing || !e.GetCurrentPoint(Surface).Properties.IsLeftButtonPressed) return;
        FocusInput();
        DrainOrdinaryInput();
        _buffer.Select(HitPosition(e.GetCurrentPoint(Surface).Position), IsKeyDown(VirtualKey.Shift));
        _dragging = Surface.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Surface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging) _buffer.Select(HitPosition(e.GetCurrentPoint(Surface).Position), extend: true);
    }

    private void Surface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        Surface.ReleasePointerCapture(e.Pointer);
        Surface.Invalidate();
    }

    private void Surface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        Surface.Invalidate();
    }
    private void Surface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        VerticalScroll.Value -= e.GetCurrentPoint(Surface).Properties.MouseWheelDelta * .6;
        e.Handled = true;
    }
    private void VerticalScroll_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (Surface is null || HeaderPresenter is null) return;
        UpdateHeaderPosition();
        Surface.Invalidate();
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Surface is null || HeaderPresenter is null) return;
        Viewport.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        UpdateHeaderPosition();
        UpdateScrollRange();
        Surface.Invalidate();
    }
    private void InputProxy_FocusChanged(object sender, RoutedEventArgs e)
    {
        Surface.Invalidate();
        TraceInput(InputProxy.FocusState == FocusState.Unfocused ? "失去焦点" : "获得焦点");
        if (InputProxy.FocusState == FocusState.Unfocused)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                DrainNativeInput(allowCompositionResult: true);
                // 个别 IME 失焦时没有结束通知。丢弃未确认的候选而保留原选区，
                // 让再次进入稿纸时能重新开始输入。
                if (InputProxy.FocusState == FocusState.Unfocused && _nativeInput.CancelUnfinished())
                {
                    ClearProxy();
                    TraceInput("失焦时取消未确认组合");
                }
                CheckpointRequested?.Invoke();
            });
    }

    private void InputProxy_CompositionStarted(TextBox sender, TextCompositionStartedEventArgs args)
    {
        _nativeInput.Start(sender.Text, args.StartIndex);
        TraceInput("组合开始");
    }

    private void InputProxy_CompositionChanged(TextBox sender, TextCompositionChangedEventArgs args)
        => _nativeInput.Preview(sender.Text, args.StartIndex, args.Length);

    private void InputProxy_CompositionEnded(TextBox sender, TextCompositionEndedEventArgs args)
    {
        if (!_nativeInput.End()) return;
        TraceInput("收到组合结束");
        QueueInputDrain();
    }

    private void InputProxy_TextChanging(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (!_clearingProxy) QueueInputDrain();
    }

    private void QueueInputDrain()
    {
        if (_drainQueued) return;
        _drainQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _drainQueued = false;
            // 等当前 WinUI 回调返回，再读取最终上屏串和清空代理。
            DrainNativeInput(allowCompositionResult: true);
        });
    }

    private void DrainOrdinaryInput() => DrainNativeInput(allowCompositionResult: false);

    private void DrainNativeInput(bool allowCompositionResult)
    {
        if (_clearingProxy) return;
        var result = _nativeInput.Drain(InputProxy.Text, allowCompositionResult);
        if (result == InputDrain.None) return;
        ClearProxy();
        TraceInput(result switch
        {
            InputDrain.Committed => "已上屏",
            InputDrain.Cancelled => "已取消",
            _ => "普通输入已交付"
        });
    }

    private void ClearProxy()
    {
        _clearingProxy = true;
        try { InputProxy.Text = string.Empty; }
        finally { _clearingProxy = false; }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private void InputProxy_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // 组合时的 Enter/Escape/方向键完全交给系统输入法，不能解释为正文命令。
        if (_buffer.IsComposing) return;
        var shift = IsKeyDown(VirtualKey.Shift);
        var control = IsKeyDown(VirtualKey.Control);
        if (shift && e.Key == VirtualKey.F10 && _layout is not null)
        {
            var (point, height) = _layout.Caret(_buffer.Caret);
            e.Handled = OpenEditorMenu(new(OriginX + point.X, OriginY + point.Y + height));
            return;
        }
        if (control)
        {
            if (_chapter is not null && IsKeyDown(VirtualKey.Menu) && e.Key == VirtualKey.M)
            {
                e.Handled = true;
                AddComment();
                return;
            }
            if (_chapter is not null && !shift && !IsKeyDown(VirtualKey.Menu) &&
                e.Key is (VirtualKey.B or VirtualKey.I or VirtualKey.U or VirtualKey.D))
            {
                e.Handled = true;
                DrainOrdinaryInput();
                ToggleStyle(e.Key switch
                {
                    VirtualKey.B => TextStyle.Bold, VirtualKey.I => TextStyle.Italic,
                    VirtualKey.U => TextStyle.Underline, _ => TextStyle.Dot
                });
                return;
            }
            if (e.Key is not (VirtualKey.A or VirtualKey.C or VirtualKey.X or VirtualKey.Z or VirtualKey.Y or VirtualKey.S)) return;
            DrainOrdinaryInput();
            if (e.Key == VirtualKey.A) _buffer.SelectAll();
            else if (e.Key is VirtualKey.C or VirtualKey.X)
            {
                if (_buffer.SelectionLength > 0)
                {
                    var package = new DataPackage();
                    package.SetText(_buffer.Text.Substring(_buffer.SelectionStart, _buffer.SelectionLength));
                    Clipboard.SetContent(package);
                    if (e.Key == VirtualKey.X) _buffer.ReplaceSelection(string.Empty);
                }
            }
            else if (e.Key is VirtualKey.Z or VirtualKey.Y) UndoOrRedo(e.Key == VirtualKey.Y || shift);
            else if (e.Key == VirtualKey.S && _chapter is not null) CheckpointRequested?.Invoke();
            else return;
            // 拦截输入代理自身的原生撤销。撤销只作用于本章节的已上屏正文。
            e.Handled = true;
            return;
        }
        // 只有由稿纸接管的编辑命令才提前提交普通输入。拼音字母、数字和空格留给原生输入框。
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or
            VirtualKey.End or VirtualKey.Back or VirtualKey.Delete or VirtualKey.Enter)) return;
        DrainOrdinaryInput();
        switch (e.Key)
        {
            case VirtualKey.Left: _buffer.Move(-1, shift); break;
            case VirtualKey.Right: _buffer.Move(1, shift); break;
            case VirtualKey.Home: _buffer.Select(0, shift); break;
            case VirtualKey.End: _buffer.Select(_buffer.Text.Length, shift); break;
            case VirtualKey.Back: _buffer.Delete(-1); break;
            case VirtualKey.Delete: _buffer.Delete(1); break;
            case VirtualKey.Up: MoveLine(-1, shift); break;
            case VirtualKey.Down: MoveLine(1, shift); break;
            case VirtualKey.Enter:
                if (_chapter is null || shift) _buffer.ReplaceSelection("\n");
                else _buffer.ReplaceSelection("", split: true);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void MoveLine(int direction, bool extend)
    {
        if (_layout is null) return;
        var (caret, height) = _layout.Caret(_buffer.Caret);
        _buffer.Select(HitPosition(new(OriginX + caret.X, OriginY + caret.Y + height * (0.5f + direction))), extend);
    }

    private void PublishDiagnostics() => DiagnosticsChanged?.Invoke(
        $"B · TextBox 代理  |  {_coreTextProbe}  |  已提交 {_buffer.Text.Length} UTF-16 单元  |  " +
        $"选区 {_buffer.SelectionStart}+{_buffer.SelectionLength}  |  组合 {_nativeInput.Starts} 次，上屏 {_nativeInput.Commits} 次  |  排版 {_layoutMilliseconds:F2} ms");

    [Conditional("DEBUG")]
    private void TraceInput(string stage) => Debug.WriteLine(
        $"[Everleaf IME] {stage} | focus={InputProxy.FocusState} | proxy={InputProxy.ActualWidth:F0}×{InputProxy.ActualHeight:F0} | start={_nativeInput.Starts} commit={_nativeInput.Commits}");
}
