using Microsoft.Graphics.Canvas.Text;

namespace Everleaf.Editor;

internal static class PaperTextFormat
{
    internal const string ManuscriptFont = "SimSun";
    internal static float LineHeight(float fontSize) => fontSize * 1.96f;

    internal static CanvasTextFormat Create(float fontSize) => new()
    {
        FontFamily = ManuscriptFont,
        FontSize = fontSize,
        WordWrapping = CanvasWordWrapping.Wrap,
        LineSpacing = LineHeight(fontSize),
        // Uniform 使用绝对 DIP。Win2D 默认基线只有 1 DIP，会把字形画到选区上方。
        LineSpacingBaseline = LineHeight(fontSize) * 0.8f,
        LineSpacingMode = CanvasLineSpacingMode.Uniform
    };
}
