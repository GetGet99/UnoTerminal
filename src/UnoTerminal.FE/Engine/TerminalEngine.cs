using System.Text;
using UnoTerminal.Contracts;
using UnoTerminal.FE.Input;
using XTerm;
using XTerm.Common;
using XTerm.Events;
using XTerm.Input;
using XTerm.Options;

namespace UnoTerminal.FE.Engine;

public sealed class TerminalEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly object _terminalGate = new();
    private ITerminalTransport? _transport;
    private long _transportGeneration;
    private volatile bool _disposed;
    private bool _clipboardWritesEnabled = true;

    public TerminalEngine(TerminalSize size, int scrollback = 1000, string? defaultForeground = null, string? defaultBackground = null)
    {
        var options = new TerminalOptions
        {
            Cols = Math.Max(1, size.Cols),
            Rows = Math.Max(1, size.Rows),
            Scrollback = scrollback,
            CursorStyle = CursorStyle.Block,
            CursorBlink = true,
            SixelEnabled = false,
            KittyGraphicsEnabled = false,
            KittyKeyboardEnabled = true,
            ClipboardReadEnabled = true,
            TabStopWidth = 8,
        };
        options.WindowOptions.GetWinSizePixels = true;
        options.WindowOptions.GetCellSizePixels = true;
        options.WindowOptions.GetWinSizeChars = true;
        if (!string.IsNullOrEmpty(defaultForeground) || !string.IsNullOrEmpty(defaultBackground))
        {
            options.Theme = new ThemeOptions
            {
                Foreground = defaultForeground ?? "#ffffff",
                Background = defaultBackground ?? "#000000",
            };
        }

        Terminal = new Terminal(options);
        Terminal.DataReceived += OnTerminalDataReceived;
        Terminal.WindowInfoRequested += OnWindowInfoRequested;
        Terminal.TitleChanged += OnTitleChanged;
        Terminal.BellRang += OnBellRang;
        Terminal.ClipboardWriteRequested += OnClipboardWriteRequested;
        Terminal.ClipboardReadRequested += OnClipboardReadRequested;
    }

    public Terminal Terminal { get; }

    public TerminalSize Size
    {
        get
        {
            lock (_terminalGate)
            {
                return new TerminalSize(Terminal.Cols, Terminal.Rows);
            }
        }
    }

    public bool IsAttached
    {
        get
        {
            lock (_gate)
            {
                return _transport is not null;
            }
        }
    }

    internal long TransportGeneration
    {
        get
        {
            lock (_gate)
            {
                return _transportGeneration;
            }
        }
    }

    public bool IsAlternateBufferActive
    {
        get
        {
            lock (_terminalGate)
            {
                return Terminal.IsAlternateBufferActive;
            }
        }
    }

    public bool IsMouseReportingActive
    {
        get
        {
            lock (_terminalGate)
            {
                return Terminal.MouseTrackingMode != MouseTrackingMode.None;
            }
        }
    }

    public long ContentVersion
    {
        get
        {
            lock (_terminalGate)
            {
                return Terminal.ContentVersion;
            }
        }
    }

    internal object TerminalSyncRoot => _terminalGate;

    public bool ClipboardWritesEnabled
    {
        get => Volatile.Read(ref _clipboardWritesEnabled);
        set => Volatile.Write(ref _clipboardWritesEnabled, value);
    }

    public event Action? OutputWritten;

    public event Action<string>? TitleChanged;

    public event Action? BellRang;

    public event Action<string>? ClipboardWriteRequested;

    public event Action<TerminalEvents.ClipboardReadEventArgs, long>? ClipboardReadRequested;

    public event Action? TransportClosed;

    public void AttachTransport(ITerminalTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        lock (_gate)
        {
            if (_transport is not null)
            {
                throw new InvalidOperationException("A transport is already attached. Detach it before attaching another.");
            }

            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(TerminalEngine));
            }

            _transport = transport;
            _transportGeneration++;
        }

        transport.OutputReceived += OnTransportOutput;
        transport.Closed += OnTransportClosed;
        transport.Resize(Size);
    }

    public void DetachTransport()
    {
        ITerminalTransport? transport;
        lock (_gate)
        {
            transport = _transport;
            _transport = null;
            if (transport is not null)
            {
                _transportGeneration++;
            }
        }

        if (transport is null)
        {
            return;
        }

        transport.OutputReceived -= OnTransportOutput;
        transport.Closed -= OnTransportClosed;
    }

    public void Resize(TerminalSize size)
    {
        var cols = Math.Max(1, size.Cols);
        var rows = Math.Max(1, size.Rows);
        lock (_terminalGate)
        {
            if (Terminal.Cols == cols && Terminal.Rows == rows)
            {
                return;
            }

            Terminal.Resize(cols, rows);
        }

        ITerminalTransport? transport;
        lock (_gate)
        {
            transport = _transport;
        }

        transport?.Resize(new TerminalSize(cols, rows));
        OutputWritten?.Invoke();
    }

    public void SetCellPixels(int widthPixels, int heightPixels)
    {
        widthPixels = Math.Max(1, widthPixels);
        heightPixels = Math.Max(1, heightPixels);
        lock (_terminalGate)
        {
            if (Terminal.Options.CellWidthPixels == widthPixels && Terminal.Options.CellHeightPixels == heightPixels)
            {
                return;
            }

            Terminal.Options.CellWidthPixels = widthPixels;
            Terminal.Options.CellHeightPixels = heightPixels;
            Terminal.NotifyTextAreaPixelsChanged();
        }
    }

    public void SetClipboardReadEnabled(bool enabled)
    {
        lock (_terminalGate)
        {
            Terminal.Options.ClipboardReadEnabled = enabled;
        }
    }

    public void SetScrollback(int scrollback)
    {
        lock (_terminalGate)
        {
            Terminal.Buffer.SetScrollback(Math.Max(0, scrollback));
        }
    }

    public void SetDefaultColors(string foregroundHex, string backgroundHex)
    {
        lock (_terminalGate)
        {
            if (Terminal.Options.Theme is { } theme)
            {
                theme.Foreground = foregroundHex;
                theme.Background = backgroundHex;
            }
            else
            {
                Terminal.Options.Theme = new ThemeOptions { Foreground = foregroundHex, Background = backgroundHex };
            }
        }
    }

    public void SendKey(PlainKey key, PlainModifiers modifiers)
    {
        string? press;
        string? release;
        lock (_terminalGate)
        {
            press = KeyEncoding.EncodeKeyEvent(Terminal, key, modifiers, KittyKeyboardEventType.Press);
            release = KeyEncoding.EncodeKeyEvent(Terminal, key, modifiers, KittyKeyboardEventType.Release);
        }

        WriteEncoded(string.Concat(press, release));
    }

    public void SendKeyEvent(string key, string code, PlainModifiers modifiers, KittyKeyboardEventType eventType)
    {
        string? encoded;
        lock (_terminalGate)
        {
            encoded = KeyEncoding.EncodeKeyEvent(Terminal, key, code, modifiers, eventType);
        }

        WriteEncoded(encoded);
    }

    public void SendKeyEvent(PlainKey key, PlainModifiers modifiers, KittyKeyboardEventType eventType)
    {
        string? encoded;
        lock (_terminalGate)
        {
            encoded = KeyEncoding.EncodeKeyEvent(Terminal, key, modifiers, eventType);
        }

        WriteEncoded(encoded);
    }

    public void SendChar(char character, PlainModifiers modifiers)
    {
        string? encoded;
        lock (_terminalGate)
        {
            encoded = KeyEncoding.EncodeChar(Terminal, character, modifiers);
        }

        WriteEncoded(encoded);
    }

    public void SendText(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            WriteToTransport(Encoding.UTF8.GetBytes(text));
        }
    }

    public void SendMouse(
        MouseButton button,
        int x,
        int y,
        int pixelX,
        int pixelY,
        MouseEventType eventType,
        PlainModifiers modifiers)
    {
        string? encoded;
        lock (_terminalGate)
        {
            encoded = Terminal.GenerateMouseEvent(
                button,
                x,
                y,
                pixelX,
                pixelY,
                eventType,
                KeyEncoding.ToXtermModifiers(modifiers));
        }

        WriteEncoded(encoded);
    }

    public bool BeginSelection(TerminalSelection selection, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(selection);
        lock (_terminalGate)
        {
            var index = Terminal.Buffer.YDisp + row;
            if (row < 0 || row >= Terminal.Rows || index >= Terminal.Buffer.Lines.Length
                || Terminal.Buffer.Lines[index] is not { } line)
            {
                return false;
            }

            selection.Begin(line, column);
            return true;
        }
    }

    public bool ExtendSelection(TerminalSelection selection, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(selection);
        lock (_terminalGate)
        {
            var index = Terminal.Buffer.YDisp + row;
            if (row < 0 || row >= Terminal.Rows || index >= Terminal.Buffer.Lines.Length
                || Terminal.Buffer.Lines[index] is not { } line)
            {
                return false;
            }

            selection.Extend(line, column);
            return true;
        }
    }

    public string GetSelectedText(TerminalSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        lock (_terminalGate)
        {
            return selection.GetText(Terminal.Buffer);
        }
    }

    public bool RespondClipboardRead(TerminalEvents.ClipboardReadEventArgs request, string text, long generation)
        => RespondClipboardRead(request, Encoding.UTF8.GetBytes(text), generation);

    public bool RespondClipboardRead(TerminalEvents.ClipboardReadEventArgs request, byte[]? data, long generation)
    {
        lock (_gate)
        {
            if (_disposed || _transport is null || _transportGeneration != generation)
            {
                return false;
            }

            request.Respond(data);
            return true;
        }
    }

    private void WriteEncoded(string? encoded)
    {
        if (!string.IsNullOrEmpty(encoded))
        {
            WriteToTransport(Encoding.UTF8.GetBytes(encoded));
        }
    }

    public void Paste(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            Paste(text, TransportGeneration);
        }
    }

    internal bool Paste(string text, long generation)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        lock (_terminalGate)
        {
            lock (_gate)
            {
                if (_disposed || _transport is null || _transportGeneration != generation)
                {
                    return false;
                }

                Terminal.Paste(text);
            }
        }

        return true;
    }

    public void SendFocus(bool focused)
    {
        string? encoded;
        lock (_terminalGate)
        {
            encoded = Terminal.GenerateFocusEvent(focused);
        }

        WriteEncoded(encoded);
    }

    public void ScrollLines(int delta)
    {
        lock (_terminalGate)
        {
            Terminal.Buffer.ScrollDisp(delta, false);
        }

        OutputWritten?.Invoke();
    }

    public void ScrollToBottom()
    {
        lock (_terminalGate)
        {
            Terminal.ScrollToBottom();
        }

        OutputWritten?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachTransport();
        lock (_terminalGate)
        {
            Terminal.DataReceived -= OnTerminalDataReceived;
            Terminal.WindowInfoRequested -= OnWindowInfoRequested;
            Terminal.TitleChanged -= OnTitleChanged;
            Terminal.BellRang -= OnBellRang;
            Terminal.ClipboardWriteRequested -= OnClipboardWriteRequested;
            Terminal.ClipboardReadRequested -= OnClipboardReadRequested;
            Terminal.Dispose();
        }
    }

    private void WriteToTransport(ReadOnlySpan<byte> data)
    {
        ITerminalTransport? transport;
        lock (_gate)
        {
            transport = _transport;
        }

        transport?.Write(data);
    }

    private void OnTransportOutput(ReadOnlyMemory<byte> data)
    {
        if (_disposed || data.IsEmpty)
        {
            return;
        }

        lock (_terminalGate)
        {
            if (_disposed)
            {
                return;
            }

            Terminal.Write(data.Span);
        }

        OutputWritten?.Invoke();
    }

    private void OnTransportClosed()
    {
        TransportClosed?.Invoke();
        DetachTransport();
    }

    private void OnTerminalDataReceived(object? sender, TerminalEvents.DataEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Data))
        {
            WriteToTransport(Encoding.UTF8.GetBytes(e.Data));
        }
    }

    private void OnWindowInfoRequested(object? sender, TerminalEvents.WindowInfoRequestedEventArgs e)
    {
        switch (e.Request)
        {
            case WindowInfoRequest.SizePixels:
                e.WidthPixels = Terminal.Cols * Terminal.Options.CellWidthPixels;
                e.HeightPixels = Terminal.Rows * Terminal.Options.CellHeightPixels;
                e.Handled = true;
                break;
            case WindowInfoRequest.CellSizePixels:
                e.CellWidth = Terminal.Options.CellWidthPixels;
                e.CellHeight = Terminal.Options.CellHeightPixels;
                e.Handled = true;
                break;
            case WindowInfoRequest.SizeCharacters:
                e.WidthPixels = Terminal.Cols;
                e.HeightPixels = Terminal.Rows;
                e.Handled = true;
                break;
            case WindowInfoRequest.State:
                e.IsIconified = false;
                e.Handled = true;
                break;
            case WindowInfoRequest.Title:
                e.Title = Terminal.Title ?? string.Empty;
                e.Handled = true;
                break;
            case WindowInfoRequest.IconTitle:
                e.Title = Terminal.IconTitle ?? string.Empty;
                e.Handled = true;
                break;
        }
    }

    private void OnTitleChanged(object? sender, TerminalEvents.TitleChangeEventArgs e)
    {
        TitleChanged?.Invoke(e.Title ?? string.Empty);
    }

    private void OnBellRang(object? sender, EventArgs e)
    {
        BellRang?.Invoke();
    }

    private void OnClipboardWriteRequested(object? sender, TerminalEvents.ClipboardWriteEventArgs e)
    {
        if (ClipboardWritesEnabled && !string.IsNullOrEmpty(e.Text))
        {
            ClipboardWriteRequested?.Invoke(e.Text);
        }
    }

    private void OnClipboardReadRequested(object? sender, TerminalEvents.ClipboardReadEventArgs e)
    {
        long generation;
        lock (_gate)
        {
            generation = _transportGeneration;
        }

        ClipboardReadRequested?.Invoke(e, generation);
    }
}
