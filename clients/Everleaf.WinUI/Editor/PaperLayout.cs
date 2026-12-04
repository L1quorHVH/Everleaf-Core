using System.Globalization;
using System.Numerics;
using Everleaf.Core.Domain;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace Everleaf.Editor;

/// <summary>Win2D 排版使用显示坐标，编辑器使用章内 UTF-16 坐标。装饰和首行缩进只参与显示。</summary>
internal sealed class PaperLayout : IDisposable
{
    private readonly Dictionary<ChapterParagraph, PaperBlock> _cache = new(ReferenceEqualityComparer.Instance);
    private readonly List<PlacedBlock> _placed = [];
    private float _width;
    private float _fontSize;
    private bool _lab;
    public float Height { get; private set; }

    private sealed record PlacedBlock(PaperBlock Block, int Start, float Y)
    {
        public int End => Start + Block.Paragraph.Text.Length;
    }

    public void Rebuild(ICanvasResourceCreator creator, IEnumerable<ChapterParagraph> content, float width, float fontSize, bool lab)
    {
        if (_width != width || _fontSize != fontSize || _lab != lab) Dispose();
        _width = width;
        _fontSize = fontSize;
        _lab = lab;
        _placed.Clear();
        var active = new HashSet<ChapterParagraph>(ReferenceEqualityComparer.Instance);
        var start = 0;
        var y = 0f;
        foreach (var paragraph in content)
        {
            active.Add(paragraph);
            if (!_cache.TryGetValue(paragraph, out var block))
                _cache.Add(paragraph, block = new PaperBlock(creator, paragraph, width, fontSize, lab));
            y += block.Before;
            _placed.Add(new(block, start, y));
            start += paragraph.Text.Length + 1;
            y += block.Height + block.After;
        }
        foreach (var old in _cache.Keys.Where(key => !active.Contains(key)).ToArray())
        {
            _cache[old].Dispose();
            _cache.Remove(old);
        }
        Height = y;
    }

    public (Vector2 Point, float Height) Caret(int offset)
    {
        var placed = _placed[FindIndex(block => offset <= block.End)];
        var (point, height) = placed.Block.Caret(offset - placed.Start);
        return (point + new Vector2(placed.Block.Inset, placed.Y), height);
    }

    public int Hit(float x, float y)
    {
        if (y < 0) return 0;
        if (y >= Height) return _placed[^1].End;
        var placed = _placed[FindIndex(block => y < block.Y + block.Block.Height + block.Block.After)];
        return placed.Start + placed.Block.Hit(x - placed.Block.Inset, Math.Max(0, y - placed.Y));
    }

    private int FindIndex(Func<PlacedBlock, bool> atOrBefore)
    {
        var left = 0;
        var right = _placed.Count - 1;
        while (left < right)
        {
            var mid = (left + right) / 2;
            if (atOrBefore(_placed[mid])) right = mid;
            else left = mid + 1;
        }
        return left;
    }

    public void Draw(CanvasDrawingSession drawing, float x, float y, float height, Color ink, Color quiet,
        Color accent, Color selection, int selectionStart, int selectionLength, int compositionStart, int compositionLength)
    {
        for (var index = FindIndex(block => y + block.Y + block.Block.Height > 0); index < _placed.Count; index++)
        {
            var placed = _placed[index];
            var top = y + placed.Y;
            if (top > height) break;
            var block = placed.Block;
            var left = x + block.Inset;
            var range = Clip(selectionStart, selectionLength, placed);
            if (range.Length > 0)
                foreach (var region in block.Regions(range.Start, range.Length))
                    drawing.FillRectangle(left + (float)region.X, top + (float)region.Y, (float)region.Width, (float)region.Height, selection);
            if (index < _placed.Count - 1 && selectionLength > 0 && selectionStart <= placed.End && selectionStart + selectionLength > placed.End)
            {
                var (end, lineHeight) = block.Caret(block.Paragraph.Text.Length);
                drawing.FillRectangle(left + end.X, top + end.Y, 7, lineHeight, selection);
            }
            block.Draw(drawing, left, top, ink, quiet, accent);
            var pending = Clip(compositionStart, compositionLength, placed);
            if (pending.Length > 0)
                foreach (var region in block.Regions(pending.Start, pending.Length))
                {
                    var baseline = top + (float)region.Bottom - 3;
                    drawing.DrawLine(left + (float)region.Left, baseline, left + (float)region.Right, baseline, accent, 1.2f);
                }
        }
    }

