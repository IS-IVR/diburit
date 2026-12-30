using System.Threading.Channels;
using Diburit.Core.Transfer;

namespace Diburit.Audio.Windows;

/// <summary>
/// End-to-end coordinator joining WASAPI PCM, the incremental 4-FSK modem, and the
/// reliable file-transfer session. It is hardware-agnostic at the protocol level,
/// but still requires working virtual audio endpoints and a verified call-audio route.
/// </summary>
public sealed class PhoneAudioFileTransferController : IAsyncDisposable
{
    private readonly PhoneAudioPcmTransport _transport;
    private readonly ReliableFileTransferSession _transferSession;
    private readonly Channel<ReceivedFileReceipt> _receivedFiles;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private CancellationTokenSource? _receiveCancellation;
    private Task? _receiveTask;
    private bool _started;
    private bool _stopped;
    private bool _disposed;
    private Exception? _lastReceiveError;
    private long _rejectedProtocolFrames;

    public PhoneAudioFileTransferController(
        WasapiPcmBridge pcmBridge,
        string destinationDirectory,
        int receivedFrameCapacity = 32,
        int receivedFileCapacity = 8)
    {
        ArgumentNullException.ThrowIfNull(pcmBridge);
        if (receivedFileCapacity is < 1 or > 256)
            throw new ArgumentOutOfRangeException(nameof(receivedFileCapacity));

        _transport = new PhoneAudioPcmTransport(pcmBridge, receivedFrameCapacity: receivedFrameCapacity);
        _transferSession = new ReliableFileTransferSession(
            SendProtocolFrameAsync,
            destinationDirectory);
        _receivedFiles = Channel.CreateBounded<ReceivedFileReceipt>(
            new BoundedChannelOptions(receivedFileCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });
    }

    public ChannelReader<ReceivedFileReceipt> ReceivedFiles => _receivedFiles.Reader;

    public bool IsRunning => _started && !_stopped && !_disposed;

    public long RejectedAudioFrames => _transport.RejectedFrameCount;

    public long RejectedProtocolFrames => Interlocked.Read(ref _rejectedProtocolFrames);

    public int BufferedAudioSamples => _transport.BufferedSampleCount;

    public Exception? LastReceiveError => Volatile.Read(ref _lastReceiveError);

    /// <summary>
    /// Starts the audio bridge and background receive pipeline. The selected playback
    /// endpoint must be paired with the communications microphone that the call app uses.
    /// No Windows default device is changed by this method.
    /// </summary>
    public async Task StartAsync(
        string injectionRenderEndpointId,
        string callRenderEndpointId,
        string? expectedCommunicationsCaptureEndpointId = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_started || _stopped)
            throw new InvalidOperationException("The file-transfer controller can only be started once.");

        await _transport.StartAsync(
            injectionRenderEndpointId,
            callRenderEndpointId,
            expectedCommunicationsCaptureEndpointId,
            cancellationToken).ConfigureAwait(false);

        _receiveCancellation = new CancellationTokenSource();
        _started = true;
        _receiveTask = ReceiveLoopAsync(_receiveCancellation.Token);
    }

    /// <summary>Sends a file and waits for per-frame acknowledgements and final SHA-256 completion.</summary>
    public async Task<TransferSendResult> SendFileAsync(
        ReadOnlyMemory<byte> content,
        string fileName,
        int chunkSizeBytes = FileTransferPacketizer.DefaultChunkSizeBytes,
        TimeSpan? acknowledgementTimeout = null,
        TimeSpan? completionTimeout = null,
        int maximumRetransmissions = 3,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsRunning)
            throw new InvalidOperationException("Start the file-transfer controller before sending a file.");

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetimeCancellation.Token);

        return await _transferSession.SendFileAsync(
            content,
            fileName,
            chunkSizeBytes,
            acknowledgementTimeout,
            completionTimeout,
            maximumRetransmissions,
            linkedCancellation.Token).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        if (_stopped)
            return;

        _stopped = true;
        _lifetimeCancellation.Cancel();
        _receiveCancellation?.Cancel();
        if (_receiveTask is not null)
        {
            try
            {
                await _receiveTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown.
            }
        }

        // Cancel outstanding sender waits before stopping the PCM channel so an
        // in-flight transfer cannot remain blocked on an ACK that will never arrive.
        await _transferSession.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        _receivedFiles.Writer.TryComplete(LastReceiveError);
        _receiveCancellation?.Dispose();
        _receiveCancellation = null;
        _lifetimeCancellation.Dispose();
        _started = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _transferSession.ReceiveAsync(
                _transport.ReceivedFrames.ReadAllAsync(cancellationToken),
                (receipt, token) => _receivedFiles.Writer.WriteAsync(receipt, token),
                exception =>
                {
                    // Recorded and skipped: one bad frame must not close the receiver.
                    Volatile.Write(ref _lastReceiveError, exception);
                    Interlocked.Increment(ref _rejectedProtocolFrames);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _lastReceiveError, exception);
            _receivedFiles.Writer.TryComplete(exception);
            return;
        }

        _receivedFiles.Writer.TryComplete();
    }

    private ValueTask SendProtocolFrameAsync(TransferFrame frame, CancellationToken cancellationToken) =>
        new(_transport.SendFrameAsync(frame, cancellationToken));

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
