using System.Text;
using SkiaSharp;
using UnoTerminal.FE.Input;
using XTerm;
using XTerm.Common;

namespace UnoTerminal.FE.Rendering;

public sealed class TerminalRenderer : IDisposable
{
    private readonly Dictionary<(bool Bold, bool Italic), SKTypeface> _typefaces = [];
    private readonly Dictionary<(bool Bold, bool Italic), SKFont> _fonts = [];
    private readonly Dictionary<SKColor, SKPaint> _fillPaints = [];
    private readonly Dictionary<SKColor, SKPaint> _rectPaints = [];
    private string? _fontFamilyName;
    private float _fontSize;
    private bool _disposed;

    public SKColor DefaultForeground { get; set; } = SKColors.White;

    public SKColor? DefaultBackground { get; set; } = SKColors.Black;

    public SKColor SelectionColor { get; set; } = new(74, 144, 226, 128);

    public CellMetrics Metrics { get; private set; } = new(9f, 18f, 14f, 2f, 1f, 9, 18);

    public static CellMetrics Measure(string fontFamilyName, float fontSize, double rasterizationScale)
    {
        var typeface = SKTypeface.FromFamilyName(fontFamilyName, SKFontStyle.Normal)
            ?? SKTypeface.Default;
        using var font = new SKFont(typeface, fontSize);
        var cellWidth = font.MeasureText("M");
        if (cellWidth <= 0)
        {
            cellWidth = fontSize * 0.6f;
        }

        var metrics = font.Metrics;
        var cellHeight = -metrics.Ascent + metrics.Descent + Math.Max(0, metrics.Leading);
        if (cellHeight <= 0)
        {
            cellHeight = fontSize * 1.2f;
        }

        var scale = Math.Max(1, rasterizationScale);
        return new CellMetrics(
            cellWidth,
            cellHeight,
            -metrics.Ascent,
            (float)(metrics.UnderlinePosition ?? 2f),
            Math.Max(1f, (float)(metrics.UnderlineThickness ?? 1f)),
            Math.Max(1, (int)Math.Round(cellWidth * scale)),
            Math.Max(1, (int)Math.Round(cellHeight * scale)));
    }

    public void SetFont(string fontFamilyName, float fontSize, double rasterizationScale)
    {
        ClearFontCache();
        _fontFamilyName = fontFamilyName;
        _fontSize = fontSize;
        Metrics = Measure(fontFamilyName, fontSize, rasterizationScale);
    }

    public void UpdateRasterizationScale(double rasterizationScale)
    {
        if (_fontFamilyName is null)
        {
            return;
        }

        Metrics = Measure(_fontFamilyName, _fontSize, rasterizationScale);
    }

    public void Draw(
        SKCanvas canvas,
        double areaWidth,
        double areaHeight,
        Terminal terminal,
        bool cursorBlinkOn,
        bool cursorFocused,
        TerminalSelection? selection)
    {
        if (_disposed || _fontFamilyName is null)
        {
            return;
        }

        var background = DefaultBackground ?? SKColors.Transparent;
        canvas.Clear(background);

        var buffer = terminal.Buffer;
        var hasSelection = false;
        var selectionRange = default(TerminalSelectionRange);
        if (selection is not null)
        {
            hasSelection = selection.TryGetRange(buffer, out selectionRange);
        }

        var cellWidth = Metrics.CellWidth;
        var cellHeight = Metrics.CellHeight;
        var visibleRows = Math.Min(terminal.Rows, buffer.Length - buffer.YDisp);
        if (visibleRows <= 0)
        {
            return;
        }

        var text = new StringBuilder(terminal.Cols);
        for (var row = 0; row < visibleRows; row++)
        {
            var line = buffer.Lines[buffer.YDisp + row];
            if (line is null)
            {
                continue;
            }

            DrawRow(
                canvas,
                line,
                row,
                buffer.YDisp + row,
                terminal,
                text,
                hasSelection ? selectionRange : null);
        }

        DrawCursor(canvas, terminal, cursorBlinkOn, cursorFocused);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearFontCache();
        foreach (var paint in _fillPaints.Values)
        {
            paint.Dispose();
        }

        _fillPaints.Clear();
        foreach (var paint in _rectPaints.Values)
        {
            paint.Dispose();
        }

        _rectPaints.Clear();
    }

