using UnoTerminal.Contracts;
using UnoTerminal.FE.Engine;
using UnoTerminal.FE.Input;
using XTerm.Common;
using XTerm.Input;

namespace UnoTerminal.Tests;

public class EngineTransportTests
{
    private static TerminalEngine CreateEngine(int cols = 80, int rows = 24, int scrollback = 1000)
        => new(new TerminalSize(cols, rows), scrollback, "#ffffff", "#000000");

    [Fact]
    public void Attach_PushesCurrentSizeSynchronously()
    {
        using var engine = CreateEngine(120, 40);
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        Assert.Equal(new TerminalSize(120, 40), transport.LastResize);
        Assert.True(engine.IsAttached);
    }

    [Fact]
    public void Attach_DoubleAttach_Throws()
    {
        using var engine = CreateEngine();
        engine.AttachTransport(new FakeTransport());
        Assert.Throws<InvalidOperationException>(() => engine.AttachTransport(new FakeTransport()));
    }

    [Fact]
    public void Detach_AllowsReattach_AndStopsForwardingToOldTransport()
    {
        using var engine = CreateEngine();
        var first = new FakeTransport();
        engine.AttachTransport(first);
        engine.DetachTransport();
        Assert.False(engine.IsAttached);

        engine.SendKey(PlainKey.Enter, PlainModifiers.None);
        Assert.Equal(string.Empty, first.WrittenText);

        var second = new FakeTransport();
        engine.AttachTransport(second);
        engine.SendKey(PlainKey.Enter, PlainModifiers.None);
        Assert.Equal("\r", second.WrittenText);
    }

