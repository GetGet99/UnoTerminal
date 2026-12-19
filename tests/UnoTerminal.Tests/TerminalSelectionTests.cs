using UnoTerminal.FE.Input;
using UnoTerminal.FE.Rendering;
using SkiaSharp;
using XTerm;
using XTerm.Buffer;
using XTerm.Options;

namespace UnoTerminal.Tests;

public class TerminalSelectionTests
{
    [Fact]
    public void GetText_CopiesSelectedCellsAcrossRows()
    {
        using var terminal = CreateTerminal();
        terminal.Write("hello\r\nworld");
        var buffer = terminal.Buffer;
        var selection = new TerminalSelection();

        selection.Begin(buffer.Lines[buffer.YDisp]!, 1);
        selection.Extend(buffer.Lines[buffer.YDisp + 1]!, 3);

        Assert.Equal("ello\nworl", selection.GetText(buffer));
    }

    [Fact]
    public void GetText_FollowsSelectedLinesWhenViewportScrolls()
    {
        using var terminal = CreateTerminal(rows: 2);
        terminal.Write("first\r\nsecond\r\nthird\r\n");
        var buffer = terminal.Buffer;
        var startLine = buffer.Lines[buffer.YBase - 1]!;
        var endLine = buffer.Lines[buffer.YBase]!;
        var selection = new TerminalSelection();
        selection.Begin(startLine, 0);
        selection.Extend(endLine, 5);

        buffer.ScrollDisp(-1, false);

        Assert.Equal("second\nthird", selection.GetText(buffer));
    }

    [Fact]
    public void Begin_NormalizesWideCharacterContinuation()
    {
        using var terminal = CreateTerminal();
        terminal.Write("A😀B");
        var line = terminal.Buffer.Lines[terminal.Buffer.YDisp]!;
        var selection = new TerminalSelection();

        selection.Begin(line, 2);
        selection.Extend(line, 3);

        Assert.Equal("😀B", selection.GetText(terminal.Buffer));
    }

    [Fact]
    public void Range_ExcludesRowsOutsideSelection()
    {
        var range = new TerminalSelectionRange(
            new TerminalSelectionPoint(3, 2),
            new TerminalSelectionPoint(5, 4));

        Assert.Null(range.GetColumns(2));
        Assert.Equal((2, int.MaxValue), range.GetColumns(3));
        Assert.Equal((0, int.MaxValue), range.GetColumns(4));
        Assert.Equal((0, 4), range.GetColumns(5));
        Assert.Null(range.GetColumns(6));
    }

    [Fact]
    public void DrawSelection_HighlightsOnlyRowsBetweenEndpoints()
    {
        using var terminal = CreateTerminal(rows: 4);
        terminal.Write("A\r\nB\r\nC\r\nD");
        var buffer = terminal.Buffer;
        var selection = new TerminalSelection();
        selection.Begin(buffer.Lines[buffer.YDisp + 1]!, 2);
        selection.Extend(buffer.Lines[buffer.YDisp + 2]!, 2);

        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);
        renderer.SelectionColor = SKColors.Red;
        var metrics = renderer.Metrics;
        var width = (int)Math.Ceiling(metrics.CellWidth * terminal.Cols);
        var height = (int)Math.Ceiling(metrics.CellHeight * terminal.Rows);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));

        renderer.Draw(surface.Canvas, width, height, terminal, cursorBlinkOn: true, cursorFocused: false, selection: selection);
        surface.Canvas.Flush();
        using var pixels = surface.PeekPixels();

        Assert.Equal(SKColors.Black, PixelAtCell(pixels, metrics, 0, 2));
        Assert.Equal(SKColors.Red, PixelAtCell(pixels, metrics, 1, 5));
        Assert.Equal(SKColors.Red, PixelAtCell(pixels, metrics, 2, 1));
        Assert.Equal(SKColors.Black, PixelAtCell(pixels, metrics, 3, 2));
    }

    private static SKColor PixelAtCell(SKPixmap pixels, CellMetrics metrics, int row, int column)
    {
        var x = (int)((column + 0.5f) * metrics.CellWidth);
        var y = (int)((row + 0.5f) * metrics.CellHeight);
        return pixels.GetPixelColor(x, y);
    }

    private static Terminal CreateTerminal(int rows = 4) => new(new TerminalOptions
    {
        Cols = 20,
        Rows = rows,
        Scrollback = 20,
        SixelEnabled = false,
        KittyGraphicsEnabled = false,
    });
}
