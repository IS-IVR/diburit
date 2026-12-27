using System.Runtime.InteropServices;
using System.Threading.Channels;
using Diburit.Core.Transfer;
using NAudio.Wave;

namespace Diburit.Audio.Windows;

/// <summary>
/// Connects the incremental 4-FSK modem to the WASAPI PCM bridge. Captured loopback
/// blocks are decoded continuously, while outbound frames are written in bounded
/// PCM chunks to the user-selected virtual render endpoint.
/// </summary>
public sealed class PhoneAudioPcmTransport : IAsyncDisposable
{
    private const int PlaybackChunkBytes = 4_096;

    private readonly WasapiPcmBridge _bridge;
    private readonly PhoneAudio4FskStreamDecoder _decoder;
    private readonly Channel<TransferFrame> _receivedFrames;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private bool _started;
    private bool _stopped;
    private bool _disposed;
    private Exception? _lastCaptureError;

    public PhoneAudioPcmTransport(
        WasapiPcmBridge bridge,
        PhoneAudio4FskStreamDecoder? decoder = null,
        int receivedFrameCapacity = 32)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _decoder = decoder ?? new PhoneAudio4FskStreamDecoder();

        if (_bridge.Format.Encoding != WaveFormatEncoding.Pcm ||
            _bridge.Format.SampleRate != FourTonePhoneAudioModemProfile.SampleRateHz ||
            _bridge.Format.BitsPerSample != 16 ||
            _bridge.Format.Channels != 1)
        {
            throw new ArgumentException(
                "The 4-FSK transport requires mono 16-bit PCM at 8,000 samples per second.",
                nameof(bridge));
        }

        if (receivedFrameCapacity is < 1 or > 1_024)
            throw new ArgumentOutOfRangeException(nameof(receivedFrameCapacity));

        _receivedFrames = Channel.CreateBounded<TransferFrame>(
            new BoundedChannelOptions(receivedFrameCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });
    }

    public ChannelReader<TransferFrame> ReceivedFrames => _receivedFrames.Reader;

    public bool IsRunning => _started && !_stopped && !_disposed;

    public long RejectedFrameCount => _decoder.RejectedFrameCount;

    public int BufferedSampleCount => _decoder.BufferedSampleCount;

    public Exception? LastCaptureError => Volatile.Read(ref _lastCaptureError);

    public async Task StartAsync(
        string injectionRenderEndpointId,
        string callRenderEndpointId,
        string? expectedCommunicationsCaptureEndpointId = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_started || _stopped)
            throw new InvalidOperationException("The PCM transport can only be started once.");

        await _bridge.StartAsync(
            injectionRenderEndpointId,
            callRenderEndpointId,
            expectedCommunicationsCaptureEndpointId,
            cancellationToken).ConfigureAwait(false);

        _captureCancellation = new CancellationTokenSource();
        _started = true;
        _captureTask = CaptureLoopAsync(_captureCancellation.Token);
    }

    /// <summary>Encodes and sends one protocol frame through the selected virtual audio endpoint.</summary>
    public async Task SendFrameAsync(
        TransferFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();
        if (!IsRunning)
            throw new InvalidOperationException("Start the PCM transport before sending a frame.");

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var samples = PhoneAudio4FskModulator.EncodeFrame(frame);
            var bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();

            for (var offset = 0; offset < bytes.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(PlaybackChunkBytes, bytes.Length - offset);
                count -= count % _bridge.Format.BlockAlign;
                if (count <= 0)
                    throw new InvalidOperationException("PCM playback chunk is not aligned to the audio frame size.");

                await _bridge.WritePcmAsync(
                    bytes.AsMemory(offset, count),
                    cancellationToken).ConfigureAwait(false);
                offset += count;
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task SendTransferAsync(
        PreparedTransfer transfer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        foreach (var frame in transfer.Frames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendFrameAsync(frame, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StopAsync()
    {
        if (_stopped)
            return;

        _stopped = true;
        _captureCancellation?.Cancel();

        if (_captureTask is not null)
        {
            try
            {
                await _captureTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when StopAsync cancels the capture loop.
            }
        }

        await _bridge.DisposeAsync().ConfigureAwait(false);
        _receivedFrames.Writer.TryComplete();
        _captureCancellation?.Dispose();
        _captureCancellation = null;
        _started = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _sendLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var block in _bridge.IncomingPcm.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (block.Data.Length % sizeof(short) != 0)
                    throw new InvalidDataException("WASAPI returned a PCM block with an incomplete sample.");

                var samples = MemoryMarshal.Cast<byte, short>(block.Data.AsSpan());
                var frames = _decoder.Append(samples);
                foreach (var frame in frames)
                    await _receivedFrames.Writer.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _lastCaptureError, exception);
            _receivedFrames.Writer.TryComplete(exception);
            return;
        }

        _receivedFrames.Writer.TryComplete();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