    [Fact]
    public void OutputBytes_RenderIntoBuffer()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);

        transport.Feed("\x1b[31mhello");
        Assert.Contains("hello", engine.Terminal.GetLine(0));
        var cell = engine.Terminal.Buffer.Lines[engine.Terminal.Buffer.YDisp]![0];
        Assert.Equal(ColorMode.Palette16, cell.Attributes.GetFgColorKind());
        Assert.Equal(1, cell.Attributes.GetFgColor());
    }

    [Fact]
    public void InputBytes_ReachTransport()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);

        engine.SendKey(PlainKey.Up, PlainModifiers.None);
        engine.SendChar('c', new PlainModifiers(false, true, false));
        engine.SendText("héllo");

        Assert.Equal("\x1b[A\x03héllo", transport.WrittenText);
    }

    [Fact]
    public void DeviceAttributeQuery_ReplyReachesTransport()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);

        transport.Feed("\x1b[c");
        Assert.StartsWith("\x1b[?", transport.WrittenText);
        Assert.EndsWith("c", transport.WrittenText);
    }

    [Fact]
    public void Resize_ForwardsToTerminalAndTransport()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);

        engine.Resize(new TerminalSize(100, 30));
        Assert.Equal(100, engine.Terminal.Cols);
        Assert.Equal(30, engine.Terminal.Rows);
        Assert.Equal(new TerminalSize(100, 30), transport.LastResize);
    }

    [Fact]
    public void Paste_BracketedWhenAppEnabled()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);

        transport.Feed("\x1b[?2004h");
        engine.Paste("line1\r\nline2");
        Assert.Contains("\x1b[200~line1\rline2\x1b[201~", transport.WrittenText);
    }

    [Fact]
    public void Paste_UnbracketedConvertsNewlinesToCarriageReturns()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);

        engine.Paste("a\nb");
        Assert.Equal("a\rb", transport.WrittenText);
    }

    [Fact]
    public void TransportClosed_Detaches_AndAllowsReattach()
    {
        using var engine = CreateEngine();
        var first = new FakeTransport();
        engine.AttachTransport(first);

        first.RaiseClosed();
        Assert.False(engine.IsAttached);

        var second = new FakeTransport();
        engine.AttachTransport(second);
        Assert.True(engine.IsAttached);
        Assert.Equal(new TerminalSize(80, 24), second.LastResize);
    }

    [Fact]
    public void WindowSizeQuery_AnsweredFromGridMetrics()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        engine.SetCellPixels(9, 18);

        transport.Feed("\x1b[14t\x1b[16t");
        Assert.Contains("\x1b[4;432;720t", transport.WrittenText);
        Assert.Contains("\x1b[6;18;9t", transport.WrittenText);
    }

    [Fact]
    public void ScrollLines_MovesViewportAndBack()
    {
        using var engine = CreateEngine(10, 3, scrollback: 100);
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        for (var i = 0; i < 10; i++)
        {
            transport.Feed($"L{i}\r\n");
        }

        var bottom = engine.Terminal.Buffer.YDisp;
        engine.ScrollLines(-2);
        Assert.Equal(bottom - 2, engine.Terminal.Buffer.YDisp);
        engine.ScrollToBottom();
        Assert.Equal(bottom, engine.Terminal.Buffer.YDisp);
    }

    [Fact]
    public void MouseInput_UsesNegotiatedSgrReporting()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        transport.Feed("\x1b[?1000h\x1b[?1006h");

        Assert.True(engine.IsMouseReportingActive);
        engine.SendMouse(MouseButton.Left, 2, 3, 12, 18, MouseEventType.Down, PlainModifiers.None);
        engine.SendMouse(MouseButton.Left, 2, 3, 12, 18, MouseEventType.Up, PlainModifiers.None);

        Assert.Equal("\x1b[<0;3;4M\x1b[<0;3;4m", transport.WrittenText);
    }

    [Fact]
    public void SendKey_SendsKittyTapWithPressAndRelease()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        transport.Feed("\x1b[>3u");

        engine.SendKey(PlainKey.Up, new PlainModifiers(true, true, false));

        Assert.Equal("\x1b[1;6A\x1b[1;6:3A", transport.WrittenText);
    }

    [Fact]
    public void SendChar_ControlCharacterRemainsLegacyWithKittyNegotiated()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        transport.Feed("\x1b[>3u");

        engine.SendChar('c', new PlainModifiers(false, true, false));

        Assert.Equal("\x03", transport.WrittenText);
    }

    [Fact]
    public void ClipboardReadDisabled_DoesNotRaiseRequest()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        var requestCount = 0;
        engine.ClipboardReadRequested += (_, _) => requestCount++;
        engine.SetClipboardReadEnabled(false);

        transport.Feed("\x1b]52;c;?\x07");

        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task ClipboardRead_CanRespondAfterDeferring()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        Task<bool>? responseTask = null;
        engine.ClipboardReadRequested += (request, generation) =>
        {
            request.Defer();
            responseTask = Task.Run(() => engine.RespondClipboardRead(request, "approved", generation));
        };

        transport.Feed("\x1b]52;c;?\x07");

        Assert.NotNull(responseTask);
        Assert.True(await responseTask);
        Assert.Contains("YXBwcm92ZWQ=", transport.WrittenText);
    }

    [Fact]
    public void ClipboardRead_IsDeniedWhenDetachedBeforeResponse()
    {
        using var engine = CreateEngine();
        var first = new FakeTransport();
        engine.AttachTransport(first);
        var requestArgs = default(XTerm.Events.TerminalEvents.ClipboardReadEventArgs);
        var generation = 0L;
        engine.ClipboardReadRequested += (request, currentGeneration) =>
        {
            request.Defer();
            requestArgs = request;
            generation = currentGeneration;
        };
        first.Feed("\x1b]52;c;?\x07");

        engine.DetachTransport();
        var replacement = new FakeTransport();
        engine.AttachTransport(replacement);

        Assert.NotNull(requestArgs);
        Assert.False(engine.RespondClipboardRead(requestArgs!, "stale", generation));
        Assert.Empty(replacement.WrittenText);
    }

    [Fact]
    public void SendChar_ControlV_StaysLegacyWithKittyNegotiated()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        transport.Feed("\x1b[>3u");

        engine.SendChar('v', new PlainModifiers(false, true, false));

        Assert.Equal("\x16", transport.WrittenText);
    }

    [Fact]
    public void ClipboardRead_KittyImageMime_CanRespondWithBytes()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        engine.ClipboardReadRequested += (request, generation) =>
        {
            request.Defer();
            engine.RespondClipboardRead(
                request,
                request.MimeType == "image/png" ? png : null,
                generation);
        };

        var mimes = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("image/png text/plain"));
        transport.Feed($"\x1b]5522;type=read:id=r1;{mimes}\x1b\\");

        Assert.Contains(
            $"\x1b]5522;type=read:status=DATA:mime=aW1hZ2UvcG5n:id=r1;{Convert.ToBase64String(png)}\x1b\\",
            transport.WrittenText);
        Assert.Contains("\x1b]5522;type=read:status=DONE:id=r1\x1b\\", transport.WrittenText);
        Assert.DoesNotContain("dGV4dC9wbGFpbg==", transport.WrittenText);
    }

    [Fact]
    public void ClipboardRead_KittyDeclined_EqualsEperm()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        engine.ClipboardReadRequested += (request, generation) =>
        {
            request.Defer();
            engine.RespondClipboardRead(request, (byte[]?)null, generation);
        };

        var mimes = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("image/png"));
        transport.Feed($"\x1b]5522;type=read:id=r2;{mimes}\x1b\\");

        Assert.Equal("\x1b]5522;type=read:status=EPERM:id=r2\x1b\\", transport.WrittenText);
    }

    [Fact]
    public void ClipboardRead_Osc52Declined_StaysSilent()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        engine.ClipboardReadRequested += (request, generation) =>
        {
            request.Defer();
            engine.RespondClipboardRead(request, (byte[]?)null, generation);
        };

        transport.Feed("\x1b]52;c;?\x07");

        Assert.Equal(string.Empty, transport.WrittenText);
    }

    [Fact]
    public void ClipboardWrites_CanBeDisabledWithoutAffectingPaste()
    {
        using var engine = CreateEngine();
        var transport = new FakeTransport();
        engine.AttachTransport(transport);
        engine.ClipboardWritesEnabled = false;

        transport.Feed("\x1b]52;c;SGVsbG8=\x07");
        engine.Paste("paste");

        Assert.Equal("paste", transport.WrittenText);
    }

    [Fact]
    public void Attach_NullTransport_Throws()
    {
        using var engine = CreateEngine();
        Assert.Throws<ArgumentNullException>(() => engine.AttachTransport(null!));
    }
}
