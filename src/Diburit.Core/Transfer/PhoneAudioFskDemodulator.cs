namespace Diburit.Core.Transfer;

/// <summary>
/// Detects and decodes one continuous-phase binary FSK burst from mono PCM.
/// This batch decoder is a testable DSP foundation, not a live audio device driver.
/// </summary>
public static class PhoneAudioFskDemodulator
{
    private static readonly double[] MarkCos;
    private static readonly double[] MarkSin;
    private static readonly double[] SpaceCos;
    private static readonly double[] SpaceSin;

    static PhoneAudioFskDemodulator()
    {
        var count = PhoneAudioModemProfile.SamplesPerSymbol;
        MarkCos = new double[count];
        MarkSin = new double[count];
        SpaceCos = new double[count];
        SpaceSin = new double[count];

        for (var index = 0; index < count; index++)
        {
            var markPhase = 2.0 * Math.PI * PhoneAudioModemProfile.MarkFrequencyHz *
                            index / PhoneAudioModemProfile.SampleRateHz;
            var spacePhase = 2.0 * Math.PI * PhoneAudioModemProfile.SpaceFrequencyHz *
                             index / PhoneAudioModemProfile.SampleRateHz;

            MarkCos[index] = Math.Cos(markPhase);
            MarkSin[index] = Math.Sin(markPhase);
            SpaceCos[index] = Math.Cos(spacePhase);
            SpaceSin[index] = Math.Sin(spacePhase);
        }
    }

    public static bool TryDecodeFrame(
        ReadOnlySpan<short> pcm,
        out TransferFrame? frame,
        out int consumedSamples,
        int maximumSearchSamples = PhoneAudioModemProfile.SampleRateHz *
                                  PhoneAudioModemProfile.DefaultMaximumSearchSeconds)
    {
        frame = null;
        consumedSamples = 0;

        if (maximumSearchSamples < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumSearchSamples));

        var minimumSymbols =
            PhoneAudioModemProfile.PreambleBitCount +
            32 +
            PhoneAudioModemProfile.LengthFieldBits +
            PhoneAudioModemProfile.ComplementFieldBits +
            PhoneAudioModemProfile.TrailerBits;

        var minimumSamples = minimumSymbols * PhoneAudioModemProfile.SamplesPerSymbol;
        if (pcm.Length < minimumSamples)
            return false;

        if (!TryFindPreamble(pcm, maximumSearchSamples, out var burstStart))
            return false;

        var cursor = burstStart +
                     PhoneAudioModemProfile.PreambleBitCount *
                     PhoneAudioModemProfile.SamplesPerSymbol;

        if (!TryReadUInt32(pcm, ref cursor, out var syncWord) ||
            syncWord != PhoneAudioModemProfile.SyncWord)
        {
            return false;
        }

        if (!TryReadUInt16(pcm, ref cursor, out var length) ||
            !TryReadUInt16(pcm, ref cursor, out var lengthComplement))
        {
            return false;
        }

        if (lengthComplement != unchecked((ushort)~length))
            throw new InvalidDataException("Audio frame length complement is invalid.");

        if (length is < TransferFrameCodec.HeaderLength + TransferFrameCodec.CrcLength or
            > TransferFrameCodec.MaximumFrameLength)
        {
            throw new InvalidDataException("Audio frame length is outside the permitted range.");
        }

        var requiredSamples = checked(
            (PhoneAudioModemProfile.PreambleBitCount + 32 +
             PhoneAudioModemProfile.LengthFieldBits +
             PhoneAudioModemProfile.ComplementFieldBits +
             (length * 8) +
             PhoneAudioModemProfile.TrailerBits) *
            PhoneAudioModemProfile.SamplesPerSymbol);

        if (burstStart > pcm.Length - requiredSamples)
            return false;

        var frameBytes = new byte[length];
        for (var index = 0; index < frameBytes.Length; index++)
        {
            if (!TryReadByte(pcm, ref cursor, out frameBytes[index]))
                throw new InvalidDataException("Audio payload symbol has insufficient signal energy.");
        }

        if (!TryReadUInt16(pcm, ref cursor, out var trailer) ||
            trailer != PhoneAudioModemProfile.TrailerWord)
        {
            throw new InvalidDataException("Audio frame trailer is invalid.");
        }

