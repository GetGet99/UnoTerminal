using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using UnoTerminal.FE.Engine;
using Windows.ApplicationModel.DataTransfer;
using XTerm.Events;

namespace UnoTerminal.FE;

internal sealed class TerminalClipboardController
{
    private readonly TerminalEngine _engine;
    private readonly object _readCancellationGate = new();
    private readonly object _readTasksGate = new();
    private readonly object _pasteGate = new();
    private readonly HashSet<Task> _readTasks = [];
    private DispatcherQueue? _dispatcherQueue;
    private CancellationTokenSource _readCancellation = new();
    private CancellationTokenSource? _pasteCancellation;
    private Task? _pasteTask;
    private int _readPolicy = (int)ClipboardReadPolicy.Callback;
    private Func<TerminalClipboardReadRequest, CancellationToken, Task<bool>>? _consentCallback;

    public TerminalClipboardController(TerminalEngine engine, DispatcherQueue? dispatcherQueue)
    {
        _engine = engine;
        _dispatcherQueue = dispatcherQueue;
    }

    public Func<TerminalClipboardReadRequest, CancellationToken, Task<bool>>? ConsentCallback
    {
        get => Volatile.Read(ref _consentCallback);
        set
        {
            CancellationTokenSource cancellation;
            lock (_readCancellationGate)
            {
                if (ReferenceEquals(_consentCallback, value))
                {
                    return;
                }

                Volatile.Write(ref _consentCallback, value);
                cancellation = ReplaceReadCancellationLocked();
            }

            cancellation.Cancel();
        }
    }

    public void SetDispatcherQueue(DispatcherQueue? dispatcherQueue)
    {
        Volatile.Write(ref _dispatcherQueue, dispatcherQueue);
    }

    public void SetReadPolicy(ClipboardReadPolicy policy)
    {
        CancellationTokenSource cancellation;
        lock (_readCancellationGate)
        {
            Volatile.Write(ref _readPolicy, (int)policy);
            cancellation = ReplaceReadCancellationLocked();
        }

        cancellation.Cancel();
        _engine.SetClipboardReadEnabled(policy != ClipboardReadPolicy.Never);
    }

    public void Paste()
    {
        var generation = _engine.TransportGeneration;
        lock (_pasteGate)
        {
            _pasteCancellation?.Cancel();
            _pasteCancellation?.Dispose();
            _pasteCancellation = new CancellationTokenSource();
            _pasteTask = PasteFromClipboardAsync(_pasteCancellation.Token, generation);
        }
    }

