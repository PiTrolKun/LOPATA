using System.IO;
using System.IO.Pipes;
using AIHub.Models;
using Lopata.Island;

namespace AIHub.Services;

/// <summary>Per-user, per-installation instance. A dev checkout cannot take over the installed copy.</summary>
internal sealed class SingleApplicationInstance : IDisposable
{
    private const byte InspectorReportMarker = 7;
    private readonly Mutex _mutex;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _server;
    private readonly TaskCompletionSource<Func<ImageShellRequest, Task>> _imageHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Func<AudioShellRequest, Task>> _audioHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Func<VideoConverterRequest, Task>> _converterHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Func<VectorEditor.VectorFileRequest, Task>> _vectorHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Func<VideoEditor.VideoFileRequest, Task>> _videoHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Func<OfficeReader.ReaderFileRequest, Task>> _readerHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public event Action? OpenRequested;
    public event Action? InspectorReportRequested;
    private int _pendingOpen;
    private int _pendingInspectorReport;

    private SingleApplicationInstance(Mutex mutex, string pipe)
    { _mutex = mutex; _pipe = pipe; _server = ListenAsync(); }

    public static SingleApplicationInstance? Acquire(bool background, ImageShellRequest? imageRequest = null, AudioShellRequest? audioRequest = null, VectorEditor.VectorFileRequest? vectorRequest = null, VideoEditor.VideoFileRequest? videoRequest = null, OfficeReader.ReaderFileRequest? readerRequest = null, bool inspectorReport = false, VideoConverterRequest? converterRequest = null)
    {
        var name = IslandLink.InstallationName(AppContext.BaseDirectory);
        var mutex = new Mutex(true, @"Local\" + name, out var first);
        if (first)
        {
            OwnedProcessRegistry.Log("instance_acquired", "Application");
            return new(mutex, name);
        }
        mutex.Dispose();
        if (readerRequest is not null) SendReaderAsync(name, readerRequest).GetAwaiter().GetResult();
        else if (videoRequest is not null) SendVideoAsync(name, videoRequest).GetAwaiter().GetResult();
        else if (converterRequest is not null) SendConverterAsync(name, converterRequest).GetAwaiter().GetResult();
        else if (vectorRequest is not null)
        {
            SendVectorAsync(name, vectorRequest).GetAwaiter().GetResult();
        }
        else if (audioRequest is not null)
        {
            SendAudioAsync(name, audioRequest).GetAwaiter().GetResult();
        }
        else if (imageRequest is not null)
        {
            SendImageAsync(name, imageRequest).GetAwaiter().GetResult();
        }
        else if (!background || inspectorReport)
        {
            OwnedProcessRegistry.Log("instance_forward_begin", "Application");
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            pipe.WriteByte(inspectorReport ? InspectorReportMarker : (byte)1); pipe.Flush();
            OwnedProcessRegistry.Log("instance_forward_sent", "Application");
        }
        return null;
    }

    public void SetImageShellHandler(Func<ImageShellRequest, Task> handler)
        => _imageHandler.TrySetResult(handler);

    public void SetAudioShellHandler(Func<AudioShellRequest, Task> handler) => _audioHandler.TrySetResult(handler);
    public void SetVideoConverterHandler(Func<VideoConverterRequest, Task> handler) => _converterHandler.TrySetResult(handler);
    public void SetVectorHandler(Func<VectorEditor.VectorFileRequest, Task> handler) => _vectorHandler.TrySetResult(handler);
    public void SetVideoHandler(Func<VideoEditor.VideoFileRequest, Task> handler) => _videoHandler.TrySetResult(handler);
    public void SetReaderHandler(Func<OfficeReader.ReaderFileRequest, Task> handler) => _readerHandler.TrySetResult(handler);

    private static async Task SendReaderAsync(string name, OfficeReader.ReaderFileRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        await OfficeReader.ReaderFileProtocol.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
        var answer = new byte[1]; await pipe.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        if (answer[0] != ImageShellProtocol.Accepted) throw new IOException("Reader request was not accepted.");
    }

    private static async Task SendVideoAsync(string name, VideoEditor.VideoFileRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false); await VideoEditor.VideoFileProtocol.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
        var answer = new byte[1]; await pipe.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        if (answer[0] != ImageShellProtocol.Accepted) throw new IOException("Video project request was not accepted.");
    }

    private static async Task SendVectorAsync(string name, VectorEditor.VectorFileRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        await VectorEditor.VectorFileProtocol.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
        var answer = new byte[1]; await pipe.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        if (answer[0] != ImageShellProtocol.Accepted) throw new IOException("SVG request was not accepted.");
    }

