using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Diburit.Core.Transfer;

namespace Diburit.Audio.Windows;

/// <summary>
/// Bridges PCM between a virtual render endpoint (paired with a virtual microphone)
/// and loopback capture from the PC's local-call render endpoint.
///
/// This class does not create a Bluetooth HFP call or select the microphone used by
/// Windows Calls. The expected communications capture endpoint is checked only;
/// Windows default-device routing remains under user control.
/// </summary>
public sealed class WasapiPcmBridge : IAsyncDisposable
{
    private static readonly TimeSpan PlaybackQueueDuration = TimeSpan.FromSeconds(2);

    private readonly WaveFormat _format;
    private readonly Channel<PcmAudioBlock> _incoming;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _injectionRenderDevice;
    private MMDevice? _callRenderDevice;
    private WasapiPlayer? _player;
    private WasapiRecorder? _recorder;
    private BufferedWaveProvider? _playbackBuffer;

    private long _droppedCaptureBytes;
    private Exception? _lastCaptureError;
    private Exception? _lastPlaybackError;
    private bool _started;
    private bool _hasStarted;
    private bool _stopping;
    private bool _disposed;

    public WasapiPcmBridge(
        WaveFormat? format = null,
        int captureQueueCapacity = 64)
    {
        _format = format ?? new WaveFormat(
            PhoneAudioModemProfile.SampleRateHz,
            16,
            1);

        if (_format.Encoding != WaveFormatEncoding.Pcm ||
            _format.BitsPerSample != 16 ||
            _format.Channels != 1)
        {
            throw new ArgumentException(
                "The modem audio bridge currently requires mono signed 16-bit PCM.",
                nameof(format));
        }

        if (_format.SampleRate < 4_000 || _format.SampleRate > 48_000)
            throw new ArgumentOutOfRangeException(nameof(format), "PCM sample rate is outside the supported range.");

        if (captureQueueCapacity is < 4 or > 1_024)
            throw new ArgumentOutOfRangeException(nameof(captureQueueCapacity));

        _incoming = Channel.CreateBounded<PcmAudioBlock>(
            new BoundedChannelOptions(captureQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });
    }

    public WaveFormat Format => _format;

    public bool IsRunning => _started && !_disposed;

    public string? DefaultCommunicationsCaptureEndpointId { get; private set; }

    public string? DefaultCommunicationsCaptureEndpointName { get; private set; }

    public long DroppedCaptureBytes => Interlocked.Read(ref _droppedCaptureBytes);

    public long PlaybackUnderrunSilenceBytes => _playbackBuffer?.UnderrunSilenceBytes ?? 0;

    public long PlaybackDiscardedBytes => _playbackBuffer?.DiscardedBytes ?? 0;

    public Exception? LastCaptureError => Volatile.Read(ref _lastCaptureError);

    public Exception? LastPlaybackError => Volatile.Read(ref _lastPlaybackError);

    public ChannelReader<PcmAudioBlock> IncomingPcm => _incoming.Reader;

    /// <summary>
    /// Opens the selected virtual render endpoint for modem transmission and captures
    /// loopback audio from the selected local-call render endpoint.
    ///
    /// If expectedCommunicationsCaptureEndpointId is supplied, startup fails unless
    /// that endpoint is currently the Windows default communications microphone.
    /// The method never changes system audio defaults. A bridge instance is single-use.
    /// </summary>
    public async Task StartAsync(
        string injectionRenderEndpointId,
        string callRenderEndpointId,
        string? expectedCommunicationsCaptureEndpointId = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (_hasStarted)
            throw new InvalidOperationException("A PCM bridge instance can only be started once.");

        if (string.IsNullOrWhiteSpace(injectionRenderEndpointId))
            throw new ArgumentException("A virtual render endpoint ID is required.", nameof(injectionRenderEndpointId));

        if (string.IsNullOrWhiteSpace(callRenderEndpointId))
            throw new ArgumentException("A call render endpoint ID is required.", nameof(callRenderEndpointId));

        cancellationToken.ThrowIfCancellationRequested();
        _hasStarted = true;

        try
        {
            _enumerator = new MMDeviceEnumerator();
            _injectionRenderDevice = _enumerator.GetDevice(injectionRenderEndpointId);
            _callRenderDevice = _enumerator.GetDevice(callRenderEndpointId);

            ValidateRenderEndpoint(_injectionRenderDevice, nameof(injectionRenderEndpointId));
            ValidateRenderEndpoint(_callRenderDevice, nameof(callRenderEndpointId));

            using (var defaultCapture = _enumerator.GetDefaultAudioEndpoint(
                       DataFlow.Capture,
                       Role.Communications))
            {
                DefaultCommunicationsCaptureEndpointId = defaultCapture.ID;
                DefaultCommunicationsCaptureEndpointName = defaultCapture.FriendlyName;

                if (!string.IsNullOrWhiteSpace(expectedCommunicationsCaptureEndpointId) &&
                    !string.Equals(
                        expectedCommunicationsCaptureEndpointId,
                        defaultCapture.ID,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "The selected virtual microphone is not the current Windows default communications input. " +
                        "Change the default communications microphone in Windows Sound settings, then start the bridge again.");
                }
            }

            _playbackBuffer = new BufferedWaveProvider(_format, PlaybackQueueDuration)
            {
                ReadFully = true,
                DiscardOnBufferOverflow = false
            };

            _player = new WasapiPlayerBuilder()
                .WithDevice(_injectionRenderDevice)
                .WithSharedMode()
                .WithLatency(50)
                .WithCategory(AudioStreamCategory.Communications)
                .WithMmcssThreadPriority("Audio")
                .Build();

            _player.Init(_playbackBuffer);
            _player.Play();
            _player.PlaybackStopped += OnPlaybackStopped;

            _recorder = new WasapiRecorderBuilder()
                .WithDevice(_callRenderDevice)
                .WithLoopbackCapture()
                .WithSharedMode()
                .WithFormat(_format)
                .WithBufferLength(40)
                .WithMmcssThreadPriority("Audio")
                .Build();

            _recorder.DataAvailable += OnCaptureDataAvailable;
            _recorder.RecordingStopped += OnCaptureStopped;
            _recorder.StartRecording();

            _started = true;
        }
        catch
        {
            _stopping = true;
            await DisposeResourcesAsync().ConfigureAwait(false);
            _incoming.Writer.TryComplete();
            throw;
        }
    }