    public void CopyText(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            SetClipboardText(text);
        }
    }

    public void CancelPending()
    {
        lock (_pasteGate)
        {
            _pasteCancellation?.Cancel();
        }

        CancelReads();
    }

    public void HandleClipboardWriteRequested(string text)
    {
        Volatile.Read(ref _dispatcherQueue)?.TryEnqueue(() => SetClipboardText(text));
    }

    public void HandleClipboardReadRequested(TerminalEvents.ClipboardReadEventArgs request, long generation)
    {
        var policy = CurrentReadPolicy;
        var consentCallback = ConsentCallback;
        var dispatcherQueue = Volatile.Read(ref _dispatcherQueue);
        if (policy == ClipboardReadPolicy.Never
            || (policy == ClipboardReadPolicy.Callback && consentCallback is null)
            || dispatcherQueue is null)
        {
            return;
        }

        var cancellationToken = GetReadToken();
        request.Defer();
        dispatcherQueue.TryEnqueue(() => TrackRead(ResolveClipboardReadAsync(
            request,
            generation,
            policy,
            consentCallback,
            cancellationToken)));
    }

    private async Task PasteFromClipboardAsync(CancellationToken cancellationToken, long generation)
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content is null || !content.Contains(StandardDataFormats.Text))
            {
                return;
            }

            var text = await content.GetTextAsync().AsTask(cancellationToken);
            if (!string.IsNullOrEmpty(text))
            {
                lock (_pasteGate)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _engine.Paste(text, generation);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
    }

    private async Task ResolveClipboardReadAsync(
        TerminalEvents.ClipboardReadEventArgs request,
        long generation,
        ClipboardReadPolicy policy,
        Func<TerminalClipboardReadRequest, CancellationToken, Task<bool>>? consentCallback,
        CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested || policy != CurrentReadPolicy)
            {
                return;
            }

            if (policy == ClipboardReadPolicy.Callback)
            {
                var allowed = await RunOnUiAsync(
                    () => consentCallback!(new TerminalClipboardReadRequest(request.Target, request.MimeType), cancellationToken)
                        ?? Task.FromResult(false),
                    cancellationToken);
                if (!allowed)
                {
                    return;
                }
            }

            if (cancellationToken.IsCancellationRequested || CurrentReadPolicy == ClipboardReadPolicy.Never)
            {
                return;
            }

            var text = await RunOnUiAsync(() => ReadClipboardTextAsync(cancellationToken), cancellationToken);
            if (text is not null)
            {
                lock (_readCancellationGate)
                {
                    var callbackUnchanged = policy != ClipboardReadPolicy.Callback
                        || ReferenceEquals(consentCallback, ConsentCallback);
                    if (!cancellationToken.IsCancellationRequested
                        && policy == CurrentReadPolicy
                        && callbackUnchanged)
                    {
                        _engine.RespondClipboardRead(request, text, generation);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
    }

    private static async Task<string?> ReadClipboardTextAsync(CancellationToken cancellationToken)
    {
        var content = Clipboard.GetContent();
        if (content is null || !content.Contains(StandardDataFormats.Text))
        {
            return null;
        }

        return await content.GetTextAsync().AsTask(cancellationToken);
    }

    private Task<T> RunOnUiAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested)
        {
            completion.TrySetCanceled(cancellationToken);
            return completion.Task;
        }

        var dispatcherQueue = Volatile.Read(ref _dispatcherQueue);
        if (dispatcherQueue is null)
        {
            completion.TrySetException(new InvalidOperationException("The terminal dispatcher is unavailable."));
            return completion.Task;
        }

        void Start()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
                return;
            }

            Task<T> task;
            try
            {
                task = action();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
                return;
            }

            task.GetAwaiter().OnCompleted(() =>
            {
                try
                {
                    completion.TrySetResult(task.GetAwaiter().GetResult());
                }
                catch (OperationCanceledException)
                {
                    completion.TrySetCanceled(cancellationToken);
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            });
        }

        if (dispatcherQueue.HasThreadAccess)
        {
            Start();
        }
        else if (!dispatcherQueue.TryEnqueue(Start))
        {
            completion.TrySetException(new InvalidOperationException("The terminal dispatcher rejected the clipboard request."));
        }

        return completion.Task;
    }

    private void TrackRead(Task task)
    {
        lock (_readTasksGate)
        {
            _readTasks.Add(task);
        }

        task.GetAwaiter().OnCompleted(() =>
        {
            lock (_readTasksGate)
            {
                _readTasks.Remove(task);
            }
        });
    }

    private CancellationToken GetReadToken()
    {
        lock (_readCancellationGate)
        {
            return _readCancellation.Token;
        }
    }

    private ClipboardReadPolicy CurrentReadPolicy => (ClipboardReadPolicy)Volatile.Read(ref _readPolicy);

    private void CancelReads()
    {
        CancellationTokenSource cancellation;
        lock (_readCancellationGate)
        {
            cancellation = ReplaceReadCancellationLocked();
        }

        cancellation.Cancel();
    }

    private CancellationTokenSource ReplaceReadCancellationLocked()
    {
        var cancellation = _readCancellation;
        _readCancellation = new CancellationTokenSource();
        return cancellation;
    }

    private static void SetClipboardText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception)
        {
        }
    }
}