    private static (int Start, int Length) Clip(int start, int length, PlacedBlock block)
    {
        var from = Math.Max(start, block.Start);
        return (from - block.Start, Math.Max(0, Math.Min(start + length, block.End) - from));
    }

    public void Dispose()
    {
        foreach (var block in _cache.Values) block.Dispose();
        _cache.Clear();
        _placed.Clear();
    }
}

internal sealed class PaperBlock : IDisposable
{
    private readonly CanvasTextLayout _layout;
    private readonly int _prefix;
    private readonly List<Vector2> _dots = [];
    private readonly List<float> _comments = [];
    private readonly List<(CanvasTextLayout Layout, Vector2 Position)> _ruby = [];
    private readonly float _lineHeight;
    private readonly float _width;
    private readonly bool _pageBreak;
    public ChapterParagraph Paragraph { get; }
    public float Before { get; }
    public float After { get; }
    public float Inset { get; }
    public float Height { get; }

    internal PaperBlock(ICanvasResourceCreator creator, ChapterParagraph paragraph, float width, float size, bool lab)
    {
        Paragraph = paragraph;
        var attrs = BlockAttributes.FromJson(paragraph.AttributesJson);
        var scene = paragraph.Kind == BlockKind.SceneBreak;
        var title = paragraph.Kind == BlockKind.Title;
        var note = paragraph.Kind == BlockKind.Note;
        var letter = paragraph.Kind == BlockKind.Letter;
        var fontSize = title ? size * 1.15f : note ? size * 0.87f : size;
        Inset = letter ? size * 2 : note ? 14 : 0;
        _width = Math.Max(24, width - Inset * (letter ? 2 : 1));
        var indent = lab || scene ? 0 : attrs.IndentChars ?? (paragraph.Kind == BlockKind.Paragraph ? 2 : 0);
        // 缩进用显示前缀。绘制、命中、光标和选区都通过同一个前缀换算。
        _prefix = Math.Clamp(indent, 0, Math.Max(0, (int)(_width / fontSize) - 2));
        var view = scene ? "＊　＊　＊" : new string('　', _prefix) + paragraph.Text;
        if (!scene && (paragraph.Text.Length == 0 || paragraph.Text.EndsWith('\n'))) view += "\u200b";
        using var format = PaperTextFormat.Create(fontSize);
        if (letter) format.FontFamily = "KaiTi";
        if (title) format.FontWeight = new FontWeight { Weight = 600 };
        format.HorizontalAlignment = scene || attrs.Align == "center" ? CanvasHorizontalAlignment.Center :
            attrs.Align == "right" ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left;
        if (paragraph.Marks.Any(range => range.Mark is RubyMark))
        {
            format.LineSpacing += fontSize * 0.58f;
            format.LineSpacingBaseline += fontSize * 0.58f;
        }
        _lineHeight = format.LineSpacing;
        _pageBreak = attrs.PageBreakBefore == true;
        Before = _lineHeight * Math.Clamp(attrs.SpaceBefore ?? 0, 0, 100) / 100 + (_pageBreak ? 18 : 0);
        After = _lineHeight * Math.Clamp(attrs.SpaceAfter ?? 0, 0, 100) / 100;
        _layout = new CanvasTextLayout(creator, view, format, _width, 0);

        foreach (var range in paragraph.Marks)
        {
            var start = _prefix + range.Start;
            var length = range.End - range.Start;
            if (range.Mark is StyleMark style)
            {
                switch (style.Style)
                {
                    case TextStyle.Bold: _layout.SetFontWeight(start, length, new FontWeight { Weight = 700 }); break;
                    case TextStyle.Italic: _layout.SetFontStyle(start, length, FontStyle.Italic); break;
                    case TextStyle.Underline: _layout.SetUnderline(start, length, true); break;
                }
            }
            else if (range.Mark is RubyMark { Italic: true }) _layout.SetFontStyle(start, length, FontStyle.Italic);
        }
        // 格式会改变字宽与换行。完成所有格式后再计算装饰坐标。
        foreach (var range in paragraph.Marks)
        {
            if (range.Mark is CommentMark) _comments.Add(Caret(range.Start).Point.Y + _lineHeight / 2);
            else if (range.Mark is RubyMark ruby)
            {
                var first = Regions(range.Start, range.End - range.Start).FirstOrDefault();
                using var reading = PaperTextFormat.Create(fontSize * 0.52f);
                var label = new CanvasTextLayout(creator, ruby.Rt, reading, 0, 0);
                var center = (float)(first.Left + first.Width / 2 - label.LayoutBounds.Width / 2);
                _ruby.Add((label, new(Math.Clamp(center, 0, Math.Max(0, _width - (float)label.LayoutBounds.Width)), (float)first.Y + 1)));
            }
            else if (range.Mark is StyleMark { Style: TextStyle.Dot })
            {
                var text = paragraph.Text[range.Start..range.End];
                var elements = StringInfo.ParseCombiningCharacters(text);
                for (var i = 0; i < elements.Length; i++)
                {
                    var start = elements[i];
                    if (char.IsWhiteSpace(text[start])) continue;
                    var end = i + 1 < elements.Length ? elements[i + 1] : text.Length;
                    foreach (var rect in Regions(range.Start + start, end - start))
                        _dots.Add(new((float)(rect.Left + rect.Width / 2), (float)rect.Bottom - 2.5f));
                }
            }
        }
        Height = Math.Max(_lineHeight, (float)_layout.LayoutBounds.Height);
    }

