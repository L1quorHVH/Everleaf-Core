param([string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/brand'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$source = Join-Path $PSScriptRoot '../Everleaf.WinUI/Assets/Brand/everleaf-icon.svg'
[xml]$svg = Get-Content -LiteralPath $source -Raw -Encoding utf8
$leaf = [System.Drawing.Drawing2D.GraphicsPath]::new()
$tokens = [regex]::Matches($svg.svg.path.d, '[MCLZ]|-?\d+(?:\.\d+)?') | ForEach-Object Value
$i = 0; $px = 0; $py = 0
while ($i -lt $tokens.Count) {
    $command = $tokens[$i++]
    switch ($command) {
        M { $px = [single]$tokens[$i++]; $py = [single]$tokens[$i++]; $leaf.StartFigure() }
        C {
            $x1 = [single]$tokens[$i++]; $y1 = [single]$tokens[$i++]
            $x2 = [single]$tokens[$i++]; $y2 = [single]$tokens[$i++]
            $x3 = [single]$tokens[$i++]; $y3 = [single]$tokens[$i++]
            $leaf.AddBezier($px, $py, $x1, $y1, $x2, $y2, $x3, $y3)
            $px = $x3; $py = $y3
        }
        L {
            $nx = [single]$tokens[$i++]; $ny = [single]$tokens[$i++]
            $leaf.AddLine($px, $py, $nx, $ny); $px = $nx; $py = $ny
        }
        Z { $leaf.CloseFigure() }
        default { throw "Unsupported SVG command: $command" }
    }
}
$badge = [System.Drawing.Drawing2D.GraphicsPath]::new()
$badge.AddArc(0, 0, 32, 32, 180, 90)
$badge.AddArc(32, 0, 32, 32, 270, 90)
$badge.AddArc(32, 32, 32, 32, 0, 90)
$badge.AddArc(0, 32, 32, 32, 90, 90)
$badge.CloseFigure()
function Brush([string]$hex) { [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml($hex)) }
$green = Brush $svg.svg.rect.fill
$paper = Brush $svg.svg.path.fill
function Draw-Logo($graphics, [single]$x, [single]$y, [single]$size) {
    $state = $graphics.Save()
    $graphics.TranslateTransform($x, $y)
    $graphics.ScaleTransform($size / 64, $size / 64)
    $graphics.FillPath($green, $badge)
    $graphics.FillPath($paper, $leaf)
    $graphics.Restore($state)
}
function New-Canvas([int]$width, [int]$height) {
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.TextRenderingHint = 'AntiAliasGridFit'
    return $bitmap, $graphics
}
foreach ($size in @(32, 64, 128, 256, 512)) {
    $bitmap, $graphics = New-Canvas $size $size
    $graphics.Clear([System.Drawing.Color]::Transparent)
    Draw-Logo $graphics 0 0 $size
    $bitmap.Save((Join-Path $OutputDirectory "everleaf-icon-$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose(); $bitmap.Dispose()
}
# Windows ICO directory entries wrap the exact PNG exports, retaining alpha.
$iconPath = Join-Path $PSScriptRoot '../Everleaf.WinUI/Assets/Brand/everleaf.ico'
$iconStream = [System.IO.File]::Create($iconPath)
$writer = [System.IO.BinaryWriter]::new($iconStream)
try {
    $sizes = @(32, 64, 128, 256)
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    $images = foreach ($size in $sizes) {
        $bytes = [System.IO.File]::ReadAllBytes((Join-Path $OutputDirectory "everleaf-icon-$size.png"))
        $dimension = if ($size -eq 256) { 0 } else { $size }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$bytes.Length); $writer.Write([uint32]$offset)
        $offset += $bytes.Length
        ,$bytes
    }
    foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
}
finally { $writer.Dispose() }
$bitmap, $graphics = New-Canvas 1000 560
$graphics.Clear([System.Drawing.ColorTranslator]::FromHtml('#FAF7F0'))
$ink = Brush '#253E34'; $quiet = Brush '#7D8478'; $night = Brush '#211C16'; $light = Brush '#E7E0D4'
$titleFont = [System.Drawing.Font]::new('Microsoft YaHei', 52, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$englishFont = [System.Drawing.Font]::new('Georgia', 25, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$captionFont = [System.Drawing.Font]::new('Microsoft YaHei', 16, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$smallFont = [System.Drawing.Font]::new('Microsoft YaHei', 13, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
Draw-Logo $graphics 288 100 144
$graphics.DrawString('青笺', $titleFont, $ink, 466, 102)
$graphics.DrawString('Everleaf', $englishFont, $quiet, 470, 181)
$graphics.DrawString('让文字，生生不息。', $captionFont, $quiet, 407, 285)
$graphics.FillRectangle($light, 60, 382, 430, 82)
$graphics.FillRectangle($night, 510, 382, 430, 82)
Draw-Logo $graphics 80 411 24
Draw-Logo $graphics 530 411 24
$graphics.DrawString('青笺', $smallFont, $ink, 112, 414)
$graphics.DrawString('青笺', $smallFont, $paper, 562, 414)
$graphics.DrawString('书架', $smallFont, $quiet, 424, 414)
$graphics.DrawString('书架', $smallFont, $quiet, 874, 414)
$graphics.DrawString('浅色界面', $smallFont, $quiet, 60, 481)
$graphics.DrawString('深色界面', $smallFont, $quiet, 510, 481)
$bitmap.Save((Join-Path $OutputDirectory 'everleaf-brand-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose(); $bitmap.Dispose()
foreach ($resource in @($leaf, $badge, $green, $paper, $ink, $quiet, $night, $light, $titleFont, $englishFont, $captionFont, $smallFont)) { $resource.Dispose() }
Write-Output "Brand exports: $([System.IO.Path]::GetFullPath($OutputDirectory))"
