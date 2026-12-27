using Diburit.Core.Transfer;

namespace Diburit.Core.Tests;

public sealed class PhoneAudioFskTests
{
    [Fact]
    public void ModulatorAndDemodulator_RoundTripDataFrame()
    {
        var original = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            0,
            1,
            new byte[] { 0x00, 0x55, 0xAA, 0xFF, 0x12, 0x34 });

        var waveform = PhoneAudioFskModulator.EncodeFrame(original);
        var withLeadingSilence = new short[317 + waveform.Length + 200];
        waveform.CopyTo(withLeadingSilence, 317);

        var decodedOk = PhoneAudioFskDemodulator.TryDecodeFrame(
            withLeadingSilence,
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
        Assert.Equal(waveform.Length - PhoneAudioModemProfile.SampleRateHz *
                     PhoneAudioModemProfile.DefaultTrailingSilenceMilliseconds / 1_000,
            consumedSamples);
    }

    [Fact]
    public void ModulatorAndDemodulator_DetectManifestFrame()
    {
        var manifest = new TransferManifest(
            Guid.NewGuid(),
            "בדיקה.bin",
            1,
            256,
            1,
            new string('a', 64));
        var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            manifest,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var original = new TransferFrame(TransferFrameType.Manifest, manifest.TransferId, 0, 1, payload);

        var waveform = PhoneAudioFskModulator.EncodeFrame(original);
        var decodedOk = PhoneAudioFskDemodulator.TryDecodeFrame(
            waveform,
            out var decoded,
            out _,
            maximumSearchSamples: 0);

        Assert.True(decodedOk);
        Assert.NotNull(decoded);
        Assert.Equal(original.Type, decoded.Type);
        Assert.Equal(original.TransferId, decoded.TransferId);
        Assert.Equal(original.Payload, decoded.Payload);
    }

    [Fact]
    public void Demodulator_ReturnsFalseWhenNoPreambleExists()
    {
        var silence = new short[PhoneAudioModemProfile.SampleRateHz];
        var decodedOk = PhoneAudioFskDemodulator.TryDecodeFrame(
            silence,
            out var decoded,
            out var consumed);

        Assert.False(decodedOk);
        Assert.Null(decoded);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void Demodulator_RejectsPayloadBitCorruptionThroughFrameCrc()
    {
        var original = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            0,
            1,
            new byte[] { 0xFF });

        var waveform = PhoneAudioFskModulator.EncodeFrame(original);
        var firstPayloadBitSymbol =
            PhoneAudioModemProfile.PreambleBitCount +
            32 +
            PhoneAudioModemProfile.LengthFieldBits +
            PhoneAudioModemProfile.ComplementFieldBits +
            (TransferFrameCodec.HeaderLength * 8);

        var start = firstPayloadBitSymbol * PhoneAudioModemProfile.SamplesPerSymbol;
        Array.Clear(waveform, start, PhoneAudioModemProfile.SamplesPerSymbol);

        Assert.Throws<InvalidDataException>(() =>
            PhoneAudioFskDemodulator.TryDecodeFrame(
                waveform,
                out _,
                out _,
                maximumSearchSamples: 0));
    }

    [Fact]
    public void Modulator_RejectsOutOfRangeAmplitude()
    {
        var frame = new TransferFrame(
            TransferFrameType.Data,
            Guid.NewGuid(),
            0,
            1,
            new byte[] { 1 });

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PhoneAudioFskModulator.EncodeFrame(frame, amplitude: 1.5));
    }
}
