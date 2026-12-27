namespace Diburit.Core.Transfer;

/// <summary>
/// Converts protocol frames into mono signed 16-bit PCM using four voice-band tones.
/// Each symbol carries two Gray-mapped bits.
/// </summary>
public static class PhoneAudio4FskModulator
{
    private static readonly int[] Frequencies =
    {
        FourTonePhoneAudioModemProfile.Tone0Hz,
        FourTonePhoneAudioModemProfile.Tone1Hz,
        FourTonePhoneAudioModemProfile.Tone2Hz,
        FourTonePhoneAudioModemProfile.Tone3Hz
    };

    public static short[] EncodeFrame(
        TransferFrame frame,
        double amplitude = FourTonePhoneAudioModemProfile.DefaultAmplitude,
        int trailingSilenceMilliseconds = FourTonePhoneAudioModemProfile.DefaultTrailingSilenceMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (amplitude is <= 0 or > 1 || double.IsNaN(amplitude))
            throw new ArgumentOutOfRangeException(nameof(amplitude));

        if (trailingSilenceMilliseconds < 0 || trailingSilenceMilliseconds > 5_000)
            throw new ArgumentOutOfRangeException(nameof(trailingSilenceMilliseconds));

        var encodedFrame = TransferFrameCodec.Encode(frame);
        if (encodedFrame.Length > ushort.MaxValue)
            throw new InvalidDataException("Encoded frame is too large for the audio envelope.");

        var symbolCount = checked(
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 +
            8 +
            8 +
            (encodedFrame.Length * 4) +
            8);

        var burstSamples = checked(symbolCount * FourTonePhoneAudioModemProfile.SamplesPerSymbol);
        var trailingSamples = checked(
            FourTonePhoneAudioModemProfile.SampleRateHz * trailingSilenceMilliseconds / 1_000);
        var pcm = new short[checked(burstSamples + trailingSamples)];

        var cursor = 0;
        var phase = 0.0;
        var amplitudeScale = amplitude * short.MaxValue;
        var phaseSteps = Frequencies
            .Select(frequency => 2.0 * Math.PI * frequency /
                                 FourTonePhoneAudioModemProfile.SampleRateHz)
            .ToArray();

        void WriteTone(int toneIndex)
        {
            var step = phaseSteps[toneIndex];

            for (var sample = 0; sample < FourTonePhoneAudioModemProfile.SamplesPerSymbol; sample++)
            {
                pcm[cursor++] = (short)Math.Clamp(
                    (int)Math.Round(Math.Sin(phase) * amplitudeScale),
                    short.MinValue,
                    short.MaxValue);

                phase += step;
                if (phase >= 2.0 * Math.PI)
                    phase -= 2.0 * Math.PI;
            }
        }

        void WritePair(bool firstBit, bool secondBit)
        {
            var pair = (firstBit ? 2 : 0) | (secondBit ? 1 : 0);
            var toneIndex = pair switch
            {
                0 => 0, // 00
                1 => 1, // 01
                3 => 2, // 11
                2 => 3, // 10
                _ => throw new InvalidOperationException()
            };
            WriteTone(toneIndex);
        }

        void WriteUInt16(ushort value)
        {
            for (var bit = 15; bit >= 1; bit -= 2)
                WritePair((value & (1 << bit)) != 0, (value & (1 << (bit - 1))) != 0);
        }

        void WriteUInt32(uint value)
        {
            for (var bit = 31; bit >= 1; bit -= 2)
                WritePair((value & (1u << bit)) != 0, (value & (1u << (bit - 1))) != 0);
        }

        for (var index = 0; index < FourTonePhoneAudioModemProfile.PreambleSymbolCount; index++)
            WriteTone(index & 3);

        WriteUInt32(FourTonePhoneAudioModemProfile.SyncWord);

        var length = checked((ushort)encodedFrame.Length);
        WriteUInt16(length);
        WriteUInt16(unchecked((ushort)~length));

        foreach (var value in encodedFrame)
        {
            for (var bit = 7; bit >= 1; bit -= 2)
                WritePair((value & (1 << bit)) != 0, (value & (1 << (bit - 1))) != 0);
        }

        WriteUInt16(FourTonePhoneAudioModemProfile.TrailerWord);

        if (cursor != burstSamples)
            throw new InvalidOperationException("4-FSK sample count did not match the calculated burst length.");

        return pcm;
    }
}
