using Everleaf.Core.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Everleaf.Editor;

public sealed partial class EditorHost
{
    public sealed class DraftComment(string id, string text, int position, bool canRemove)
    {
        public string Id { get; } = id;
        public string Text { get; } = text;
        public int Position { get; } = position;
        public bool CanRemove { get; } = canRemove;
    }
    private bool _commentDialog;

    public DraftComment[] Comments
    {
        get
        {
            if (_chapter is null) return [];
            var result = new List<DraftComment>();
            var offset = 0;
            foreach (var paragraph in _chapter.Content.Paragraphs)
            {
                foreach (var mark in paragraph.Marks)
                    if (mark.Mark is CommentMark comment)
                        result.Add(new(comment.Id, comment.Text, offset + mark.Start, _writable));
                offset += paragraph.Text.Length + 1;
            }
            return result.ToArray();
        }
    }

    public void JumpToComment(string id)
    {
        if (IsComposing || Comments.FirstOrDefault(comment => comment.Id == id) is not { } comment) return;
        _buffer.Select(comment.Position);
        FocusInput();
    }

    public bool SelectSearchHit(string id, string source, int offset, int length)
    {
        if (IsComposing || _chapter is null) return false;
        var position = 0;
        foreach (var paragraph in _chapter.Content.Paragraphs)
        {
            if (paragraph.Id == id)
            {
                if (paragraph.Text != source || offset < 0 || length < 0 || offset > source.Length - length) return false;
                var end = offset + length;
                // 以可见字素为选区边界，避免只高亮组合字符的半个字形。
                var next = System.Globalization.StringInfo.ParseCombiningCharacters(source)
                    .Where(item => item >= end).DefaultIfEmpty(source.Length).First();
                _buffer.Select(position + offset);
                _buffer.Select(position + next, extend: true);
                FocusInput();
                return true;
            }
            position += paragraph.Text.Length + 1;
        }
        return false;
    }

    public void DeleteComment(string id)
    {
        if (IsComposing) return;
        RunEdit(chapter => chapter.RemoveComment(_buffer.Anchor, _buffer.Caret, id));
    }

    private void UpdateFormatBar()
    {
        if (!_writable || _chapter is null || _layout is null || IsComposing || _dragging || _commentDialog || _buffer.SelectionLength == 0)
        {
            FormatBar.Visibility = Visibility.Collapsed;
            return;
        }
        var start = _buffer.SelectionStart;
        var end = start + _buffer.SelectionLength;
        var offset = 0;
        var styles = new HashSet<TextStyle>();
        var ruby = false;
        var characters = 0;
        var styledCharacters = 0;
        foreach (var paragraph in _chapter.Content.Paragraphs)
        {
            if (offset >= end) break;
            var from = Math.Max(0, start - offset);
            var to = Math.Min(paragraph.Text.Length, end - offset);
            if (from < to)
            {
                characters += CountText(paragraph.Text.AsSpan(from, to - from));
                foreach (var range in paragraph.Marks.Where(mark => mark.Start < to && mark.End > from))
                    if (range.Mark is StyleMark style)
                    {
                        styles.Add(style.Style);
                        var left = Math.Max(from, range.Start);
                        styledCharacters += CountText(paragraph.Text.AsSpan(left, Math.Min(to, range.End) - left));
                    }
                    else if (range.Mark is RubyMark) ruby = true;
            }
            offset += paragraph.Text.Length + 1;
        }
        var activeStyle = !ruby && characters > 0 && characters == styledCharacters && styles.Count == 1 ? styles.Single() : TextStyle.Plain;
        void Present(Button button, TextStyle style)
        {
            button.IsEnabled = !ruby && characters > 0 && (styles.Count == 0 || styles.Count == 1 && styles.Contains(style));
            button.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[style == activeStyle ? "ActiveIconButton" : "IconButton"];
        }
        Present(BoldButton, TextStyle.Bold);
        Present(ItalicButton, TextStyle.Italic);
        Present(UnderlineButton, TextStyle.Underline);
        Present(DotButton, TextStyle.Dot);
        FormatHint.Text = ruby ? "选区包含注音，注音基字暂时只读" : styles.Count > 0 ? "换用其他格式前，请先取消原格式" : "";
        FormatHint.Visibility = FormatHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var (point, height) = _layout.Caret(start);
        if (OriginY + point.Y < 0 || OriginY + point.Y > Surface.ActualHeight)
            (point, height) = _layout.Caret(_buffer.Caret);
        var compact = Surface.ActualWidth < 260;
        FormatActions.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
        FormatDivider.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        // 浮条按当前实际宽高贴住选区，尺寸切换后仍限制在稿纸视口内。
        FormatBar.MaxWidth = Math.Max(1, Math.Min(284, Surface.ActualWidth - 8));
        FormatBar.Visibility = Visibility.Visible;
        FormatBar.Measure(new Size(FormatBar.MaxWidth, double.PositiveInfinity));
        var barHeight = FormatBar.DesiredSize.Height;
        var top = OriginY + point.Y - barHeight - 4;
        if (top < 0) top = OriginY + point.Y + height + 4;
        Canvas.SetLeft(FormatBar, Math.Clamp(OriginX + point.X, 0, Math.Max(0, Surface.ActualWidth - FormatBar.DesiredSize.Width)));
        Canvas.SetTop(FormatBar, Math.Clamp(top, 0, Math.Max(0, Surface.ActualHeight - barHeight)));
    }

