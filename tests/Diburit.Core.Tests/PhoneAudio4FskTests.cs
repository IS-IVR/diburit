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


public sealed class PhoneAudio4FskStreamDecoderTests
{
    [Fact]
    public void StreamDecoder_HandlesIrregularPcmBlocksAndLeadingNoise()
    {
        var original = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            2,
            5,
            Enumerable.Range(0, 73).Select(index => (byte)(index * 19)).ToArray());

        var waveform = PhoneAudio4FskModulator.EncodeFrame(original);
        var input = new short[431 + waveform.Length + 97];
        var noise = new Random(7);
        for (var index = 0; index < 431; index++)
            input[index] = (short)noise.Next(-20, 21);
        waveform.CopyTo(input, 431);

        var decoder = new PhoneAudio4FskStreamDecoder();
        var decoded = new List<TransferFrame>();
        var sizes = new[] { 1, 37, 113, 521, 97, 256, 19 };
        var offset = 0;
        var blockIndex = 0;

        while (offset < input.Length)
        {
            var count = Math.Min(sizes[blockIndex++ % sizes.Length], input.Length - offset);
            decoded.AddRange(decoder.Append(input.AsSpan(offset, count)));
            offset += count;
        }

        var result = Assert.Single(decoded);
        Assert.Equal(original.TransferId, result.TransferId);
        Assert.Equal(original.Sequence, result.Sequence);
        Assert.Equal(original.Payload, result.Payload);
        Assert.Equal(0, decoder.RejectedFrameCount);
    }

    [Fact]
    public void StreamDecoder_DecodesSeveralFramesFromOnePcmBlock()
    {
        var first = CreateFrame(0, 3, 32, 11);
        var second = CreateFrame(1, 3, 64, 29);
        var third = CreateFrame(2, 3, 17, 47);
        var firstPcm = PhoneAudio4FskModulator.EncodeFrame(first);
        var secondPcm = PhoneAudio4FskModulator.EncodeFrame(second);
        var thirdPcm = PhoneAudio4FskModulator.EncodeFrame(third);
        var combined = new short[firstPcm.Length + secondPcm.Length + thirdPcm.Length];
        firstPcm.CopyTo(combined, 0);
        secondPcm.CopyTo(combined, firstPcm.Length);
        thirdPcm.CopyTo(combined, firstPcm.Length + secondPcm.Length);

        var decoder = new PhoneAudio4FskStreamDecoder();
        var decoded = decoder.Append(combined);

        Assert.Equal(3, decoded.Count);
        Assert.Equal(first.Payload, decoded[0].Payload);
        Assert.Equal(second.Payload, decoded[1].Payload);
        Assert.Equal(third.Payload, decoded[2].Payload);
        Assert.InRange(decoder.BufferedSampleCount, 0, FourTonePhoneAudioModemProfile.PreambleSymbolCount * FourTonePhoneAudioModemProfile.SamplesPerSymbol - 1);
    }

    [Fact]
    public void StreamDecoder_RejectsDamagedFrameAndRecoversTheNextFrame()
    {
        var damaged = PhoneAudio4FskModulator.EncodeFrame(CreateFrame(0, 2, 32, 3));
        var validFrame = CreateFrame(1, 2, 48, 9);
        var valid = PhoneAudio4FskModulator.EncodeFrame(validFrame);
        var firstPayloadSymbol =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 + 8 + 8 + (TransferFrameCodec.HeaderLength * 4);
        var corruptOffset = firstPayloadSymbol * FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        Array.Clear(damaged, corruptOffset, FourTonePhoneAudioModemProfile.SamplesPerSymbol);

        var combined = new short[damaged.Length + valid.Length];
        damaged.CopyTo(combined, 0);
        valid.CopyTo(combined, damaged.Length);

        var decoder = new PhoneAudio4FskStreamDecoder();
        var decoded = decoder.Append(combined);

        var result = Assert.Single(decoded);
        Assert.Equal(validFrame.TransferId, result.TransferId);
        Assert.Equal(validFrame.Payload, result.Payload);
        Assert.Equal(1, decoder.RejectedFrameCount);
    }

    [Fact]
    public void StreamDecoder_ResetClearsPartialFrameState()
    {
        var waveform = PhoneAudio4FskModulator.EncodeFrame(CreateFrame(0, 1, 20, 5));
        var decoder = new PhoneAudio4FskStreamDecoder();
        decoder.Append(waveform.AsSpan(0, waveform.Length / 2));
        Assert.NotEqual(0, decoder.BufferedSampleCount);

        decoder.Reset();

        Assert.Equal(0, decoder.BufferedSampleCount);
        Assert.Empty(decoder.Append(waveform.AsSpan(waveform.Length / 2)));
    }

    private static TransferFrame CreateFrame(uint sequence, uint total, int payloadLength, int seed)
    {
        return new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            sequence,
            total,
            Enumerable.Range(0, payloadLength).Select(index => (byte)(index * seed)).ToArray());
    }
}