    /// <summary>
    /// Queues PCM for playback to the virtual render endpoint. Back-pressure is applied
    /// when the bounded two-second playback buffer is full.
    /// </summary>
    public async ValueTask WritePcmAsync(
        ReadOnlyMemory<byte> pcm,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (!_started || _stopping || _player is null || _playbackBuffer is null)
            throw new InvalidOperationException("Start the PCM bridge before writing audio.");

        if (pcm.Length % _format.BlockAlign != 0)
            throw new ArgumentException("PCM data length must be aligned to the sample frame size.", nameof(pcm));

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_started || _stopping || _disposed || _player is null || _playbackBuffer is null)
                throw new InvalidOperationException("The PCM bridge is stopping.");

            var offset = 0;

            while (offset < pcm.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (_stopping || !_started || _disposed)
                    throw new InvalidOperationException("The PCM bridge is stopping.");

                if (_player.PlaybackState != PlaybackState.Playing)
                {
                    throw new IOException(
                        "WASAPI playback stopped before the PCM buffer was drained.",
                        LastPlaybackError);
                }

                var freeBytes = _playbackBuffer.BufferLength - _playbackBuffer.BufferedBytes;
                freeBytes -= freeBytes % _format.BlockAlign;

                if (freeBytes <= 0)
                {
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var bytesToWrite = Math.Min(freeBytes, pcm.Length - offset);
                bytesToWrite -= bytesToWrite % _format.BlockAlign;

                if (bytesToWrite <= 0)
                {
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _playbackBuffer.AddSamples(pcm.Span.Slice(offset, bytesToWrite));
                offset += bytesToWrite;
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask StopAsync()
    {
        if (_disposed)
            return;

        _stopping = true;
        _started = false;

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeResourcesAsync().ConfigureAwait(false);
            _incoming.Writer.TryComplete();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stopping = true;
        _started = false;

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeResourcesAsync().ConfigureAwait(false);
            _incoming.Writer.TryComplete();
        }
        finally
        {
            _writeLock.Release();
            _writeLock.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private async ValueTask DisposeResourcesAsync()
    {
        var recorder = _recorder;
        _recorder = null;

        if (recorder is not null)
        {
            recorder.DataAvailable -= OnCaptureDataAvailable;
            recorder.RecordingStopped -= OnCaptureStopped;

            try
            {
                recorder.StopRecording();
            }
            catch
            {
                // The endpoint may already have been removed by Windows.
            }

            try
            {
                await recorder.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Continue disposing the other endpoint even if capture teardown fails.
            }
        }

        var player = _player;
        _player = null;

        if (player is not null)
        {
            player.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                await player.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Continue releasing device handles if playback teardown fails.
            }
        }

        _playbackBuffer = null;

        _callRenderDevice?.Dispose();
        _callRenderDevice = null;

        _injectionRenderDevice?.Dispose();
        _injectionRenderDevice = null;

        _enumerator?.Dispose();
        _enumerator = null;
    }

    private void OnCaptureDataAvailable(
        ReadOnlySpan<byte> buffer,
        AudioClientBufferFlags flags,
        long devicePosition,
        long qpcPosition)
    {
        if (buffer.IsEmpty)
            return;

        if (buffer.Length % _format.BlockAlign != 0)
        {
            Interlocked.Add(ref _droppedCaptureBytes, buffer.Length);
            return;
        }

        var block = new PcmAudioBlock(
            buffer.ToArray(),
            flags,
            devicePosition,
            qpcPosition);

        if (!_incoming.Writer.TryWrite(block))
            Interlocked.Add(ref _droppedCaptureBytes, buffer.Length);
    }

    private void OnCaptureStopped(object? sender, StoppedEventArgs args)
    {
        if (args.Exception is not null)
        {
            Volatile.Write(ref _lastCaptureError, args.Exception);
            _incoming.Writer.TryComplete(args.Exception);
        }
        else if (!_stopping)
        {
            _incoming.Writer.TryComplete(
                new IOException("WASAPI loopback capture stopped unexpectedly."));
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
    {
        if (args.Exception is not null)
            Volatile.Write(ref _lastPlaybackError, args.Exception);
    }

    private static void ValidateRenderEndpoint(MMDevice device, string parameterName)
    {
        if (device.State != DeviceState.Active)
            throw new InvalidOperationException($"Audio endpoint '{device.FriendlyName}' is not active.");

        if (device.DataFlow != DataFlow.Render)
            throw new ArgumentException(
                $"Audio endpoint '{device.FriendlyName}' is not a render/output endpoint.",
                parameterName);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}

/// <summary>
/// One bounded block of PCM captured from the call render endpoint.
/// The bytes are copied out of the WASAPI callback before this object is queued.
/// </summary>
public sealed record PcmAudioBlock(
    byte[] Data,
    AudioClientBufferFlags Flags,
    long DevicePosition,
    long QpcPosition);