    private static async Task SendAudioAsync(string name, AudioShellRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        await AudioShellProtocol.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
        var answer = new byte[1]; await pipe.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        if (answer[0] != ImageShellProtocol.Accepted) throw new IOException("Audio shell request was not accepted.");
    }

    private static async Task SendConverterAsync(string name, VideoConverterRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        await AudioShellProtocol.WriteMessageAsync(pipe, VideoConverterRequest.Marker, request.Validate(), timeout.Token).ConfigureAwait(false);
        var answer = new byte[1]; await pipe.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        if (answer[0] != ImageShellProtocol.Accepted) throw new IOException("Video converter request was not accepted.");
    }

    private static async Task SendImageAsync(string name, ImageShellRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        await ImageShellProtocol.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
        var answer = new byte[1];
        await pipe.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        if (answer[0] != ImageShellProtocol.Accepted)
            throw new IOException("The running application did not accept the image shell request.");
    }

    public void DeliverPendingOpen()
    { if (Interlocked.Exchange(ref _pendingOpen, 0) != 0) OpenRequested?.Invoke(); }

    public void DeliverPendingInspectorReport()
    { if (Interlocked.Exchange(ref _pendingInspectorReport, 0) != 0) InspectorReportRequested?.Invoke(); }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var request = new byte[1];
                using var read = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); read.CancelAfter(TimeSpan.FromSeconds(5));
                if (await pipe.ReadAsync(request, read.Token).ConfigureAwait(false) != 1) continue;
                if (request[0] == 1)
                {
                    OwnedProcessRegistry.Log("instance_open_received", "Application");
                    Interlocked.Exchange(ref _pendingOpen, 1);
                    if (OpenRequested is not null) DeliverPendingOpen();
                }
                else if (request[0] == InspectorReportMarker)
                {
                    Interlocked.Exchange(ref _pendingInspectorReport, 1);
                    if (InspectorReportRequested is not null) DeliverPendingInspectorReport();
                }
                else if (request[0] == ImageShellProtocol.RequestMarker)
                {
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var handler = await _imageHandler.Task.WaitAsync(read.Token).ConfigureAwait(false);
                    await ImageShellProtocol.ReceiveAsync(pipe, handler, read.Token).ConfigureAwait(false);
                }
                else if (request[0] == AudioShellProtocol.RequestMarker)
                {
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var handler = await _audioHandler.Task.WaitAsync(read.Token).ConfigureAwait(false);
                    await AudioShellProtocol.ReceiveAsync(pipe, handler, read.Token).ConfigureAwait(false);
                }
                else if (request[0] == VideoConverterRequest.Marker)
                {
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var handler = await _converterHandler.Task.WaitAsync(read.Token).ConfigureAwait(false);
                    await AudioShellProtocol.ReceiveMessageAsync<VideoConverterRequest>(pipe, item => handler(item.Validate()), read.Token).ConfigureAwait(false);
                }
                else if (request[0] == OfficeReader.ReaderFileProtocol.Marker)
                {
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var item = await OfficeReader.ReaderFileProtocol.ReadAsync(pipe, read.Token).ConfigureAwait(false);
                    var handler = await _readerHandler.Task.WaitAsync(read.Token).ConfigureAwait(false);
                    await handler(item).WaitAsync(read.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(new byte[] { ImageShellProtocol.Accepted }, read.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(read.Token).ConfigureAwait(false);
                }
                else if (request[0] == VideoEditor.VideoFileProtocol.Marker)
                {
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var item = await VideoEditor.VideoFileProtocol.ReadAsync(pipe, read.Token).ConfigureAwait(false);
                    var handler = await _videoHandler.Task.WaitAsync(read.Token).ConfigureAwait(false);
                    await handler(item).WaitAsync(read.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(new byte[] { ImageShellProtocol.Accepted }, read.Token).ConfigureAwait(false); await pipe.FlushAsync(read.Token).ConfigureAwait(false);
                }
                else if (request[0] == VectorEditor.VectorFileProtocol.Marker)
                {
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var item = await VectorEditor.VectorFileProtocol.ReadAsync(pipe, read.Token).ConfigureAwait(false);
                    var handler = await _vectorHandler.Task.WaitAsync(read.Token).ConfigureAwait(false);
                    await handler(item).WaitAsync(read.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(new byte[] { ImageShellProtocol.Accepted }, read.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(read.Token).ConfigureAwait(false);
                }
                else throw new InvalidDataException("Unknown application instance request.");
            }
            catch (OperationCanceledException)
            { if (!_stop.IsCancellationRequested) OwnedProcessRegistry.Log("instance_pipe_timeout", "Application"); }
            catch (Exception error)
            { OwnedProcessRegistry.Log("instance_pipe_failed", "Application", detail: error.GetType().Name); }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
        OwnedProcessRegistry.Log("instance_released", "Application");
    }
}
