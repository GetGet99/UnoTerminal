using SkiaSharp;
using UnoTerminal.Contracts;
using UnoTerminal.FE.Engine;
using UnoTerminal.FE.Rendering;

namespace UnoTerminal.Tests;

public class CursorFocusTests
{
    [Fact]
    public void BlockCursor_FocusedFillsCell_UnfocusedIsHollow()
    {
        using var renderer = new TerminalRenderer();
        renderer.SetFont("DejaVu Sans Mono", 14, 1);
        using var engine = new TerminalEngine(new TerminalSize(2, 1), 0, "#ffffff", "#000000");

        var metrics = renderer.Metrics;
        var width = Math.Max(1, (int)Math.Ceiling(metrics.CellWidth * 2));
        var height = Math.Max(1, (int)Math.Ceiling(metrics.CellHeight));

        var focused = RenderPixel(renderer, engine, width, height, focused: true, width / 4, height / 2);
        var unfocusedCenter = RenderPixel(renderer, engine, width, height, focused: false, width / 4, height / 2);
        var unfocusedEdge = RenderPixel(renderer, engine, width, height, focused: false, width / 4, 0);

        Assert.Equal(SKColors.White, focused);
        Assert.Equal(SKColors.Black, unfocusedCenter);
        Assert.True(unfocusedEdge.Red > 200, $"expected outline pixel, got {unfocusedEdge}");
    }

    private static SKColor RenderPixel(TerminalRenderer renderer, TerminalEngine engine, int width, int height, bool focused, int x, int y)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        renderer.Draw(surface.Canvas, width, height, engine.Terminal, cursorBlinkOn: true, cursorFocused: focused, selection: null);
        surface.Canvas.Flush();
        using var pixels = surface.PeekPixels();
        return pixels.GetPixelColor(x, y);
    }
}
