using UnoTerminal.FE.Input;
using XTerm;
using XTerm.Input;
using XTerm.Options;

namespace UnoTerminal.Tests;

public class KeyEncodingTests
{
    private static Terminal CreateTerminal() => new(new TerminalOptions
    {
        Cols = 80,
        Rows = 24,
        Scrollback = 1000,
        SixelEnabled = false,
        KittyGraphicsEnabled = false,
        KittyKeyboardEnabled = true,
    });

    [Theory]
    [InlineData(PlainKey.Enter, false, false, false, "\r")]
    [InlineData(PlainKey.Tab, false, false, false, "\t")]
    [InlineData(PlainKey.Tab, true, false, false, "\x1b[Z")]
    [InlineData(PlainKey.Backspace, false, false, false, "\x7f")]
    [InlineData(PlainKey.Backspace, false, true, false, "\x08")]
    [InlineData(PlainKey.Escape, false, false, false, "\x1b")]
    [InlineData(PlainKey.Up, false, false, false, "\x1b[A")]
    [InlineData(PlainKey.Up, false, true, false, "\x1b[1;5A")]
    [InlineData(PlainKey.Left, false, false, true, "\x1b[1;3D")]
    [InlineData(PlainKey.Down, true, false, false, "\x1b[1;2B")]
    [InlineData(PlainKey.Home, false, false, false, "\x1b[H")]
    [InlineData(PlainKey.End, false, true, false, "\x1b[1;5F")]
    [InlineData(PlainKey.PageUp, false, false, false, "\x1b[5~")]
    [InlineData(PlainKey.PageDown, false, false, false, "\x1b[6~")]
    [InlineData(PlainKey.Insert, false, false, false, "\x1b[2~")]
    [InlineData(PlainKey.Delete, false, false, false, "\x1b[3~")]
    [InlineData(PlainKey.F1, false, false, false, "\x1bOP")]
    [InlineData(PlainKey.F5, false, false, false, "\x1b[15~")]
    [InlineData(PlainKey.F5, false, true, false, "\x1b[15;5~")]
    [InlineData(PlainKey.F12, false, false, false, "\x1b[24~")]
    public void EncodeKey_LegacyTable(PlainKey key, bool shift, bool control, bool alt, string expected)
    {
        using var terminal = CreateTerminal();
        var actual = KeyEncoding.EncodeKey(terminal, key, new PlainModifiers(shift, control, alt));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void EncodeKey_ApplicationCursorMode_UsesSs3()
    {
        using var terminal = CreateTerminal();
        terminal.Write("\x1b[?1h");
        Assert.Equal("\x1bOA", KeyEncoding.EncodeKey(terminal, PlainKey.Up, PlainModifiers.None));
        Assert.Equal("\x1bOH", KeyEncoding.EncodeKey(terminal, PlainKey.Home, PlainModifiers.None));
    }

    [Fact]
    public void EncodeKeyEvent_KittyReportsPressAndRelease()
    {
        using var terminal = CreateTerminal();
        terminal.Write("\x1b[>3u");
        Assert.True(terminal.KittyKeyboardActive);

        var press = KeyEncoding.EncodeKeyEvent(
            terminal,
            PlainKey.Up,
            new PlainModifiers(true, true, false),
            KittyKeyboardEventType.Press);
        var release = KeyEncoding.EncodeKeyEvent(
            terminal,
            PlainKey.Up,
            new PlainModifiers(true, true, false),
            KittyKeyboardEventType.Release);

        Assert.NotNull(press);
        Assert.NotNull(release);
        Assert.Equal("\x1b[1;6A", press);
        Assert.Equal("\x1b[1;6:3A", release);
        Assert.Contains(":3", release);
        Assert.NotEqual(press, release);
    }

    [Fact]
    public void EncodeKeyEvent_KittyModifierReleaseOmitsReleasedModifier()
    {
        using var terminal = CreateTerminal();
        terminal.Write("\x1b[>10u");

        var press = KeyEncoding.EncodeKeyEvent(
            terminal,
            "Alt",
            "AltLeft",
            new PlainModifiers(false, false, true),
            KittyKeyboardEventType.Press);
        var release = KeyEncoding.EncodeKeyEvent(
            terminal,
            "Alt",
            "AltLeft",
            PlainModifiers.None,
            KittyKeyboardEventType.Release);

        Assert.NotNull(press);
        Assert.NotNull(release);
        Assert.EndsWith(";1:3u", release);
    }

    [Fact]
    public void EncodeKeyEvent_UsesLegacyControlCharacterWithoutKittyNegotiation()
    {
        using var terminal = CreateTerminal();
        var press = KeyEncoding.EncodeKeyEvent(
            terminal,
            "c",
            "KeyC",
            new PlainModifiers(false, true, false),
            KittyKeyboardEventType.Press);
        var release = KeyEncoding.EncodeKeyEvent(
            terminal,
            "c",
            "KeyC",
            new PlainModifiers(false, true, false),
            KittyKeyboardEventType.Release);

        Assert.Equal("\x03", press);
        Assert.Null(release);
    }

    [Fact]
    public void EncodeKeyEvent_KittyReportsPrintableKeyRelease()
    {
        using var terminal = CreateTerminal();
        terminal.Write("\x1b[>3u");

        var press = KeyEncoding.EncodeKeyEvent(
            terminal,
            "a",
            "KeyA",
            PlainModifiers.None,
            KittyKeyboardEventType.Press);
        var release = KeyEncoding.EncodeKeyEvent(
            terminal,
            "a",
            "KeyA",
            PlainModifiers.None,
            KittyKeyboardEventType.Release);

        Assert.Equal("a", press);
        Assert.Equal("\x1b[97;1:3u", release);
    }

    [Fact]
    public void EncodeKeyEvent_KittyDisambiguatesModifiedPrintableKeys()
    {
        using var terminal = CreateTerminal();
        terminal.Write("\x1b[>3u");

        var press = KeyEncoding.EncodeKeyEvent(
            terminal,
            "T",
            "KeyT",
            new PlainModifiers(true, true, false),
            KittyKeyboardEventType.Press);
        var release = KeyEncoding.EncodeKeyEvent(
            terminal,
            "T",
            "KeyT",
            new PlainModifiers(true, true, false),
            KittyKeyboardEventType.Release);

        Assert.Equal("\x1b[116;6u", press);
        Assert.Equal("\x1b[116;6:3u", release);
    }

    [Theory]
    [InlineData('c', false, false, false, "c")]
    [InlineData('c', false, true, false, "\x03")]
    [InlineData('C', true, true, false, "\x03")]
    [InlineData('a', false, false, true, "\u001ba")]
    [InlineData(' ', false, true, false, "\x00")]
    public void EncodeChar_Table(char character, bool shift, bool control, bool alt, string expected)
    {
        using var terminal = CreateTerminal();
        var actual = KeyEncoding.EncodeChar(terminal, character, new PlainModifiers(shift, control, alt));
        Assert.Equal(expected, actual);
    }
}
