namespace UnoTerminal.Contracts;

public interface ITerminalTransport
{
    event Action<ReadOnlyMemory<byte>>? OutputReceived;

    void Write(ReadOnlySpan<byte> data);

    void Resize(TerminalSize size);

    event Action? Closed;
}
