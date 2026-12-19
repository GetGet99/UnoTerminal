using SkiaSharp;
using UnoTerminal.FE.Rendering;
using XTerm;
using XTerm.Options;

namespace UnoTerminal.Tests;

public class TerminalRendererTests
{
    [Fact]
    public void Draw_RendersUpperHalfBlockAsCellAlignedFill()
    {
        using var terminal = new Terminal(new TerminalOptions
        {
            Cols = 2,
            Rows = 1,
            Scrollback = 0,
            SixelEnabled = false,
            KittyGraphicsEnabled = false,
        });
        terminal.Write("\x1b[38;2;255;0;0m▀");

        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);
        var metrics = renderer.Metrics;
        var width = (int)Math.Ceiling(metrics.CellWidth * terminal.Cols);
        var height = (int)Math.Ceiling(metrics.CellHeight);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));

        renderer.Draw(surface.Canvas, width, height, terminal, cursorBlinkOn: true, cursorFocused: false, selection: null);
        surface.Canvas.Flush();
        using var pixels = surface.PeekPixels();
        var rightX = (int)MathF.Ceiling(metrics.CellWidth) - 1;
        var upperY = (int)(metrics.CellHeight * 0.25f);
        var lowerY = (int)(metrics.CellHeight * 0.75f);

        Assert.Equal(SKColors.Red, pixels.GetPixelColor(0, upperY));
        Assert.Equal(SKColors.Red, pixels.GetPixelColor(rightX, upperY));
        Assert.Equal(SKColors.Black, pixels.GetPixelColor((int)(metrics.CellWidth / 2), lowerY));
    }

    [Fact]
    public void Draw_FillsAdjacentColoredRowsWithoutDarkSeams()
    {
        using var terminal = new Terminal(new TerminalOptions
        {
            Cols = 4,
            Rows = 4,
            Scrollback = 0,
            SixelEnabled = false,
            KittyGraphicsEnabled = false,
        });
        terminal.Write(
            "\x1b[48;2;255;0;0m   \r\n"
            + "\x1b[48;2;255;0;0m   \r\n"
            + "\x1b[48;2;255;0;0m   \r\n"
            + "\x1b[48;2;255;0;0m   ");

        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);
        var metrics = renderer.Metrics;
        var width = (int)Math.Ceiling(metrics.CellWidth * terminal.Cols);
        var height = (int)Math.Ceiling(metrics.CellHeight * terminal.Rows);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));

        renderer.Draw(surface.Canvas, width, height, terminal, cursorBlinkOn: true, cursorFocused: false, selection: null);
        surface.Canvas.Flush();
        using var pixels = surface.PeekPixels();
        var x = (int)(metrics.CellWidth * 1.5f);

        for (var row = 1; row < terminal.Rows; row++)
        {
            var y = (int)MathF.Floor(metrics.CellHeight * row);
            Assert.Equal(SKColors.Red, pixels.GetPixelColor(x, y));
        }
    }
}
