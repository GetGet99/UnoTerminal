using System.Threading.Channels;
using Porta.Pty;
using UnoTerminal.Contracts;

namespace UnoTerminal.Demo.Transport;

public sealed class PortaTerminalTransport : ITerminalTransport, IDisposable
{
    private readonly object _gate = new();
    private readonly Channel<byte[]> _writes = Channel.CreateUnbounded<byte[]>();
    private CancellationTokenSource? _cts;
    private IPtyConnection? _connection;
    private Task? _readerTask;
    private Task? _writerTask;
    private int _closedRaised;
    private bool _disposed;

    public TerminalSize LastSize { get; private set; } = TerminalSize.Default;

    public int? ExitCode { get; private set; }

    public int? Pid => _connection?.Pid;

    public event Action<ReadOnlyMemory<byte>>? OutputReceived;

    public event Action? Closed;

    public async Task StartAsync(PtyOptions options, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_connection is not null)
        {
            throw new InvalidOperationException("This transport has already been started.");
        }

        var size = LastSize;
        options.Cols = Math.Max(1, size.Cols);
        options.Rows = Math.Max(1, size.Rows);

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _connection = await PtyProvider.SpawnAsync(options, _cts.Token).ConfigureAwait(false);
        _connection.ProcessExited += OnProcessExited;

        _readerTask = Task.Run(ReadLoopAsync);
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        _writes.Writer.TryWrite(data.ToArray());
    }

    public void Resize(TerminalSize size)
    {
        lock (_gate)
        {
            LastSize = size;
        }

        _connection?.Resize(Math.Max(1, size.Cols), Math.Max(1, size.Rows));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _connection?.ProcessExited -= OnProcessExited;
            if (_connection is not null && !_connection.HasExited)
            {
                _connection.Kill();
            }
        }
        catch (Exception)
        {
        }

        _cts?.Cancel();
        _writes.Writer.Complete();
        _connection?.Dispose();
    }

    private void OnProcessExited(object? sender, PtyExitedEventArgs e)
    {
        ExitCode = e.ExitCode;
        RaiseClosed();
    }

    private void RaiseClosed()
    {
        if (Interlocked.Exchange(ref _closedRaised, 1) == 0)
        {
            Closed?.Invoke();
        }
    }

    private async Task ReadLoopAsync()
    {
        var connection = _connection;
        if (connection is null)
        {
            return;
        }

        var buffer = new byte[8192];
        try
        {
            while (!_cts!.Token.IsCancellationRequested)
            {
                var read = await connection.ReaderStream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                var copy = new byte[read];
                Buffer.BlockCopy(buffer, 0, copy, 0, read);
                OutputReceived?.Invoke(copy);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            RaiseClosed();
        }
    }

    private async Task WriteLoopAsync()
    {
        var connection = _connection;
        if (connection is null)
        {
            return;
        }

        try
        {
            await foreach (var data in _writes.Reader.ReadAllAsync(_cts!.Token).ConfigureAwait(false))
            {
                await connection.WriterStream.WriteAsync(data, _cts.Token).ConfigureAwait(false);
                await connection.WriterStream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }
}
