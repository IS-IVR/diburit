namespace Diburit.Core.Transfer;

/// <summary>
/// Batch decoder for the experimental four-tone voice-band FSK waveform.
/// </summary>
public static class PhoneAudio4FskDemodulator
{
    private static readonly double[][] ToneCos;
    private static readonly double[][] ToneSin;

    static PhoneAudio4FskDemodulator()
    {
        var frequencies = new[]
        {
            FourTonePhoneAudioModemProfile.Tone0Hz,
            FourTonePhoneAudioModemProfile.Tone1Hz,
            FourTonePhoneAudioModemProfile.Tone2Hz,
            FourTonePhoneAudioModemProfile.Tone3Hz
        };

        var count = FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        ToneCos = new double[frequencies.Length][];
        ToneSin = new double[frequencies.Length][];

        for (var tone = 0; tone < frequencies.Length; tone++)
        {
            ToneCos[tone] = new double[count];
            ToneSin[tone] = new double[count];

            for (var index = 0; index < count; index++)
            {
                var phase = 2.0 * Math.PI * frequencies[tone] *
                            index / FourTonePhoneAudioModemProfile.SampleRateHz;
                ToneCos[tone][index] = Math.Cos(phase);
                ToneSin[tone][index] = Math.Sin(phase);
            }
        }
    }

    public static bool TryDecodeFrame(
        ReadOnlySpan<short> pcm,
        out TransferFrame? frame,
        out int consumedSamples,
        int maximumSearchSamples = FourTonePhoneAudioModemProfile.SampleRateHz *
                                  FourTonePhoneAudioModemProfile.DefaultMaximumSearchSeconds)
    {
        frame = null;
        consumedSamples = 0;

        if (maximumSearchSamples < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumSearchSamples));

        const int fixedSymbols =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 + // sync word
            8 +  // length
            8 +  // length complement
            8;   // trailer

        var minimumSamples = fixedSymbols * FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        if (pcm.Length < minimumSamples)
            return false;

        if (!TryFindPreamble(pcm, maximumSearchSamples, out var burstStart))
            return false;

        var cursor = burstStart +
                     FourTonePhoneAudioModemProfile.PreambleSymbolCount *
                     FourTonePhoneAudioModemProfile.SamplesPerSymbol;

        if (!TryReadUInt32(pcm, ref cursor, out var syncWord) ||
            syncWord != FourTonePhoneAudioModemProfile.SyncWord)
        {
            return false;
        }

        if (!TryReadUInt16(pcm, ref cursor, out var length) ||
            !TryReadUInt16(pcm, ref cursor, out var lengthComplement))
        {
            return false;
        }

        if (lengthComplement != unchecked((ushort)~length))
            throw new InvalidDataException("4-FSK frame length complement is invalid.");

        if (length is < TransferFrameCodec.HeaderLength + TransferFrameCodec.CrcLength or
            > TransferFrameCodec.MaximumFrameLength)
        {
            throw new InvalidDataException("4-FSK frame length is outside the permitted range.");
        }

        var requiredSymbols = checked(
            fixedSymbols +
            (length * 4));

        var requiredSamples = checked(requiredSymbols * FourTonePhoneAudioModemProfile.SamplesPerSymbol);
        if (burstStart > pcm.Length - requiredSamples)
            return false;

        var frameBytes = new byte[length];
        for (var index = 0; index < frameBytes.Length; index++)
        {
            if (!TryReadByte(pcm, ref cursor, out frameBytes[index]))
                throw new InvalidDataException("4-FSK payload symbol has insufficient signal energy.");
        }

        if (!TryReadUInt16(pcm, ref cursor, out var trailer) ||
            trailer != FourTonePhoneAudioModemProfile.TrailerWord)
        {
            throw new InvalidDataException("4-FSK frame trailer is invalid.");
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

        const int minimumSymbols =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 + 8 + 8 + 8;

        var minimumBurstSamples = minimumSymbols * FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        var latestStart = Math.Min(maximumSearchSamples, pcm.Length - minimumBurstSamples);
        var bestStart = -1;
        var bestMatches = -1;

        for (var start = 0; start <= latestStart; start += FourTonePhoneAudioModemProfile.SearchStrideSamples)
        {
            var matches = ScorePreamble(pcm, start);
            if (matches > bestMatches)
            {
                bestMatches = matches;
                bestStart = start;
            }

            if (bestMatches == FourTonePhoneAudioModemProfile.PreambleSymbolCount)
                break;
        }

        if (bestStart < 0 || bestMatches < FourTonePhoneAudioModemProfile.MinimumPreambleMatches)
            return false;

        burstStart = RefineStart(pcm, bestStart);
        return true;
    }

    /// <summary>
    /// The first offset that passes the preamble threshold is usually early, so the body is read
    /// through misplaced windows. Picks the offset within the next symbol whose preamble tones are
    /// best separated (highest share of energy in the expected tone).
    /// </summary>
    internal static int RefineStart(ReadOnlySpan<short> pcm, int candidate)
    {
        const int n = FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        const int symbols = FourTonePhoneAudioModemProfile.PreambleSymbolCount;
        var best = candidate;
        var bestScore = double.MinValue;
        var last = Math.Min(candidate + n, pcm.Length - symbols * n);

        for (var start = candidate; start <= last; start += 2)
        {
            double score = 0;
            for (var symbol = 0; symbol < symbols; symbol++)
            {
                double expected = 0, total = 1;
                for (var tone = 0; tone < ToneCos.Length; tone++)
                {
                    double inPhase = 0, quadrature = 0;
                    for (var index = 0; index < n; index++)
                    {
                        var sample = pcm[start + symbol * n + index];
                        inPhase += sample * ToneCos[tone][index];
                        quadrature += sample * ToneSin[tone][index];
                    }

                    var energy = inPhase * inPhase + quadrature * quadrature;
                    total += energy;
                    if (tone == (symbol & 3))
                        expected = energy;
                }

                score += expected / total;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = start;
            }
        }

        return best;
    }

