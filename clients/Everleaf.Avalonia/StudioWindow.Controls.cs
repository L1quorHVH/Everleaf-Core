using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Automation;
using System.Text.Json;
using Shape = Avalonia.Controls.Shapes.Path;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private readonly Bitmap coast = new(AssetLoader.Open(new Uri("avares://Everleaf.Avalonia/Assets/coast.png")));
    private readonly FontFamily serif = new("avares://Everleaf.Avalonia/Assets#Everleaf Serif");
    private readonly FontFamily ui = new("Microsoft YaHei UI, Noto Sans CJK SC, Noto Sans SC, PingFang SC, sans-serif");
    private static readonly FontFamily Roman = new("Georgia, DejaVu Serif, serif");
    private readonly Dictionary<string, string> paths = JsonSerializer.Deserialize<Dictionary<string, string>>(
        AssetLoader.Open(new Uri("avares://Everleaf.Avalonia/Assets/icons.json")))!;
    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
    private SolidColorBrush paper = null!, rail = null!, side = null!, ink = null!, muted = null!, rule = null!,
        accent = null!, active = null!, hover = null!, amber = null!;
    private void Palette()
    {
        bool night = prefs.Theme == "夜航", white = prefs.Theme == "清白";
        RequestedThemeVariant = night ? ThemeVariant.Dark : ThemeVariant.Light;
        paper = Brush(night ? "#192322" : white ? "#ffffff" : "#fffefa");
        rail = Brush(night ? "#15201f" : white ? "#f2f4f6" : "#f3f4ee");
        side = Brush(night ? "#1e2927" : white ? "#f8fafc" : "#f9faf6");
        ink = Brush(night ? "#e1e5db" : "#252f2c");
        muted = Brush(night ? "#aebdb4" : "#69746f");
        rule = Brush(night ? "#32403b" : "#e3e6de");
        accent = Brush(night ? "#97d3b7" : white ? "#116366" : "#216c57");
        active = Brush(night ? "#2a4940" : "#dceae1");
        hover = Brush(night ? "#2a3834" : "#e9ede6");
        amber = Brush(night ? "#665124" : "#f9e9ba");
        Resources["Hover"] = hover;
        surface.Background = Background = paper;
        Foreground = ink;
    }

    private static Grid Layout(string cols, string rows, params Control[] children)
    {
        var g = new Grid { ColumnDefinitions = new(cols), RowDefinitions = new(rows) };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetColumn(children[i], i % g.ColumnDefinitions.Count);
            Grid.SetRow(children[i], i / g.ColumnDefinitions.Count);
            g.Children.Add(children[i]);
        }
        return g;
    }
    private static Grid Row(string cols, params Control[] items) => Layout(cols, "Auto", items);
    private static Grid Rows(string rows, params Control[] items) => Layout("*", rows, items);
    private static StackPanel Stack(double gap, params Control[] items)
    {
        var p = new StackPanel { Spacing = gap };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }
    private static StackPanel Line(double gap, params Control[] items)
    {
        var p = Stack(gap, items);
        p.Orientation = Orientation.Horizontal;
        p.VerticalAlignment = VerticalAlignment.Center;
        return p;
    }
    private static Border Box(Control? child = null, IBrush? bg = null, Thickness pad = default, double radius = 0) =>
        new() { Child = child, Background = bg, Padding = pad, CornerRadius = new(radius) };
    private static Border Edge(Control child, IBrush color, Thickness border, IBrush? bg = null, Thickness pad = default) =>
        new() { Child = child, Background = bg, Padding = pad, BorderBrush = color, BorderThickness = border };
    private static ScrollViewer Scroll(Control child) => new()
    {
        Content = child,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private TextBlock T(string text, double size = 14, IBrush? color = null, bool bold = false, FontFamily? font = null) =>
        new()
        {
            Text = text,
            FontFamily = font ?? ui,
            FontSize = size,
            Foreground = color ?? ink,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    private TextBlock Wrap(string text, double size = 14, IBrush? color = null, double height = 27)
    {
        var t = T(text, size, color);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.LineHeight = height;
        return t;
    }
    private Control Glyph(string name, IBrush? color = null, double size = 18)
    {
        var p = new Shape
        {
            Data = Geometry.Parse(paths[name]),
            Stroke = color ?? muted,
            StrokeThickness = name == "more" ? 3.6 : 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { p } }
        };
    }
    private Button B(Control child, Action click, string? label = null, bool stretch = false)
    {
        var b = new Button
        {
            Content = child,
            Classes = { "flat" },
            FontFamily = ui,
            Foreground = ink,
            HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            HorizontalContentAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (label != null) { ToolTip.SetTip(b, label); AutomationProperties.SetName(b, label); }
        b.Click += (_, _) => click();
        return b;
    }
    private Button I(string key, string label, Action click, bool selected = false)
    {
        var b = B(Glyph(key, selected ? accent : muted), click, label);
        b.Width = 33; b.Padding = new(0);
        if (selected) b.Background = active;
        return b;
    }
    private Button Primary(string text, Action click)
    {
        var b = B(T(text, 14, paper, true), click);
        b.Classes.Remove("flat"); b.Classes.Add("primary");
        b.Background = accent; b.Foreground = paper; b.Padding = new(18, 8); b.CornerRadius = new(7);
        return b;
    }
    private Control Logo()
    {
        var path = new Shape { Data = Geometry.Parse("M3 24C-1 9 14 4 30 2 30 19 20 31 7 26L23 9 3 24Z"), Fill = accent };
        return Line(9, new Viewbox { Width = 27, Height = 27, Child = path }, T("Everleaf", 25, accent, true, Roman));
    }
    private Border Separator() => new() { Width = 1, Height = 16, Background = rule, VerticalAlignment = VerticalAlignment.Center };
    private static LinearGradientBrush Fade(bool horizontal = false) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(horizontal ? 1 : 0, horizontal ? 0 : 1, RelativeUnit.Relative),
        GradientStops = new GradientStops { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, .45) }
    };
}
