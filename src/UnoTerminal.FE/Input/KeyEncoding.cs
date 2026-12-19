using XTerm;
using XTerm.Input;
using XTerm.Options;

namespace UnoTerminal.FE.Input;

public static class KeyEncoding
{
    public static string? EncodeKey(Terminal terminal, PlainKey key, PlainModifiers modifiers)
    {
        return EncodeKeyEvent(terminal, ToKeyEvent(key, modifiers), KittyKeyboardEventType.Press);
    }

    public static string? EncodeKeyEvent(
        Terminal terminal,
        string key,
        string code,
        PlainModifiers modifiers,
        KittyKeyboardEventType eventType)
    {
        return EncodeKeyEvent(terminal, new KeyEvent
        {
            Key = key,
            Code = code,
            ShiftKey = modifiers.Shift,
            CtrlKey = modifiers.Control,
            AltKey = modifiers.Alt,
        }, eventType);
    }

    public static string? EncodeKeyEvent(
        Terminal terminal,
        PlainKey key,
        PlainModifiers modifiers,
        KittyKeyboardEventType eventType)
    {
        return EncodeKeyEvent(terminal, ToKeyEvent(key, modifiers), eventType);
    }

    public static string? EncodeChar(Terminal terminal, char character, PlainModifiers modifiers)
    {
        var result = terminal.GenerateCharInput(character, ToXtermModifiers(modifiers));
        return string.IsNullOrEmpty(result) ? null : result;
    }

    public static KeyModifiers ToXtermModifiers(PlainModifiers modifiers)
    {
        var result = KeyModifiers.None;
        if (modifiers.Shift)
        {
            result |= KeyModifiers.Shift;
        }

        if (modifiers.Control)
        {
            result |= KeyModifiers.Control;
        }

        if (modifiers.Alt)
        {
            result |= KeyModifiers.Alt;
        }

        return result;
    }

    private static string? EncodeKeyEvent(Terminal terminal, KeyEvent keyEvent, KittyKeyboardEventType eventType)
    {
        var result = terminal.EncodeKey(keyEvent, eventType);
        return string.IsNullOrEmpty(result) ? null : result;
    }

    private static KeyEvent ToKeyEvent(PlainKey key, PlainModifiers modifiers)
    {
        var (name, code) = key switch
        {
            PlainKey.Enter => ("Enter", "Enter"),
            PlainKey.Tab => ("Tab", "Tab"),
            PlainKey.Backspace => ("Backspace", "Backspace"),
            PlainKey.Escape => ("Escape", "Escape"),
            PlainKey.Up => ("ArrowUp", "ArrowUp"),
            PlainKey.Down => ("ArrowDown", "ArrowDown"),
            PlainKey.Left => ("ArrowLeft", "ArrowLeft"),
            PlainKey.Right => ("ArrowRight", "ArrowRight"),
            PlainKey.Home => ("Home", "Home"),
            PlainKey.End => ("End", "End"),
            PlainKey.PageUp => ("PageUp", "PageUp"),
            PlainKey.PageDown => ("PageDown", "PageDown"),
            PlainKey.Insert => ("Insert", "Insert"),
            PlainKey.Delete => ("Delete", "Delete"),
            PlainKey.Space => (" ", "Space"),
            PlainKey.F1 => ("F1", "F1"),
            PlainKey.F2 => ("F2", "F2"),
            PlainKey.F3 => ("F3", "F3"),
            PlainKey.F4 => ("F4", "F4"),
            PlainKey.F5 => ("F5", "F5"),
            PlainKey.F6 => ("F6", "F6"),
            PlainKey.F7 => ("F7", "F7"),
            PlainKey.F8 => ("F8", "F8"),
            PlainKey.F9 => ("F9", "F9"),
            PlainKey.F10 => ("F10", "F10"),
            PlainKey.F11 => ("F11", "F11"),
            PlainKey.F12 => ("F12", "F12"),
            PlainKey.Keypad0 => ("0", "Numpad0"),
            PlainKey.Keypad1 => ("1", "Numpad1"),
            PlainKey.Keypad2 => ("2", "Numpad2"),
            PlainKey.Keypad3 => ("3", "Numpad3"),
            PlainKey.Keypad4 => ("4", "Numpad4"),
            PlainKey.Keypad5 => ("5", "Numpad5"),
            PlainKey.Keypad6 => ("6", "Numpad6"),
            PlainKey.Keypad7 => ("7", "Numpad7"),
            PlainKey.Keypad8 => ("8", "Numpad8"),
            PlainKey.Keypad9 => ("9", "Numpad9"),
            PlainKey.KeypadAdd => ("+", "NumpadAdd"),
            PlainKey.KeypadSubtract => ("-", "NumpadSubtract"),
            PlainKey.KeypadMultiply => ("*", "NumpadMultiply"),
            PlainKey.KeypadDivide => ("/", "NumpadDivide"),
            PlainKey.KeypadDecimal => (".", "NumpadDecimal"),
            PlainKey.KeypadEnter => ("Enter", "NumpadEnter"),
            _ => (string.Empty, string.Empty),
        };

        return new KeyEvent
        {
            Key = name,
            Code = code,
            ShiftKey = modifiers.Shift,
            CtrlKey = modifiers.Control,
            AltKey = modifiers.Alt,
        };
    }
}
