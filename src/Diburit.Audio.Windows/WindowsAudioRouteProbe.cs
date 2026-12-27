using System.Runtime.InteropServices;
using Diburit.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Diburit.Audio.Windows;

/// <summary>
/// Performs a short, in-memory audio-route check by playing a low-level 1 kHz tone
/// to a selected render endpoint and measuring whether it reaches a selected capture
/// endpoint. It does not change Windows defaults or write a recording to disk.
/// </summary>
public sealed class WindowsAudioRouteProbe
{
    public const int SampleRateHz = 8_000;
    public const int ToneFrequencyHz = 1_000;
    public const int ToneDurationMilliseconds = 1_000;
    public const double ToneAmplitude = 0.12;
    public const double MinimumDetectedAmplitude = 0.015;

    private const int MaximumCaptureMilliseconds = 2_000;

    public async Task<WindowsAudioRouteProbeResult> RunAsync(
        string renderEndpointId,
        string captureEndpointId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(renderEndpointId))
            throw new ArgumentException("A render endpoint must be selected.", nameof(renderEndpointId));
        if (string.IsNullOrWhiteSpace(captureEndpointId))
            throw new ArgumentException("A capture endpoint must be selected.", nameof(captureEndpointId));

        cancellationToken.ThrowIfCancellationRequested();

        using var enumerator = new MMDeviceEnumerator();
        using var renderDevice = enumerator.GetDevice(renderEndpointId);
        using var captureDevice = enumerator.GetDevice(captureEndpointId);

        ValidateDevice(renderDevice, DataFlow.Render, nameof(renderEndpointId));
        ValidateDevice(captureDevice, DataFlow.Capture, nameof(captureEndpointId));

        var format = new WaveFormat(SampleRateHz, 16, 1);
        var capturedSamples = new List<short>(SampleRateHz * MaximumCaptureMilliseconds / 1_000);
        var captureLock = new object();
        var maximumSamples = SampleRateHz * MaximumCaptureMilliseconds / 1_000;

        var recorder = new WasapiRecorderBuilder()
            .WithDevice(captureDevice)
            .WithSharedMode()
            .WithFormat(format)
            .WithBufferLength(30)
            .WithMmcssThreadPriority("Audio")
            .Build();

        var playbackBuffer = new BufferedWaveProvider(format, TimeSpan.FromSeconds(2))
        {
            ReadFully = true,
            DiscardOnBufferOverflow = true
        };

        var player = new WasapiPlayerBuilder()
            .WithDevice(renderDevice)
            .WithSharedMode()
            .WithLatency(50)
            .WithCategory(AudioStreamCategory.Communications)
            .WithMmcssThreadPriority("Audio")
            .Build();

        void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
        {
            var samples = MemoryMarshal.Cast<byte, short>(buffer);
            lock (captureLock)
            {
                var remaining = maximumSamples - capturedSamples.Count;
                var count = Math.Min(samples.Length, remaining);
                for (var index = 0; index < count; index++)
                    capturedSamples.Add(samples[index]);
            }
        }

        var recorderStarted = false;
        var playerStarted = false;
        try
        {
            player.Init(playbackBuffer);
            recorder.DataAvailable += OnDataAvailable;
            recorder.StartRecording();
            recorderStarted = true;

            player.Play();
            playerStarted = true;

            // Let the selected capture endpoint settle before the test tone starts.
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);

            var tone = CreateTone();
            var toneBytes = MemoryMarshal.AsBytes(tone.AsSpan()).ToArray();
            playbackBuffer.AddSamples(toneBytes, 0, toneBytes.Length);

            await Task.Delay(ToneDurationMilliseconds + 300, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            recorder.DataAvailable -= OnDataAvailable;

            if (playerStarted)
            {
                try { player.Stop(); }
                catch { /* Continue releasing the capture endpoint. */ }
            }

            if (recorderStarted)
            {
                try { recorder.StopRecording(); }
                catch { /* The device may have been removed while the probe was running. */ }
            }

            try
            {
                await recorder.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await player.DisposeAsync().ConfigureAwait(false);
            }
        }

        short[] captured;
        lock (captureLock)
            captured = capturedSamples.ToArray();

        var analysis = AudioToneAnalyzer.Analyze(
            captured,
            SampleRateHz,
            ToneFrequencyHz,
            MinimumDetectedAmplitude);

        return new WindowsAudioRouteProbeResult(
            renderDevice.FriendlyName,
            captureDevice.FriendlyName,
            analysis,
            ToneDetected: analysis.ToneDetected);
    }

    private static void ValidateDevice(MMDevice device, DataFlow expectedFlow, string parameterName)
    {
        if (device.State != DeviceState.Active)
            throw new InvalidOperationException($"התקן השמע '{device.FriendlyName}' אינו פעיל.");

        if (device.DataFlow != expectedFlow)
        {
            throw new ArgumentException(
                expectedFlow == DataFlow.Render
                    ? "יש לבחור התקן השמעה (Render)."
                    : "יש לבחור התקן הקלטה (Capture).",
                parameterName);
        }
    }

    private static short[] CreateTone()
    {
        var count = SampleRateHz * ToneDurationMilliseconds / 1_000;
        var samples = new short[count];
        var fadeSamples = SampleRateHz / 50;
        var scale = ToneAmplitude * short.MaxValue;

        for (var index = 0; index < samples.Length; index++)
        {
            var fadeIn = Math.Min(1.0, index / (double)fadeSamples);
            var fadeOut = Math.Min(1.0, (samples.Length - 1 - index) / (double)fadeSamples);
            var envelope = Math.Clamp(Math.Min(fadeIn, fadeOut), 0, 1);
            var phase = 2.0 * Math.PI * ToneFrequencyHz * index / SampleRateHz;
            samples[index] = (short)Math.Round(Math.Sin(phase) * scale * envelope);
        }

        return samples;
    }
}

public sealed record WindowsAudioRouteProbeResult(
    string RenderEndpointName,
    string CaptureEndpointName,
    AudioToneAnalysis Analysis,
    bool ToneDetected);