    private static int CountText(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var character in text)
            if (character != '\n') count++;
        return count;
    }

    private void FormatBar_SizeChanged(object sender, SizeChangedEventArgs e) => Surface.Invalidate();

    private void ToggleStyle(TextStyle style)
    {
        if (IsComposing) return;
        RunEdit(chapter => chapter.ToggleStyle(_buffer.Anchor, _buffer.Caret, style));
        FocusInput();
    }
    private void Bold_Click(object sender, RoutedEventArgs e) => ToggleStyle(TextStyle.Bold);
    private void Italic_Click(object sender, RoutedEventArgs e) => ToggleStyle(TextStyle.Italic);
    private void Underline_Click(object sender, RoutedEventArgs e) => ToggleStyle(TextStyle.Underline);
    private void Dot_Click(object sender, RoutedEventArgs e) => ToggleStyle(TextStyle.Dot);
    private void Comment_Click(object sender, RoutedEventArgs e) => AddComment();
    private void Paragraph_Click(object sender, RoutedEventArgs e) => MakeBlockMenu().ShowAt((FrameworkElement)sender);

    private void Surface_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var point = e.GetPosition(Surface);
        e.Handled = OpenEditorMenu(point, HitPosition(point));
    }

    private bool OpenEditorMenu(Point point, int? position = null)
    {
        if (!_writable || _chapter is null || IsComposing) return false;
        DrainOrdinaryInput();
        if (position is { } at && (_buffer.SelectionLength == 0 || at < _buffer.SelectionStart ||
            at > _buffer.SelectionStart + _buffer.SelectionLength)) _buffer.Select(at);
        var menu = new MenuFlyout();
        if (_buffer.SelectionLength > 0)
        {
            menu.Items.Add(MenuItem("加粗", () => ToggleStyle(TextStyle.Bold)));
            menu.Items.Add(MenuItem("斜体", () => ToggleStyle(TextStyle.Italic)));
            menu.Items.Add(MenuItem("下划线", () => ToggleStyle(TextStyle.Underline)));
            menu.Items.Add(MenuItem("着重号", () => ToggleStyle(TextStyle.Dot)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(MenuItem("添加批注", AddComment, _chapter.BlockAt(_buffer.Caret) is { Kind: not BlockKind.SceneBreak }));
        menu.Items.Add(MakeBlockSubmenu());
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("当前段移入回收站", RemoveCurrentBlock, _chapter.BlockAt(_buffer.Caret) is not null));
        menu.ShowAt(Surface, new FlyoutShowOptions { Position = new Point(point.X, point.Y) });
        return true;
    }

    private void RemoveCurrentBlock()
    {
        if (IsComposing) return;
        RunEdit(chapter => chapter.RemoveBlockAt(_buffer.Anchor, _buffer.Caret));
        CheckpointRequested?.Invoke();
        FocusInput();
    }

    private MenuFlyout MakeBlockMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MakeBlockSubmenu());
        return menu;
    }

    private MenuFlyoutSubItem MakeBlockSubmenu()
    {
        var menu = new MenuFlyoutSubItem { Text = "段落" };
        var paragraph = _chapter?.BlockAt(_buffer.Caret);
        var kind = paragraph?.Kind ?? BlockKind.Paragraph;
        var blockTypes = new MenuFlyoutSubItem { Text = "块类型" };
        foreach (var (label, type) in new[]
        {
            ("正文", BlockKind.Paragraph), ("信件／引文", BlockKind.Letter), ("诗歌／题记", BlockKind.Poem),
            ("小标题", BlockKind.Title), ("作者备注", BlockKind.Note), ("场景分隔（空段）", BlockKind.SceneBreak)
        })
        {
            var available = type != BlockKind.SceneBreak || paragraph is null || (paragraph.Text.Length == 0 && paragraph.Marks.IsEmpty);
            blockTypes.Items.Add(MenuItem(type == kind ? "✓ " + label : label, () => ApplyKind(type), available));
        }
        menu.Items.Add(blockTypes);
        var attributes = BlockAttributes.FromJson(paragraph?.AttributesJson);
        var align = new MenuFlyoutSubItem { Text = "对齐" };
        align.Items.Add(MenuItem("靠左", () => ApplyAttributes(attributes with { Align = "left" })));
        align.Items.Add(MenuItem("居中", () => ApplyAttributes(attributes with { Align = "center" })));
        align.Items.Add(MenuItem("靠右", () => ApplyAttributes(attributes with { Align = "right" })));
        menu.Items.Add(align);
        var indent = new MenuFlyoutSubItem { Text = "首行缩进" };
        indent.Items.Add(MenuItem("顶格", () => ApplyAttributes(attributes with { IndentChars = 0 })));
        indent.Items.Add(MenuItem("缩进两字", () => ApplyAttributes(attributes with { IndentChars = 2 })));
        menu.Items.Add(indent);
        var spacing = new MenuFlyoutSubItem { Text = "段落间距" };
        spacing.Items.Add(MenuItem("无", () => ApplyAttributes(attributes with { SpaceBefore = 0, SpaceAfter = 0 })));
        spacing.Items.Add(MenuItem("半行", () => ApplyAttributes(attributes with { SpaceBefore = 50, SpaceAfter = 50 })));
        spacing.Items.Add(MenuItem("一行", () => ApplyAttributes(attributes with { SpaceBefore = 100, SpaceAfter = 100 })));
        menu.Items.Add(spacing);
        menu.Items.Add(MenuItem(attributes.PageBreakBefore == true ? "取消段前分页" : "段前分页",
            () => ApplyAttributes(attributes with { PageBreakBefore = attributes.PageBreakBefore != true })));
        return menu;
    }

    private static MenuFlyoutItem MenuItem(string title, Action action, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = title, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    private void ApplyKind(BlockKind kind)
    {
        if (IsComposing) return;
        RunEdit(chapter => chapter.SetBlockKind(_buffer.Anchor, _buffer.Caret, kind));
        FocusInput();
    }

    private void ApplyAttributes(BlockAttributes attributes)
    {
        if (IsComposing) return;
        RunEdit(chapter => chapter.SetBlockAttributes(_buffer.Anchor, _buffer.Caret, attributes));
        FocusInput();
    }

    private async void AddComment()
    {
        if (_commentDialog || IsComposing || !_writable || _chapter?.BlockAt(_buffer.Caret) is not { Kind: not BlockKind.SceneBreak }) return;
        _commentDialog = true;
        FormatBar.Visibility = Visibility.Collapsed;
        var anchor = _buffer.Anchor;
        var caret = _buffer.Caret;
        var input = new TextBox { Header = "批注内容", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "添加批注", Content = input,
            PrimaryButtonText = "添加", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                RunEdit(chapter => chapter.AddComment(anchor, caret, input.Text.Trim()));
        }
        finally
        {
            _commentDialog = false;
            FocusInput();
            Surface.Invalidate();
        }
    }
}
