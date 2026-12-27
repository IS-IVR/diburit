using Diburit.Core.Transfer;

namespace Diburit.Core.Tests;

public sealed class PhoneAudio4FskTests
{
    [Fact]
    public void FourFskModulatorAndDemodulator_RoundTripDataFrameWithLeadingSilence()
    {
        var original = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            4,
            8,
            new byte[] { 0x00, 0x55, 0xAA, 0xFF, 0x12, 0x34, 0xC3 });

        var waveform = PhoneAudio4FskModulator.EncodeFrame(original);
        var input = new short[317 + waveform.Length + 120];
        waveform.CopyTo(input, 317);

        var decodedOk = PhoneAudio4FskDemodulator.TryDecodeFrame(
            input,
            out var decoded,
            out var consumedSamples,
            maximumSearchSamples: 1_000);

        Assert.True(decodedOk);
        Assert.NotNull(decoded);
        Assert.Equal(original.Type, decoded.Type);
        Assert.Equal(original.TransferId, decoded.TransferId);
        Assert.Equal(original.Sequence, decoded.Sequence);
        Assert.Equal(original.TotalPackets, decoded.TotalPackets);
        Assert.Equal(original.Payload, decoded.Payload);

        var trailingSamples = FourTonePhoneAudioModemProfile.SampleRateHz *
                              FourTonePhoneAudioModemProfile.DefaultTrailingSilenceMilliseconds / 1_000;
        Assert.Equal(waveform.Length - trailingSamples, consumedSamples);
    }

    [Fact]
    public void FourFskModulatorAndDemodulator_RoundTripWithLowLevelNoise()
    {
        var original = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            0,
            1,
            Enumerable.Range(0, 96).Select(index => (byte)(index * 37)).ToArray());

        var waveform = PhoneAudio4FskModulator.EncodeFrame(original);
        var random = new Random(42);
        for (var index = 0; index < waveform.Length; index++)
            waveform[index] = (short)Math.Clamp(waveform[index] + random.Next(-250, 251), short.MinValue, short.MaxValue);

        var decodedOk = PhoneAudio4FskDemodulator.TryDecodeFrame(
            waveform,
            out var decoded,
            out _,
            maximumSearchSamples: 0);

        Assert.True(decodedOk);
        Assert.NotNull(decoded);
        Assert.Equal(original.Payload, decoded.Payload);
    }

    [Fact]
    public void FourFskDemodulator_ReturnsFalseWhenNoPreambleExists()
    {
        var silence = new short[FourTonePhoneAudioModemProfile.SampleRateHz];
        var decodedOk = PhoneAudio4FskDemodulator.TryDecodeFrame(silence, out var decoded, out var consumed);

        Assert.False(decodedOk);
        Assert.Null(decoded);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void FourFskDemodulator_RejectsPayloadCorruptionThroughFrameCrc()
    {
        var original = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            0,
            1,
            new byte[] { 0xFF });

        var waveform = PhoneAudio4FskModulator.EncodeFrame(original);
        var firstPayloadSymbol =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 +
            8 +
            8 +
            (TransferFrameCodec.HeaderLength * 4);

        var start = firstPayloadSymbol * FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        Array.Clear(waveform, start, FourTonePhoneAudioModemProfile.SamplesPerSymbol);

        Assert.Throws<InvalidDataException>(() =>
            PhoneAudio4FskDemodulator.TryDecodeFrame(
                waveform,
                out _,
                out _,
                maximumSearchSamples: 0));
    }

    [Fact]
    public void FourFskUsesFewerSamplesThanBinaryFskForSameFrame()
    {
        var frame = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            0,
            1,
            new byte[128]);

        var binarySamples = PhoneAudioFskModulator.EncodeFrame(frame);
        var fourToneSamples = PhoneAudio4FskModulator.EncodeFrame(frame);

        Assert.True(fourToneSamples.Length < binarySamples.Length * 0.6);
    }
}
