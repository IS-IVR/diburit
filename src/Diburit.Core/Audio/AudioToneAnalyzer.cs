namespace Diburit.Core.Audio;

/// <summary>
/// Measures a captured PCM signal and estimates the amplitude of one known test tone.
/// This helper has no audio-device dependency and can be tested without Windows hardware.
/// </summary>
public static class AudioToneAnalyzer
{
    public static AudioToneAnalysis Analyze(
        ReadOnlySpan<short> samples,
        int sampleRateHz,
        int toneFrequencyHz,
        double minimumToneAmplitude = 0.015)
    {
        if (sampleRateHz < 8_000 || sampleRateHz > 192_000)
            throw new ArgumentOutOfRangeException(nameof(sampleRateHz));

        if (toneFrequencyHz <= 0 || toneFrequencyHz >= sampleRateHz / 2)
            throw new ArgumentOutOfRangeException(nameof(toneFrequencyHz));

        if (minimumToneAmplitude is < 0 or > 1 || double.IsNaN(minimumToneAmplitude))
            throw new ArgumentOutOfRangeException(nameof(minimumToneAmplitude));

        if (samples.IsEmpty)
            return new AudioToneAnalysis(0, 0, 0, 0, -120, false);

        double mean = 0;
        foreach (var sample in samples)
            mean += sample;
        mean /= samples.Length;

        double sumSquares = 0;
        double peak = 0;
        double inPhase = 0;
        double quadrature = 0;
        var phaseStep = 2.0 * Math.PI * toneFrequencyHz / sampleRateHz;

        for (var index = 0; index < samples.Length; index++)
        {
            var centered = samples[index] - mean;
            var absolute = Math.Abs((double)samples[index]);
            if (absolute > peak)
                peak = absolute;

            sumSquares += centered * centered;
            var phase = phaseStep * index;
            inPhase += centered * Math.Cos(phase);
            quadrature += centered * Math.Sin(phase);
        }

        var rms = Math.Sqrt(sumSquares / samples.Length) / 32_768.0;
        var peakNormalized = peak / 32_768.0;
        var toneAmplitude =
            (2.0 * Math.Sqrt(inPhase * inPhase + quadrature * quadrature) / samples.Length) /
            32_768.0;
        var toneDbfs = toneAmplitude > 0
            ? 20.0 * Math.Log10(toneAmplitude)
            : -120.0;

        return new AudioToneAnalysis(
            samples.Length,
            rms,
            peakNormalized,
            toneAmplitude,
            Math.Max(-120.0, toneDbfs),
            toneAmplitude >= minimumToneAmplitude);
    }
}

public sealed record AudioToneAnalysis(
    int SampleCount,
    double RmsLevel,
    double PeakLevel,
    double ToneAmplitude,
    double ToneLevelDbfs,
    bool ToneDetected);
