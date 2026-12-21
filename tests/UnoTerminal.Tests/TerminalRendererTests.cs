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

    [Fact]
    public void ResolveClusterFont_FallsBackWhenPrimaryLacksGlyph()
    {
        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);

        using var primaryTypeface = SKTypeface.FromFamilyName("DejaVu Sans Mono", SKFontStyle.Normal);
        Assert.NotNull(primaryTypeface);
        using var primaryFont = new SKFont(primaryTypeface, 14);
        if (primaryFont.ContainsGlyph(0x280B))
        {
            return;
        }

        var resolved = renderer.ResolveClusterFont("⠋", bold: false, italic: false);

        Assert.NotSame(primaryFont, resolved);
        Assert.True(resolved.ContainsGlyph(0x280B));
    }

    [Fact]
    public void Draw_RendersFallbackSpinnerWithinItsCell()
    {
        using var terminal = new Terminal(new TerminalOptions
        {
            Cols = 3,
            Rows = 1,
            Scrollback = 0,
            SixelEnabled = false,
            KittyGraphicsEnabled = false,
        });
        terminal.Write("\x1b[31m⠋\x1b[34mX");

        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);
        var metrics = renderer.Metrics;
        var width = (int)Math.Ceiling(metrics.CellWidth * terminal.Cols);
        var height = (int)Math.Ceiling(metrics.CellHeight);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));

        renderer.Draw(surface.Canvas, width, height, terminal, cursorBlinkOn: true, cursorFocused: false, selection: null);
        surface.Canvas.Flush();
        using var pixels = surface.PeekPixels();

        var cell0End = (int)MathF.Ceiling(metrics.CellWidth);
        var cell1Start = cell0End;
        var cell1End = (int)MathF.Ceiling(metrics.CellWidth * 2);
        Assert.Contains(PixelRange(pixels, 0, cell0End, height), color => color != SKColors.Black);
        Assert.Contains(PixelRange(pixels, cell1Start, cell1End, height), IsBlue);
        Assert.DoesNotContain(PixelRange(pixels, 0, cell0End, height), IsBlue);
    }

    [Fact]
    public void Draw_KeepsWideFallbackGlyphInsideItsCells()
    {
        using var terminal = new Terminal(new TerminalOptions
        {
            Cols = 3,
            Rows = 1,
            Scrollback = 0,
            SixelEnabled = false,
            KittyGraphicsEnabled = false,
        });
        terminal.Write("\x1b[31m漢\x1b[34mX");

        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);
        if (!renderer.ResolveClusterFont("漢", bold: false, italic: false).ContainsGlyph(0x6F22))
        {
            return;
        }

        var metrics = renderer.Metrics;
        var width = (int)Math.Ceiling(metrics.CellWidth * terminal.Cols);
        var height = (int)Math.Ceiling(metrics.CellHeight);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));

        renderer.Draw(surface.Canvas, width, height, terminal, cursorBlinkOn: true, cursorFocused: false, selection: null);
        surface.Canvas.Flush();
        using var pixels = surface.PeekPixels();

        var emojiEnd = (int)MathF.Ceiling(metrics.CellWidth * 2);
        Assert.Contains(PixelRange(pixels, 0, emojiEnd, height), color => color != SKColors.Black);
        Assert.Contains(PixelRange(pixels, emojiEnd, width, height), IsBlue);
        Assert.DoesNotContain(PixelRange(pixels, 0, emojiEnd, height), IsBlue);
    }

    private static bool IsBlue(SKColor color) => color.Blue > color.Red && color.Blue > color.Green;

    private static IEnumerable<SKColor> PixelRange(SKPixmap pixels, int xStart, int xEnd, int height)
    {
        for (var x = xStart; x < xEnd; x++)
        {
            for (var y = 0; y < height; y++)
            {
                yield return pixels.GetPixelColor(x, y);
            }
        }
    }
}
