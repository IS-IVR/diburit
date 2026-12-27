using Diburit.Core.Audio;

namespace Diburit.Core.Tests;

public sealed class AudioToneAnalyzerTests
{
    [Fact]
    public void Analyze_DetectsToneWithArbitraryPhaseAndLowNoise()
    {
        const int sampleRate = 8_000;
        const int frequency = 1_000;
        var random = new Random(42);
        var samples = new short[sampleRate];

        for (var index = 0; index < samples.Length; index++)
        {
            var signal = 0.12 * Math.Sin(2 * Math.PI * frequency * index / sampleRate + 0.73);
            var noise = random.NextDouble() * 0.002 - 0.001;
            samples[index] = (short)Math.Round((signal + noise) * short.MaxValue);
        }

        var result = AudioToneAnalyzer.Analyze(samples, sampleRate, frequency);

        Assert.True(result.ToneDetected);
        Assert.InRange(result.ToneAmplitude, 0.115, 0.125);
        Assert.InRange(result.RmsLevel, 0.08, 0.10);
        Assert.Equal(samples.Length, result.SampleCount);
    }

    [Fact]
    public void Analyze_DoesNotDetectSilence()
    {
        var result = AudioToneAnalyzer.Analyze(new short[8_000], 8_000, 1_000);

        Assert.False(result.ToneDetected);
        Assert.Equal(0, result.RmsLevel);
        Assert.Equal(0, result.ToneAmplitude);
        Assert.Equal(-120, result.ToneLevelDbfs);
    }

    [Fact]
    public void Analyze_DoesNotMistakeUnrelatedToneForTestTone()
    {
        const int sampleRate = 8_000;
        var samples = new short[sampleRate];
        for (var index = 0; index < samples.Length; index++)
        {
            var signal = 0.2 * Math.Sin(2 * Math.PI * 600 * index / sampleRate);
            samples[index] = (short)Math.Round(signal * short.MaxValue);
        }

        var result = AudioToneAnalyzer.Analyze(samples, sampleRate, 1_000);

        Assert.False(result.ToneDetected);
    }

    [Fact]
    public void Analyze_RejectsInvalidSignalParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioToneAnalyzer.Analyze(new short[100], 7_999, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioToneAnalyzer.Analyze(new short[100], 8_000, 4_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioToneAnalyzer.Analyze(new short[100], 8_000, 1_000, 1.1));
    }
}
