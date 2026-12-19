using System.Text;
using UnoTerminal.Contracts;

namespace UnoTerminal.Tests;

public sealed class FakeTransport : ITerminalTransport
{
    private readonly List<byte[]> _writes = [];

    public List<TerminalSize> Resizes { get; } = [];

    public TerminalSize? LastResize => Resizes.Count > 0 ? Resizes[^1] : null;

    public string WrittenText
    {
        get
        {
            lock (_writes)
            {
                return string.Concat(_writes.Select(bytes => Encoding.UTF8.GetString(bytes)));
            }
        }
    }

    public int WriteCount
    {
        get
        {
            lock (_writes)
            {
                return _writes.Count;
            }
        }
    }

    public event Action<ReadOnlyMemory<byte>>? OutputReceived;

    public event Action? Closed;

    public void Write(ReadOnlySpan<byte> data)
    {
        lock (_writes)
        {
            _writes.Add(data.ToArray());
        }
    }

    public void Resize(TerminalSize size)
    {
        lock (_writes)
        {
            Resizes.Add(size);
        }
    }

    public void Feed(string text)
    {
        OutputReceived?.Invoke(Encoding.UTF8.GetBytes(text));
    }

    public void Feed(byte[] bytes)
    {
        OutputReceived?.Invoke(bytes);
    }

    public void RaiseClosed()
    {
        Closed?.Invoke();
    }
}