    internal (Vector2 Point, float Height) Caret(int offset)
    {
        if (Paragraph.Kind == BlockKind.SceneBreak)
            return (new Vector2((float)_layout.LayoutBounds.Left - 4, 0), _lineHeight);
        var pos = _layout.GetCaretPosition(_prefix + Math.Clamp(offset, 0, Paragraph.Text.Length), false, out var region);
        return (pos, Math.Max(12, (float)region.LayoutBounds.Height));
    }

    internal int Hit(float x, float y)
    {
        if (Paragraph.Kind == BlockKind.SceneBreak) return 0;
        _layout.HitTest(x, y, out var region, out var trailing);
        return Math.Clamp(region.CharacterIndex + (trailing ? region.CharacterCount : 0) - _prefix, 0, Paragraph.Text.Length);
    }

    internal IEnumerable<Rect> Regions(int start, int length) =>
        _layout.GetCharacterRegions(_prefix + start, length).Select(region => region.LayoutBounds);

    internal void Draw(CanvasDrawingSession drawing, float x, float y, Color ink, Color quiet, Color accent)
    {
        var note = Paragraph.Kind == BlockKind.Note;
        if (note) drawing.DrawLine(x - 10, y + 4, x - 10, y + Height - 4, quiet, 1);
        if (_pageBreak) drawing.DrawLine(x, y - 8, x + _width, y - 8, quiet, 0.7f);
        var color = note || Paragraph.Kind == BlockKind.SceneBreak ? quiet : ink;
        drawing.DrawTextLayout(_layout, x, y, color);
        foreach (var point in _dots) drawing.FillCircle(x + point.X, y + point.Y, 1.6f, color);
        foreach (var top in _comments) drawing.FillCircle(x + _width + 7, y + top, 2.5f, accent);
        foreach (var (layout, position) in _ruby) drawing.DrawTextLayout(layout, x + position.X, y + position.Y, quiet);
    }

    public void Dispose()
    {
        foreach (var (label, _) in _ruby) label.Dispose();
        _layout.Dispose();
    }
}
