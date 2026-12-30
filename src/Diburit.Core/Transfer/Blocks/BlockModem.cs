using System.Runtime.InteropServices;

namespace Diburit.Core.Transfer.Blocks;

/// <summary>
/// 4-FSK at 50 symbols/s (100 bit/s) on the tones of <see cref="FourTonePhoneAudioModemProfile"/>.
/// Each block is: a 24-symbol sync sequence that also identifies the payload size, then the
/// codeword, two bits per symbol (most significant pair first, Gray mapped).
/// </summary>
public static class BlockModem
{
    public const int SampleRate = FourTonePhoneAudioModemProfile.SampleRateHz;
    public const int SamplesPerSymbol = FourTonePhoneAudioModemProfile.SamplesPerSymbol;
    public const int SyncSymbols = 24;

    // Chosen by search: no two adjacent symbols are equal, at most 6 of 24 symbols agree with a
    // shifted copy, and at most 5 agree between any two sequences when aligned.
    private static readonly byte[][] SyncSequences =
    {
        Parse("031202321321313020302310"), // 32-byte payload
        Parse("301230102310202303123201"), // 64
        Parse("123031301012012132012303")  // 128
    };

    // Bit pair <-> tone (Gray). The table is its own inverse.
    internal static readonly byte[] Gray = { 0, 1, 3, 2 };

    internal static byte[] Sync(int sizeIndex) => SyncSequences[sizeIndex];

    /// <summary>Renders blocks back to back as mono 16-bit PCM at 8 kHz with continuous phase.</summary>
    public static short[] Modulate(
        IEnumerable<TransferBlock> blocks,
        double amplitude = FourTonePhoneAudioModemProfile.DefaultAmplitude,
        int leadInSymbols = 20,
        int tailSymbols = 10)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (amplitude is not (> 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(amplitude));

        // A short alternating tone lets voice detection and gain control settle before block 1.
        var symbols = Enumerable.Range(0, leadInSymbols).Select(index => (byte)(index % 2 * 2)).ToList();
        foreach (var block in blocks)
        {
            symbols.AddRange(SyncSequences[SizeIndex(block.Payload.Length)]);
            foreach (var value in BlockCodec.Encode(block))
            {
                for (var shift = 6; shift >= 0; shift -= 2)
                    symbols.Add(Gray[(value >> shift) & 3]);
            }
        }

        var frequencies = new[]
        {
            FourTonePhoneAudioModemProfile.Tone0Hz, FourTonePhoneAudioModemProfile.Tone1Hz,
            FourTonePhoneAudioModemProfile.Tone2Hz, FourTonePhoneAudioModemProfile.Tone3Hz
        };
        var pcm = new short[checked((symbols.Count + tailSymbols) * SamplesPerSymbol)];
        var phase = 0.0;
        var cursor = 0;
        foreach (var symbol in symbols)
        {
            var step = 2.0 * Math.PI * frequencies[symbol] / SampleRate;
            for (var index = 0; index < SamplesPerSymbol; index++)
            {
                pcm[cursor++] = (short)Math.Round(Math.Sin(phase) * amplitude * short.MaxValue);
                phase = (phase + step) % (2.0 * Math.PI);
            }
        }

        return pcm;
    }

    internal static int SizeIndex(int payloadSize)
    {
        for (var index = 0; index < BlockCodec.PayloadSizes.Count; index++)
        {
            if (BlockCodec.PayloadSizes[index] == payloadSize)
                return index;
        }

        throw new ArgumentOutOfRangeException(nameof(payloadSize));
    }

    private static byte[] Parse(string digits) => digits.Select(digit => (byte)(digit - '0')).ToArray();
}

/// <summary>
/// Finds and decodes blocks in a live PCM stream. Every block synchronises on its own, so a
/// dropout or a slip in timing costs only the blocks it touches.
/// </summary>
public sealed class BlockStreamDecoder
{
    private const int Symbol = BlockModem.SamplesPerSymbol;
    private const int SyncSamples = BlockModem.SyncSymbols * Symbol;
    private const int SearchStride = 16;
    private const int RequiredSyncMatches = 18;

    private static readonly double[][] Cos = Table(Math.Cos);
    private static readonly double[][] Sin = Table(Math.Sin);

    private readonly List<short> _samples = new();
    private int _offset;
    private (int Start, int SizeIndex)? _pending; // a synchronised block that is still arriving

    /// <summary>Blocks whose sync was found but that could not be corrected.</summary>
    public long FailedBlocks { get; private set; }

    /// <summary>Total bytes repaired by Reed-Solomon; a rising value means the channel is getting worse.</summary>
    public long CorrectedBytes { get; private set; }