    private void DrawRow(
        SKCanvas canvas,
        XTerm.Buffer.BufferLine line,
        int row,
        int bufferRow,
        Terminal terminal,
        StringBuilder text,
        TerminalSelectionRange? selection)
    {
        var cellWidth = Metrics.CellWidth;
        var cellHeight = Metrics.CellHeight;
        var y = row * cellHeight;
        var baseline = y + Metrics.BaselineOffset;
        var length = Math.Min(line.Length, terminal.Cols);

        var col = 0;
        while (col < length)
        {
            var cell = line[col];
            if (cell.Width == 0)
            {
                col++;
                continue;
            }

            var isBlockElement = TryGetBlockElement(cell.Content, out var blockElement);
            var attributes = cell.Attributes;
            var (foreground, bg) = ResolveColors(attributes, terminal);
            var bold = attributes.IsBold();
            var italic = attributes.IsItalic();
            var underline = attributes.IsUnderline();
            var strike = attributes.IsStrikethrough();
            var overline = attributes.IsOverline();
            var invisible = attributes.IsInvisible();
            var dim = attributes.IsDim();

            var startCol = col;
            var cols = 0;
            text.Clear();
            while (col < length)
            {
                var current = line[col];
                if (current.Width == 0)
                {
                    col++;
                    continue;
                }

                if (cols > 0 && (isBlockElement || TryGetBlockElement(current.Content, out _)))
                {
                    break;
                }

                var currentAttributes = current.Attributes;
                var (currentForeground, currentBackground) = ResolveColors(currentAttributes, terminal);
                if (currentForeground != foreground
                    || currentBackground != bg
                    || currentAttributes.IsBold() != bold
                    || currentAttributes.IsItalic() != italic
                    || currentAttributes.IsUnderline() != underline
                    || currentAttributes.IsStrikethrough() != strike
                    || currentAttributes.IsOverline() != overline
                    || currentAttributes.IsInvisible() != invisible
                    || currentAttributes.IsDim() != dim)
                {
                    break;
                }

                text.Append(current.Content);
                cols += Math.Max(1, current.Width);
                col += Math.Max(1, current.Width);
            }

            var runX = startCol * cellWidth;
            var runWidth = cols * cellWidth;
            if (bg != (DefaultBackground ?? SKColors.Transparent))
            {
                DrawRect(canvas, runX, y, runWidth, cellHeight, bg);
            }

            if (selection is { } selected && selected.GetColumns(bufferRow) is { } selectedColumns)
            {
                var selectedStart = Math.Max(startCol, selectedColumns.Start);
                var selectedEndColumn = selectedColumns.End;
                if (selectedEndColumn < length)
                {
                    selectedEndColumn += Math.Max(1, line[selectedEndColumn].Width) - 1;
                }

                var selectedEnd = Math.Min(startCol + cols - 1, selectedEndColumn);
                if (selectedStart <= selectedEnd)
                {
                    DrawRect(
                        canvas,
                        selectedStart * cellWidth,
                        y,
                        (selectedEnd - selectedStart + 1) * cellWidth,
                        cellHeight,
                        SelectionColor);
                }
            }

            var content = text.ToString();
            if (invisible || string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            var color = dim ? Dim(foreground) : foreground;
            if (isBlockElement)
            {
                DrawBlockElement(canvas, runX, y, runWidth, cellHeight, blockElement, color);
            }
            else
            {
                var font = GetFont(bold, italic);
                var paint = GetTextPaint(color);
                canvas.DrawText(content, runX, baseline, SKTextAlign.Left, font, paint);
            }

            if (underline)
            {
                DrawRect(canvas, runX, baseline + Metrics.UnderlinePosition, runWidth, Metrics.UnderlineThickness, foreground);
            }

            if (strike)
            {
                var strikeY = y + cellHeight * 0.55f;
                DrawRect(canvas, runX, strikeY, runWidth, Metrics.UnderlineThickness, foreground);
            }

            if (overline)
            {
                DrawRect(canvas, runX, y + Math.Max(0f, Metrics.BaselineOffset - cellHeight * 0.85f), runWidth, Metrics.UnderlineThickness, foreground);
            }
        }
    }

    private void DrawCursor(SKCanvas canvas, Terminal terminal, bool cursorBlinkOn, bool cursorFocused)
    {
        if (!terminal.CursorVisible)
        {
            return;
        }

        var buffer = terminal.Buffer;
        if (buffer.YDisp != buffer.YBase)
        {
            return;
        }

        var style = terminal.Options.CursorStyle;
        var blink = terminal.Options.CursorBlink;
        if (cursorFocused && blink && !cursorBlinkOn)
        {
            return;
        }

        var cellWidth = Metrics.CellWidth;
        var cellHeight = Metrics.CellHeight;
        var x = buffer.X * cellWidth;
        var y = buffer.Y * cellHeight;
        var cursorColor = cursorFocused ? DefaultForeground : DimAlpha(DefaultForeground);

        switch (style)
        {
            case CursorStyle.Underline:
                DrawRect(canvas, x, y + cellHeight - Math.Max(2f, Metrics.UnderlineThickness * 2), cellWidth, Math.Max(2f, Metrics.UnderlineThickness * 2), cursorColor);
                break;
            case CursorStyle.Bar:
                DrawRect(canvas, x, y, Math.Max(2f, cellWidth * 0.2f), cellHeight, cursorColor);
                break;
            default:
                if (!cursorFocused)
                {
                    var thickness = Math.Max(1f, Metrics.UnderlineThickness);
                    DrawRect(canvas, x, y, cellWidth, thickness, DefaultForeground);
                    DrawRect(canvas, x, y + cellHeight - thickness, cellWidth, thickness, DefaultForeground);
                    DrawRect(canvas, x, y, thickness, cellHeight, DefaultForeground);
                    DrawRect(canvas, x + cellWidth - thickness, y, thickness, cellHeight, DefaultForeground);
                    break;
                }

                DrawRect(canvas, x, y, cellWidth, cellHeight, cursorColor);
                var line = buffer.Lines[buffer.YDisp + buffer.Y];
                if (line is not null && buffer.X < line.Length)
                {
                    var cell = line[buffer.X];
                    if (cell.Width != 0 && !string.IsNullOrWhiteSpace(cell.Content))
                    {
                        var font = GetFont(cell.Attributes.IsBold(), cell.Attributes.IsItalic());
                        var paint = GetTextPaint(DefaultBackground ?? SKColors.Black);
                        canvas.DrawText(cell.Content, x, y + Metrics.BaselineOffset, SKTextAlign.Left, font, paint);
                    }
                }

                break;
        }
    }

    private (SKColor Foreground, SKColor Background) ResolveColors(XTerm.Buffer.AttributeData attributes, Terminal terminal)
    {
        var foreground = Resolve(attributes.GetFgColorKind(), attributes.GetFgColor(), DefaultForeground, attributes.IsBold(), terminal);
        var background = Resolve(attributes.GetBgColorKind(), attributes.GetBgColor(), DefaultBackground ?? SKColors.Transparent, false, terminal);
        if (attributes.IsInverse())
        {
            (foreground, background) = (background, foreground);
            if (attributes.GetFgColorKind() == ColorMode.Default && attributes.GetBgColorKind() == ColorMode.Default)
            {
                foreground = DefaultBackground ?? SKColors.Transparent;
                background = DefaultForeground;
            }
        }

        return (foreground, background);
    }

    private static SKColor Resolve(ColorMode kind, int value, SKColor fallback, bool bold, Terminal terminal)
    {
        return kind switch
        {
            ColorMode.Palette16 => XtermPalette.Get16(
                bold && value < 8 && terminal.Options.DrawBoldTextInBrightColors ? value + 8 : value),
            ColorMode.Palette256 => XtermPalette.Get256(value),
            ColorMode.RGB => new SKColor(
                (byte)((value >> 16) & 0xFF),
                (byte)((value >> 8) & 0xFF),
                (byte)(value & 0xFF)),
            _ => fallback,
        };
    }

    private static SKColor DimAlpha(SKColor color) => new(color.Red, color.Green, color.Blue, (byte)(color.Alpha / 2));

    private static SKColor Dim(SKColor color) => new(
        (byte)(color.Red / 2),
        (byte)(color.Green / 2),
        (byte)(color.Blue / 2),
        color.Alpha);

    private SKFont GetFont(bool bold, bool italic)
    {
        if (!_fonts.TryGetValue((bold, italic), out var font))
        {
            var style = new SKFontStyle(
                bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            var typeface = SKTypeface.FromFamilyName(_fontFamilyName, style)
                ?? SKTypeface.FromFamilyName(_fontFamilyName, SKFontStyle.Normal)
                ?? SKTypeface.Default;
            _typefaces[(bold, italic)] = typeface;
            font = new SKFont(typeface, _fontSize);
            _fonts[(bold, italic)] = font;
        }

        return font;
    }

    private SKPaint GetTextPaint(SKColor color)
    {
        if (!_fillPaints.TryGetValue(color, out var paint))
        {
            paint = new SKPaint
            {
                Color = color,
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
            };
            _fillPaints[color] = paint;
        }

        return paint;
    }

    private void DrawRect(SKCanvas canvas, float x, float y, float width, float height, SKColor color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        canvas.DrawRect(SKRect.Create(x, y, width, height), GetRectPaint(color));
    }

    private void DrawBlockElement(
        SKCanvas canvas,
        float x,
        float y,
        float width,
        float height,
        BlockElement element,
        SKColor color)
    {
        var halfWidth = width / 2;
        var halfHeight = height / 2;
        switch (element)
        {
            case BlockElement.UpperHalf:
                DrawRect(canvas, x, y, width, halfHeight, color);
                break;
            case BlockElement.LowerHalf:
                DrawRect(canvas, x, y + halfHeight, width, height - halfHeight, color);
                break;
            case BlockElement.Full:
                DrawRect(canvas, x, y, width, height, color);
                break;
            case BlockElement.LeftHalf:
                DrawRect(canvas, x, y, halfWidth, height, color);
                break;
            case BlockElement.RightHalf:
                DrawRect(canvas, x + halfWidth, y, width - halfWidth, height, color);
                break;
        }
    }

    private static bool TryGetBlockElement(string content, out BlockElement element)
    {
        switch (content)
        {
            case "\u2580":
                element = BlockElement.UpperHalf;
                return true;
            case "\u2584":
                element = BlockElement.LowerHalf;
                return true;
            case "\u2588":
                element = BlockElement.Full;
                return true;
            case "\u258c":
                element = BlockElement.LeftHalf;
                return true;
            case "\u2590":
                element = BlockElement.RightHalf;
                return true;
            default:
                element = default;
                return false;
        }
    }

    private SKPaint GetRectPaint(SKColor color)
    {
        if (!_rectPaints.TryGetValue(color, out var paint))
        {
            paint = new SKPaint
            {
                Color = color,
                IsAntialias = false,
                Style = SKPaintStyle.Fill,
            };
            _rectPaints[color] = paint;
        }

        return paint;
    }

    private void ClearFontCache()
    {
        foreach (var font in _fonts.Values)
        {
            font.Dispose();
        }

        foreach (var typeface in _typefaces.Values)
        {
            typeface.Dispose();
        }

        _fonts.Clear();
        _typefaces.Clear();
    }

    private enum BlockElement
    {
        UpperHalf,
        LowerHalf,
        Full,
        LeftHalf,
        RightHalf,
    }
}
