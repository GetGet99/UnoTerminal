using UnoTerminal.Contracts;
using UnoTerminal.FE.Engine;

namespace UnoTerminal.Tests;

public class ResizeMathTests
{
    [Theory]
    [InlineData(800, 450, 10, 20, 80, 22)]
    [InlineData(105, 109, 10, 20, 10, 5)]
    [InlineData(9, 19, 10, 20, 1, 1)]
    [InlineData(1920, 1080, 9.6, 19.2, 200, 56)]
    public void Compute_TruncatesToWholeCells(double width, double height, double cellWidth, double cellHeight, int cols, int rows)
    {
        Assert.Equal(new TerminalSize(cols, rows), ResizeMath.Compute(width, height, cellWidth, cellHeight));
    }

    [Theory]
    [InlineData(0, 450, 10, 20)]
    [InlineData(800, 450, 0, 20)]
    [InlineData(800, 450, 10, 0)]
    [InlineData(-1, -1, 10, 20)]
    public void Compute_InvalidInput_FallsBackToDefault(double width, double height, double cellWidth, double cellHeight)
    {
        Assert.Equal(TerminalSize.Default, ResizeMath.Compute(width, height, cellWidth, cellHeight));
    }
}
