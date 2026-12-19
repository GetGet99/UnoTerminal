using SkiaSharp;

namespace UnoTerminal.FE.Rendering;

public static class XtermPalette
{
    private static readonly SKColor[] System16 =
    [
        new(0x00, 0x00, 0x00),
        new(0x80, 0x00, 0x00),
        new(0x00, 0x80, 0x00),
        new(0x80, 0x80, 0x00),
        new(0x00, 0x00, 0x80),
        new(0x80, 0x00, 0x80),
        new(0x00, 0x80, 0x80),
        new(0xC0, 0xC0, 0xC0),
        new(0x80, 0x80, 0x80),
        new(0xFF, 0x00, 0x00),
        new(0x00, 0xFF, 0x00),
        new(0xFF, 0xFF, 0x00),
        new(0x00, 0x00, 0xFF),
        new(0xFF, 0x00, 0xFF),
        new(0x00, 0xFF, 0xFF),
        new(0xFF, 0xFF, 0xFF),
    ];

    private static readonly int[] CubeLevels = [0, 95, 135, 175, 215, 255];

    public static SKColor Get256(int index)
    {
        index = Math.Clamp(index, 0, 255);
        if (index < 16)
        {
            return System16[index];
        }

        if (index < 232)
        {
            var offset = index - 16;
            var r = CubeLevels[offset / 36];
            var g = CubeLevels[(offset % 36) / 6];
            var b = CubeLevels[offset % 6];
            return new SKColor((byte)r, (byte)g, (byte)b);
        }

        var gray = (byte)(8 + ((index - 232) * 10));
        return new SKColor(gray, gray, gray);
    }

    public static SKColor Get16(int index) => System16[Math.Clamp(index, 0, 15)];
}
