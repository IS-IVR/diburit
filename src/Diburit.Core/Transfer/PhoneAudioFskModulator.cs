namespace Diburit.Core.Transfer;

/// <summary>
/// Converts a Diburit binary transfer frame into mono signed 16-bit PCM.
/// The waveform uses continuous-phase binary FSK and a small burst envelope.
/// </summary>
public static class PhoneAudioFskModulator
{
    public static short[] EncodeFrame(
        TransferFrame frame,
        double amplitude = PhoneAudioModemProfile.DefaultAmplitude,
        int trailingSilenceMilliseconds = PhoneAudioModemProfile.DefaultTrailingSilenceMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (amplitude is <= 0 or > 1 || double.IsNaN(amplitude))
            throw new ArgumentOutOfRangeException(nameof(amplitude));

        if (trailingSilenceMilliseconds < 0 || trailingSilenceMilliseconds > 5_000)
            throw new ArgumentOutOfRangeException(nameof(trailingSilenceMilliseconds));

        var encodedFrame = TransferFrameCodec.Encode(frame);
        if (encodedFrame.Length > ushort.MaxValue)
            throw new InvalidDataException("Encoded frame is too large for the audio envelope.");

        var bitCount = checked(
            PhoneAudioModemProfile.PreambleBitCount +
            32 +
            PhoneAudioModemProfile.LengthFieldBits +
            PhoneAudioModemProfile.ComplementFieldBits +
            (encodedFrame.Length * 8) +
            PhoneAudioModemProfile.TrailerBits);

        var burstSamples = checked(bitCount * PhoneAudioModemProfile.SamplesPerSymbol);
        var trailingSamples = checked(
            PhoneAudioModemProfile.SampleRateHz * trailingSilenceMilliseconds / 1_000);
        var pcm = new short[checked(burstSamples + trailingSamples)];

        var cursor = 0;
        var phase = 0.0;
        var amplitudeScale = amplitude * short.MaxValue;
        var markStep = 2.0 * Math.PI * PhoneAudioModemProfile.MarkFrequencyHz /
                       PhoneAudioModemProfile.SampleRateHz;
        var spaceStep = 2.0 * Math.PI * PhoneAudioModemProfile.SpaceFrequencyHz /
                        PhoneAudioModemProfile.SampleRateHz;

        void WriteBit(bool bit)
        {
            var step = bit ? markStep : spaceStep;

            for (var sample = 0; sample < PhoneAudioModemProfile.SamplesPerSymbol; sample++)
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

        void WriteUInt16(ushort value)
        {
            for (var bit = 15; bit >= 0; bit--)
                WriteBit((value & (1 << bit)) != 0);
        }

        void WriteUInt32(uint value)
        {
            for (var bit = 31; bit >= 0; bit--)
                WriteBit((value & (1u << bit)) != 0);
        }

        for (var index = 0; index < PhoneAudioModemProfile.PreambleBitCount; index++)
            WriteBit((index & 1) == 0);

        WriteUInt32(PhoneAudioModemProfile.SyncWord);

        var length = checked((ushort)encodedFrame.Length);
        WriteUInt16(length);
        WriteUInt16(unchecked((ushort)~length));

        foreach (var value in encodedFrame)
        {
            for (var bit = 7; bit >= 0; bit--)
                WriteBit((value & (1 << bit)) != 0);
        }

        WriteUInt16(PhoneAudioModemProfile.TrailerWord);

        if (cursor != burstSamples)
            throw new InvalidOperationException("Audio modem sample count did not match the calculated burst length.");

        return pcm;
    }
}