    public IReadOnlyList<TransferBlock> Append(ReadOnlySpan<short> pcm)
    {
        foreach (var sample in pcm)
            _samples.Add(sample);

        var blocks = new List<TransferBlock>();
        ReadOnlySpan<short> samples = CollectionsMarshal.AsSpan(_samples);
        Span<double> energy = stackalloc double[4];
        while (_offset + SyncSamples + Symbol <= samples.Length)
        {
            if (_pending is null)
            {
                if (HardMatches(samples, _offset) < RequiredSyncMatches)
                {
                    _offset += SearchStride;
                    continue;
                }

                _pending = Refine(samples, _offset);
            }

            var (start, sizeIndex) = _pending.Value;
            var size = BlockCodec.PayloadSizes[sizeIndex];
            var end = start + SyncSamples + BlockCodec.CodewordBytes(size) * 4 * Symbol;
            if (end > samples.Length)
                break; // wait for the rest of the block

            _pending = null;

            var codeword = new byte[BlockCodec.CodewordBytes(size)];
            var cursor = start + SyncSamples;
            for (var index = 0; index < codeword.Length * 4; index++, cursor += Symbol)
            {
                var tone = Measure(samples, cursor, energy);
                codeword[index / 4] = (byte)((codeword[index / 4] << 2) | BlockModem.Gray[tone]);
            }

            if (BlockCodec.TryDecode(codeword, size, out var block, out var corrected))
            {
                blocks.Add(block!);
                CorrectedBytes += corrected;
                _offset = end - Symbol / 2;
            }
            else
            {
                FailedBlocks++;
                _offset = start + Symbol;
            }
        }

        var discard = Math.Min(_offset, _samples.Count);
        _samples.RemoveRange(0, discard);
        _offset -= discard;
        if (_pending is { } pending)
            _pending = (pending.Start - discard, pending.SizeIndex);
        return blocks;
    }

    public void Reset()
    {
        _samples.Clear();
        _offset = 0;
        _pending = null;
    }

    private static int HardMatches(ReadOnlySpan<short> pcm, int start)
    {
        Span<int> matches = stackalloc int[3];
        Span<double> energy = stackalloc double[4];
        for (var index = 0; index < BlockModem.SyncSymbols; index++)
        {
            var tone = Measure(pcm, start + index * Symbol, energy);
            for (var size = 0; size < 3; size++)
            {
                if (BlockModem.Sync(size)[index] == tone)
                    matches[size]++;
            }

            // Cheap rejection of offsets that cannot reach the threshold any more.
            if (index == 11 && Math.Max(matches[0], Math.Max(matches[1], matches[2])) < 12 - (BlockModem.SyncSymbols - RequiredSyncMatches))
                return 0;
        }

        return Math.Max(matches[0], Math.Max(matches[1], matches[2]));
    }

    /// <summary>Best start within one symbol of the first offset that passed, judged by tone separation.</summary>
    private static (int Start, int SizeIndex) Refine(ReadOnlySpan<short> pcm, int candidate)
    {
        var best = (Start: candidate, SizeIndex: 0);
        var bestScore = double.MinValue;
        Span<double> energy = stackalloc double[4];
        Span<double> score = stackalloc double[3];
        for (var start = candidate; start <= candidate + Symbol; start += 2)
        {
            score.Clear();
            for (var index = 0; index < BlockModem.SyncSymbols; index++)
            {
                Measure(pcm, start + index * Symbol, energy);
                var total = energy[0] + energy[1] + energy[2] + energy[3] + 1;
                for (var size = 0; size < 3; size++)
                    score[size] += energy[BlockModem.Sync(size)[index]] / total;
            }

            for (var size = 0; size < 3; size++)
            {
                if (score[size] > bestScore)
                {
                    bestScore = score[size];
                    best = (start, size);
                }
            }
        }

        return best;
    }

    /// <summary>Energy of each tone over one symbol; returns the strongest tone.</summary>
    private static int Measure(ReadOnlySpan<short> pcm, int start, Span<double> energy)
    {
        var window = pcm.Slice(start, Symbol);
        var strongest = 0;
        for (var tone = 0; tone < 4; tone++)
        {
            double inPhase = 0, quadrature = 0;
            var cos = Cos[tone];
            var sin = Sin[tone];
            for (var index = 0; index < window.Length; index++)
            {
                inPhase += window[index] * cos[index];
                quadrature += window[index] * sin[index];
            }

            energy[tone] = inPhase * inPhase + quadrature * quadrature;
            if (energy[tone] > energy[strongest])
                strongest = tone;
        }

        return strongest;
    }

    private static double[][] Table(Func<double, double> function) =>
        new[]
        {
            FourTonePhoneAudioModemProfile.Tone0Hz, FourTonePhoneAudioModemProfile.Tone1Hz,
            FourTonePhoneAudioModemProfile.Tone2Hz, FourTonePhoneAudioModemProfile.Tone3Hz
        }.Select(frequency => Enumerable.Range(0, Symbol)
            .Select(index => function(2.0 * Math.PI * frequency * index / BlockModem.SampleRate))
            .ToArray()).ToArray();
}