        frame = TransferFrameCodec.Decode(frameBytes);
        consumedSamples = cursor - burstStart;
        return true;
    }

    private static bool TryFindPreamble(
        ReadOnlySpan<short> pcm,
        int maximumSearchSamples,
        out int burstStart)
    {
        burstStart = 0;

        var minimumBurstSamples =
            (PhoneAudioModemProfile.PreambleBitCount + 32 +
             PhoneAudioModemProfile.LengthFieldBits +
             PhoneAudioModemProfile.ComplementFieldBits +
             PhoneAudioModemProfile.TrailerBits) *
            PhoneAudioModemProfile.SamplesPerSymbol;

        var latestStart = Math.Min(maximumSearchSamples, pcm.Length - minimumBurstSamples);
        var bestStart = -1;
        var bestMatches = -1;

        for (var start = 0; start <= latestStart; start += PhoneAudioModemProfile.SearchStrideSamples)
        {
            var matches = ScorePreamble(pcm, start);
            if (matches > bestMatches)
            {
                bestMatches = matches;
                bestStart = start;
            }

            if (bestMatches == PhoneAudioModemProfile.PreambleBitCount)
                break;
        }

        if (bestStart < 0 || bestMatches < PhoneAudioModemProfile.MinimumPreambleMatches)
            return false;

        var refinedStart = bestStart;
        var refinedMatches = bestMatches;
        var refineFrom = Math.Max(0, bestStart - PhoneAudioModemProfile.SearchStrideSamples);
        var refineTo = Math.Min(latestStart, bestStart + PhoneAudioModemProfile.SearchStrideSamples);

        for (var start = refineFrom; start <= refineTo; start++)
        {
            var matches = ScorePreamble(pcm, start);
            if (matches > refinedMatches)
            {
                refinedMatches = matches;
                refinedStart = start;
            }
        }

        if (refinedMatches < PhoneAudioModemProfile.MinimumPreambleMatches)
            return false;

        burstStart = refinedStart;
        return true;
    }

    private static int ScorePreamble(ReadOnlySpan<short> pcm, int start)
    {
        var matches = 0;
        var symbolSamples = PhoneAudioModemProfile.SamplesPerSymbol;

        for (var index = 0; index < PhoneAudioModemProfile.PreambleBitCount; index++)
        {
            var offset = start + index * symbolSamples;
            if (!TryDetectBit(pcm, offset, out var bit))
                return -1;

            if (bit == ((index & 1) == 0))
                matches++;
        }

        return matches;
    }

    private static bool TryReadByte(ReadOnlySpan<short> pcm, ref int cursor, out byte value)
    {
        value = 0;

        for (var bit = 0; bit < 8; bit++)
        {
            if (!TryReadBit(pcm, ref cursor, out var decoded))
                return false;

            value = (byte)((value << 1) | (decoded ? 1 : 0));
        }

        return true;
    }

    private static bool TryReadUInt16(ReadOnlySpan<short> pcm, ref int cursor, out ushort value)
    {
        value = 0;

        for (var bit = 0; bit < 16; bit++)
        {
            if (!TryReadBit(pcm, ref cursor, out var decoded))
                return false;

            value = (ushort)((value << 1) | (decoded ? 1 : 0));
        }

        return true;
    }

    private static bool TryReadUInt32(ReadOnlySpan<short> pcm, ref int cursor, out uint value)
    {
        value = 0;

        for (var bit = 0; bit < 32; bit++)
        {
            if (!TryReadBit(pcm, ref cursor, out var decoded))
                return false;

            value = (value << 1) | (decoded ? 1u : 0u);
        }

        return true;
    }

    private static bool TryReadBit(ReadOnlySpan<short> pcm, ref int cursor, out bool bit)
    {
        bit = false;

        if (!TryDetectBit(pcm, cursor, out bit))
            return false;

        cursor += PhoneAudioModemProfile.SamplesPerSymbol;
        return true;
    }

    private static bool TryDetectBit(ReadOnlySpan<short> pcm, int offset, out bool bit)
    {
        bit = false;
        var count = PhoneAudioModemProfile.SamplesPerSymbol;
        if (offset < 0 || offset > pcm.Length - count)
            return false;

        double markInPhase = 0;
        double markQuadrature = 0;
        double spaceInPhase = 0;
        double spaceQuadrature = 0;

        for (var index = 0; index < count; index++)
        {
            var sample = pcm[offset + index];
            markInPhase += sample * MarkCos[index];
            markQuadrature += sample * MarkSin[index];
            spaceInPhase += sample * SpaceCos[index];
            spaceQuadrature += sample * SpaceSin[index];
        }

        var markEnergy = markInPhase * markInPhase + markQuadrature * markQuadrature;
        var spaceEnergy = spaceInPhase * spaceInPhase + spaceQuadrature * spaceQuadrature;

        if (markEnergy + spaceEnergy < PhoneAudioModemProfile.MinimumToneEnergy)
            return false;

        bit = markEnergy > spaceEnergy;
        return true;
    }
}
