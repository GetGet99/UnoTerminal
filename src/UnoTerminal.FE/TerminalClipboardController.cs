using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Dispatching;
using SkiaSharp;
using UnoTerminal.FE.Engine;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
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
    private Func<byte[], CancellationToken, Task<string?>>? _imageFilePasteCallback;

    public TerminalClipboardController(TerminalEngine engine, DispatcherQueue? dispatcherQueue)
    {
        _engine = engine;
        _dispatcherQueue = dispatcherQueue;
    }

    public Func<byte[], CancellationToken, Task<string?>>? ImageFilePasteCallback
    {
        get => Volatile.Read(ref _imageFilePasteCallback);
        set => Volatile.Write(ref _imageFilePasteCallback, value);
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
            if (content is null)
            {
                return;
            }

            string? text = null;
            if (content.Contains(StandardDataFormats.Text))
            {
                text = await content.GetTextAsync().AsTask(cancellationToken);
            }

            var imageFilePasteCallback = ImageFilePasteCallback;
            if (string.IsNullOrEmpty(text) && imageFilePasteCallback is not null)
            {
                text = await PasteImagePathAsync(content, imageFilePasteCallback, cancellationToken);
            }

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

    private static async Task<string?> PasteImagePathAsync(
        DataPackageView content,
        Func<byte[], CancellationToken, Task<string?>> imageFilePasteCallback,
        CancellationToken cancellationToken)
    {
        var png = await ReadClipboardPngAsync(content, cancellationToken);
        if (png is null)
        {
            return null;
        }

        return await imageFilePasteCallback(png, cancellationToken);
    }

    private static async Task<byte[]?> ReadClipboardPngAsync(DataPackageView content, CancellationToken cancellationToken)
    {
        foreach (var mimeType in new[] { "image/png", "image/jpeg" })
        {
            if (!content.Contains(mimeType))
            {
                continue;
            }

            var raw = await content.GetDataAsync(mimeType).AsTask(cancellationToken);
            var bytes = await ToBytesAsync(raw, cancellationToken);
            var png = bytes is null ? null : ConvertImageBytes(bytes, "image/png");
            if (png is not null)
            {
                return png;
            }
        }

        if (content.Contains(StandardDataFormats.Bitmap))
        {
            var reference = await content.GetBitmapAsync().AsTask(cancellationToken);
            var bytes = await ReadStreamReferenceAsync(reference, cancellationToken);
            if (bytes is not null)
            {
                return ConvertImageBytes(bytes, "image/png");
            }
        }

        return null;
    }

    private async Task ResolveClipboardReadAsync(
        TerminalEvents.ClipboardReadEventArgs request,
        long generation,
        ClipboardReadPolicy policy,
        Func<TerminalClipboardReadRequest, CancellationToken, Task<bool>>? consentCallback,
        CancellationToken cancellationToken)
    {
        byte[]? data = null;
        try
        {
            if (!cancellationToken.IsCancellationRequested && policy == CurrentReadPolicy)
            {
                var allowed = policy != ClipboardReadPolicy.Callback;
                if (policy == ClipboardReadPolicy.Callback)
                {
                    allowed = await RunOnUiAsync(
                        () => consentCallback!(new TerminalClipboardReadRequest(request.Target, request.MimeType), cancellationToken)
                            ?? Task.FromResult(false),
                        cancellationToken);
                }

                if (allowed
                    && !cancellationToken.IsCancellationRequested
                    && CurrentReadPolicy != ClipboardReadPolicy.Never)
                {
                    data = await RunOnUiAsync(() => ReadClipboardBytesAsync(request.MimeType, cancellationToken), cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }

        lock (_readCancellationGate)
        {
            var callbackUnchanged = policy != ClipboardReadPolicy.Callback
                || ReferenceEquals(consentCallback, ConsentCallback);
            if (cancellationToken.IsCancellationRequested
                || policy != CurrentReadPolicy
                || !callbackUnchanged)
            {
                data = null;
            }

            _engine.RespondClipboardRead(request, data, generation);
        }
    }

    private static async Task<byte[]?> ReadClipboardBytesAsync(string mimeType, CancellationToken cancellationToken)
    {
        var content = Clipboard.GetContent();
        if (content is null)
        {
            return null;
        }

        if (mimeType is "text/plain" or ".")
        {
            if (!content.Contains(StandardDataFormats.Text))
            {
                return null;
            }

            var text = await content.GetTextAsync().AsTask(cancellationToken);
            return text is null ? null : Encoding.UTF8.GetBytes(text);
        }

        if (mimeType == "text/html" && content.Contains(StandardDataFormats.Html))
        {
            var html = await content.GetHtmlFormatAsync().AsTask(cancellationToken);
            return html is null ? null : Encoding.UTF8.GetBytes(html);
        }

        if (content.Contains(mimeType))
        {
            var raw = await content.GetDataAsync(mimeType).AsTask(cancellationToken);
            return await ToBytesAsync(raw, cancellationToken);
        }

        if (mimeType.StartsWith("image/", StringComparison.Ordinal)
            && content.Contains(StandardDataFormats.Bitmap))
        {
            var reference = await content.GetBitmapAsync().AsTask(cancellationToken);
            var bytes = await ReadStreamReferenceAsync(reference, cancellationToken);
            return bytes is null ? null : ConvertImageBytes(bytes, mimeType);
        }

        return null;
    }

    private static async Task<byte[]?> ToBytesAsync(object? data, CancellationToken cancellationToken)
    {
        return data switch
        {
            null => null,
            byte[] bytes => bytes,
            string text => Encoding.UTF8.GetBytes(text),
            RandomAccessStreamReference reference => await ReadStreamReferenceAsync(reference, cancellationToken),
            Stream stream => await ReadAllAsync(stream, cancellationToken),
            _ => null,
        };
    }

    private static async Task<byte[]?> ReadStreamReferenceAsync(RandomAccessStreamReference? reference, CancellationToken cancellationToken)
    {
        if (reference is null)
        {
            return null;
        }

        var stream = await reference.OpenReadAsync().AsTask(cancellationToken);
        return await ReadAllAsync(stream.AsStream(), cancellationToken);
    }

    private static async Task<byte[]?> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, cancellationToken);
        return copy.ToArray();
    }

    private static byte[]? ConvertImageBytes(byte[] bytes, string mimeType)
    {
        if (SniffImageMimeType(bytes) == mimeType)
        {
            return bytes;
        }

        try
        {
            var format = mimeType switch
            {
                "image/png" => SKEncodedImageFormat.Png,
                "image/jpeg" => SKEncodedImageFormat.Jpeg,
                "image/webp" => SKEncodedImageFormat.Webp,
                "image/bmp" or "image/x-ms-bmp" => SKEncodedImageFormat.Bmp,
                "image/gif" => SKEncodedImageFormat.Gif,
                _ => (SKEncodedImageFormat?)null,
            };
            if (format is null)
            {
                return null;
            }

            using var bitmap = SKBitmap.Decode(bytes);
            if (bitmap is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(format.Value, 100);
            return data?.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? SniffImageMimeType(byte[] bytes)
    {
        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 6
            && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'8')
        {
            return "image/gif";
        }

        if (bytes.Length >= 12
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return "image/webp";
        }

        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            return "image/bmp";
        }

        return null;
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