    internal static int ScorePreambleAt(ReadOnlySpan<short> pcm, int start) => ScorePreamble(pcm, start);

    internal static FrameSampleCountStatus TryReadFrameSampleCountAt(
        ReadOnlySpan<short> pcm,
        int burstStart,
        out int requiredSamples)
    {
        requiredSamples = 0;
        if (burstStart < 0)
            return FrameSampleCountStatus.InvalidHeader;

        const int headerSymbols =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 + // sync word
            8 +  // length
            8;   // length complement

        var headerSamples = headerSymbols * FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        if (burstStart > pcm.Length - headerSamples)
            return FrameSampleCountStatus.NeedMoreSamples;

        var cursor = burstStart +
                     FourTonePhoneAudioModemProfile.PreambleSymbolCount *
                     FourTonePhoneAudioModemProfile.SamplesPerSymbol;

        if (!TryReadUInt32(pcm, ref cursor, out var syncWord) ||
            syncWord != FourTonePhoneAudioModemProfile.SyncWord)
        {
            return FrameSampleCountStatus.InvalidHeader;
        }

        if (!TryReadUInt16(pcm, ref cursor, out var length) ||
            !TryReadUInt16(pcm, ref cursor, out var lengthComplement))
        {
            return FrameSampleCountStatus.InvalidHeader;
        }

        if (lengthComplement != unchecked((ushort)~length) ||
            length is < TransferFrameCodec.HeaderLength + TransferFrameCodec.CrcLength or
            > TransferFrameCodec.MaximumFrameLength)
        {
            return FrameSampleCountStatus.InvalidHeader;
        }

        const int fixedSymbols =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 + // sync word
            8 +  // length
            8 +  // length complement
            8;   // trailer

        requiredSamples = checked(
            (fixedSymbols + length * 4) * FourTonePhoneAudioModemProfile.SamplesPerSymbol);
        return FrameSampleCountStatus.Ready;
    }

    private static int ScorePreamble(ReadOnlySpan<short> pcm, int start)
    {
        var matches = 0;
        var symbolSamples = FourTonePhoneAudioModemProfile.SamplesPerSymbol;

        for (var index = 0; index < FourTonePhoneAudioModemProfile.PreambleSymbolCount; index++)
        {
            if (!TryDetectTone(pcm, start + index * symbolSamples, out var tone))
                return -1;

            if (tone == (index & 3))
                matches++;
        }

        return matches;
    }

    private static bool TryReadByte(ReadOnlySpan<short> pcm, ref int cursor, out byte value)
    {
        value = 0;

        for (var pairIndex = 0; pairIndex < 4; pairIndex++)
        {
            if (!TryReadPair(pcm, ref cursor, out var pair))
                return false;

            value = (byte)((value << 2) | pair);
        }

        return true;
    }

    private static bool TryReadUInt16(ReadOnlySpan<short> pcm, ref int cursor, out ushort value)
    {
        value = 0;

        for (var pairIndex = 0; pairIndex < 8; pairIndex++)
        {
            if (!TryReadPair(pcm, ref cursor, out var pair))
                return false;

            value = (ushort)((value << 2) | pair);
        }

        return true;
    }

    private static bool TryReadUInt32(ReadOnlySpan<short> pcm, ref int cursor, out uint value)
    {
        value = 0;

        for (var pairIndex = 0; pairIndex < 16; pairIndex++)
        {
            if (!TryReadPair(pcm, ref cursor, out var pair))
                return false;

            value = (value << 2) | checked((uint)pair);
        }

        return true;
    }

    private static bool TryReadPair(ReadOnlySpan<short> pcm, ref int cursor, out int pair)
    {
        pair = 0;

        if (!TryDetectTone(pcm, cursor, out var tone))
            return false;

        pair = tone switch
        {
            0 => 0, // 00
            1 => 1, // 01
            2 => 3, // 11
            3 => 2, // 10
            _ => throw new InvalidDataException("Unknown 4-FSK tone.")
        };

        cursor += FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        return true;
    }

    private static bool TryDetectTone(ReadOnlySpan<short> pcm, int offset, out int detectedTone)
    {
        detectedTone = -1;
        var count = FourTonePhoneAudioModemProfile.SamplesPerSymbol;
        if (offset < 0 || offset > pcm.Length - count)
            return false;

        var bestEnergy = 0.0;
        var secondBestEnergy = 0.0;
        var bestTone = -1;

        for (var tone = 0; tone < ToneCos.Length; tone++)
        {
            double inPhase = 0;
            double quadrature = 0;

            for (var index = 0; index < count; index++)
            {
                var sample = pcm[offset + index];
                inPhase += sample * ToneCos[tone][index];
                quadrature += sample * ToneSin[tone][index];
            }

            var energy = inPhase * inPhase + quadrature * quadrature;
            if (energy > bestEnergy)
            {
                secondBestEnergy = bestEnergy;
                bestEnergy = energy;
                bestTone = tone;
            }
            else if (energy > secondBestEnergy)
            {
                secondBestEnergy = energy;
            }
        }

        if (bestTone < 0 ||
            bestEnergy < FourTonePhoneAudioModemProfile.MinimumToneEnergy ||
            bestEnergy < secondBestEnergy * 1.15)
        {
            return false;
        }

        detectedTone = bestTone;
        return true;
    }
}
