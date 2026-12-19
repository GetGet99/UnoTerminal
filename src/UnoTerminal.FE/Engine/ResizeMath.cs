using UnoTerminal.Contracts;

namespace UnoTerminal.FE.Engine;

public static class ResizeMath
{
    public static TerminalSize Compute(double pixelWidth, double pixelHeight, double cellWidth, double cellHeight)
    {
        if (cellWidth <= 0 || cellHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
        {
            return TerminalSize.Default;
        }

        var cols = (int)Math.Floor(pixelWidth / cellWidth);
        var rows = (int)Math.Floor(pixelHeight / cellHeight);
        return new TerminalSize(Math.Max(1, cols), Math.Max(1, rows));
    }
}
