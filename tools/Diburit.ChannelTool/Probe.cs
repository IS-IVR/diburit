using Diburit.Core.Transfer.Blocks;

namespace Diburit.ChannelTool;

/// <summary>
/// Phase 0 measurement: one WAV holding the block modem (all sizes) and faster candidate
/// profiles with known data. Play it through the real call, record it, and analyze the recording.
/// The faster profiles exist only here, to decide whether they are worth implementing.
/// </summary>
public static class Probe
{
    private const int Rate = WavFile.Rate;
    private const int MarkerSamples = 2_400;
    private const int Gap = 800;
    private const int TailGap = 2_400;
    private const int Seconds = 15;

    private sealed record Fsk(string Name, int SymbolSamples, int[][] Groups);
    private sealed record Psk(string Name, int Carriers);

    private static readonly Fsk[] FskProfiles =
    {
        new("4-FSK 50 baud (current)", 160, new[] { new[] { 1000, 1400, 1800, 2200 } }),
        new("2 x 4-FSK 50 baud", 160, new[] { new[] { 600, 800, 1000, 1200 }, new[] { 1600, 1800, 2000, 2200 } }),
        new("2 x 4-FSK 100 baud", 80, new[] { new[] { 600, 900, 1200, 1500 }, new[] { 1900, 2200, 2500, 2800 } })
    };

    private static readonly Psk[] PskProfiles = { new("DQPSK 8 carriers", 8), new("DQPSK 14 carriers", 14) };

    // DQPSK: 160-sample symbols = 32 guard (cyclic prefix) + 128; carriers 187.5 Hz apart from 500 Hz.
    private const int PskSymbol = 160;
    private const int PskGuard = 32;
    private static double Carrier(int index) => (8 + 3 * index) * Rate / 128.0;

    private static List<TransferBlock> ProbeBlocks()
    {
        var random = new Random(5787);
        var blocks = new List<TransferBlock>();
        foreach (var (size, count) in new[] { (32, 6), (64, 6), (128, 4) })
        {
            for (var i = 0; i < count; i++)
            {
                var payload = new byte[size];
                random.NextBytes(payload);
                blocks.Add(new TransferBlock(BlockKind.Data, 0, (ushort)blocks.Count, payload));
            }
        }

        return blocks;
    }

    // Segment 0 is the block modem, then the FSK and DQPSK profiles.
    private static List<short[]> Segments()
    {
        var segments = new List<short[]> { BlockModem.Modulate(ProbeBlocks()) };
        for (var i = 0; i < FskProfiles.Length; i++)
            segments.Add(ModulateFsk(FskProfiles[i], FskData(FskProfiles[i], i)));
        for (var i = 0; i < PskProfiles.Length; i++)
            segments.Add(ModulatePsk(PskProfiles[i], PskData(PskProfiles[i], i)));
        return segments;
    }

    public static short[] Generate()
    {
        var pcm = new List<short>(new short[Rate / 2]);
        var first = true;
        foreach (var segment in Segments())
        {
            pcm.AddRange(Chirp(down: first));
            pcm.AddRange(new short[Gap]);
            pcm.AddRange(segment);
            pcm.AddRange(new short[TailGap]);
            first = false;
        }

        return pcm.ToArray();
    }

    public static IReadOnlyList<string> Analyze(short[] recording)
    {
        var report = new List<string>();
        var segments = Segments();
        var peak = recording.Length == 0 ? 0 : recording.Max(s => Math.Abs((int)s));
        report.Add($"recording: {recording.Length / (double)Rate:F0} s, peak level {100.0 * peak / 32767:F0}%");

        // Where each segment's marker should be, relative to the first one.
        var expected = 0;
        var (origin, score) = FindMarker(recording, Chirp(down: true), 0, recording.Length);
        if (score < 0.2)
        {
            report.Add("The opening marker was not found. Is this a recording of the probe?");
            return report;
        }

        var drift = 0;
        for (var index = 0; index < segments.Count; index++)
        {
            var marker = origin + expected + drift;
            if (index > 0)
            {
                var (found, quality) = FindMarker(recording, Chirp(down: false), marker - Rate, marker + Rate);
                if (quality >= 0.2)
                {
                    drift += found - marker;
                    marker = found;
                }
                else
                {
                    report.Add($"segment {index}: marker weak, using the expected position");
                }
            }

            var start = marker + MarkerSamples + Gap;
            var audio = new short[segments[index].Length + Gap];
            if (start >= 0 && start < recording.Length)
                Array.Copy(recording, start, audio, 0, Math.Min(audio.Length, recording.Length - start));

            if (index == 0)
                report.AddRange(AnalyzeBlocks(audio));
            else if (index <= FskProfiles.Length)
                report.Add(AnalyzeFsk(FskProfiles[index - 1], FskData(FskProfiles[index - 1], index - 1), audio));
            else
            {
                var psk = index - 1 - FskProfiles.Length;
                report.Add(AnalyzePsk(PskProfiles[psk], PskData(PskProfiles[psk], psk), audio));
            }

            expected += MarkerSamples + Gap + segments[index].Length + TailGap;
        }

        return report;
    }

    private static IEnumerable<string> AnalyzeBlocks(short[] audio)
    {
        var sent = ProbeBlocks();
        var decoder = new BlockStreamDecoder();
        var good = decoder.Append(audio)
            .Where(b => b.Unit < sent.Count && sent[b.Unit].Payload.AsSpan().SequenceEqual(b.Payload))
            .ToList();

        foreach (var size in BlockCodec.PayloadSizes)
        {
            var total = sent.Count(b => b.Payload.Length == size);
            yield return $"blocks of {size,3} bytes: {good.Count(b => b.Payload.Length == size)}/{total} received";
        }

        yield return $"block modem: {decoder.CorrectedBytes} bytes repaired by Reed-Solomon, {decoder.FailedBlocks} blocks beyond repair";
    }

    // ---- multi-group 4-FSK ----

    private static int[] FskData(Fsk profile, int seed)
    {
        var random = new Random(100 + seed);
        var symbols = Seconds * Rate / profile.SymbolSamples;
        return Enumerable.Range(0, symbols * profile.Groups.Length).Select(_ => random.Next(4)).ToArray();
    }

    private static short[] ModulateFsk(Fsk profile, int[] data)
    {
        var groups = profile.Groups.Length;
        var samples = new double[data.Length / groups * profile.SymbolSamples];
        var phase = new double[groups];
        for (var n = 0; n < samples.Length; n++)
        {
            var symbol = n / profile.SymbolSamples;
            for (var g = 0; g < groups; g++)
            {
                samples[n] += Math.Sin(phase[g]);
                phase[g] += 2 * Math.PI * profile.Groups[g][Gray(data[symbol * groups + g])] / Rate;
            }
        }

        return Normalize(samples);
    }

    private static string AnalyzeFsk(Fsk profile, int[] data, short[] audio)
    {
        var groups = profile.Groups.Length;
        var received = new int[data.Length];
        for (var symbol = 0; symbol < data.Length / groups; symbol++)
        {
            for (var g = 0; g < groups; g++)
            {
                var energies = profile.Groups[g]
                    .Select(f => Correlate(audio, symbol * profile.SymbolSamples, profile.SymbolSamples, f))
                    .Select(c => c.Real * c.Real + c.Imaginary * c.Imaginary)
                    .ToList();
                received[symbol * groups + g] = Gray(energies.IndexOf(energies.Max()));
            }
        }

        var gross = 2 * groups * Rate / profile.SymbolSamples;
        return Summary(profile.Name, gross, data, received);
    }

    // ---- multi-carrier DQPSK ----

    private static int[] PskData(Psk profile, int seed)
    {
        var random = new Random(200 + seed);
        return Enumerable.Range(0, Seconds * Rate / PskSymbol * profile.Carriers).Select(_ => random.Next(4)).ToArray();
    }

    private static short[] ModulatePsk(Psk profile, int[] data)
    {
        var symbols = data.Length / profile.Carriers;
        var samples = new double[(symbols + 1) * PskSymbol]; // one extra symbol as phase reference
        var start = new Random(7);
        var phase = Enumerable.Range(0, profile.Carriers).Select(_ => start.NextDouble() * 2 * Math.PI).ToArray();
        for (var symbol = 0; symbol <= symbols; symbol++)
        {
            for (var c = 0; c < profile.Carriers; c++)
            {
                if (symbol > 0)
                    phase[c] += Math.PI / 4 + Math.PI / 2 * Gray(data[(symbol - 1) * profile.Carriers + c]);
                for (var n = 0; n < PskSymbol; n++)
                    samples[symbol * PskSymbol + n] += Math.Cos(2 * Math.PI * Carrier(c) * (n - PskGuard) / Rate + phase[c]);
            }
        }

        return Normalize(samples);
    }

    private static string AnalyzePsk(Psk profile, int[] data, short[] audio)
    {
        var received = new int[data.Length];
        var previous = new System.Numerics.Complex[profile.Carriers];
        var symbols = data.Length / profile.Carriers;
        for (var symbol = 0; symbol <= symbols; symbol++)
        {
            for (var c = 0; c < profile.Carriers; c++)
            {
                // Start the window slightly inside the guard to tolerate timing error.
                var value = Correlate(audio, symbol * PskSymbol + PskGuard - 8, PskSymbol - PskGuard, Carrier(c));
                if (symbol > 0)
                {
                    var delta = (value * System.Numerics.Complex.Conjugate(previous[c])).Phase;
                    var quadrant = (int)Math.Floor((delta + 2 * Math.PI) % (2 * Math.PI) / (Math.PI / 2));
                    received[(symbol - 1) * profile.Carriers + c] = Gray(quadrant & 3);
                }

                previous[c] = value;
            }
        }

        return Summary(profile.Name, 2 * profile.Carriers * Rate / PskSymbol, data, received);
    }

    // ---- shared ----

    // The same bit-pair to tone mapping as the block modem (its own inverse).
    private static int Gray(int value) => value switch { 2 => 3, 3 => 2, _ => value };

    private static System.Numerics.Complex Correlate(short[] audio, int start, int length, double frequency)
    {
        double re = 0, im = 0;
        for (var n = 0; n < length; n++)
        {
            var at = start + n;
            if (at < 0 || at >= audio.Length)
                continue;
            var angle = 2 * Math.PI * frequency * n / Rate;
            re += audio[at] * Math.Cos(angle);
            im -= audio[at] * Math.Sin(angle);
        }

        return new System.Numerics.Complex(re, im);
    }

    private static string Summary(string name, int bitsPerSecond, int[] sent, int[] received)
    {
        var bitErrors = sent.Zip(received).Sum(p => System.Numerics.BitOperations.PopCount((uint)(p.First ^ p.Second)));
        var badBytes = 0;
        var bytes = sent.Length / 4;
        for (var i = 0; i < bytes; i++)
        {
            if (!sent.AsSpan(i * 4, 4).SequenceEqual(received.AsSpan(i * 4, 4)))
                badBytes++;
        }

        return $"{name,-24} {bitsPerSecond,5} bit/s: bit errors {100.0 * bitErrors / (2 * sent.Length):F2}%, bad bytes {100.0 * badBytes / bytes:F2}%";
    }

    private static short[] Normalize(double[] samples)
    {
        var peak = samples.Max(Math.Abs);
        return samples.Select(s => (short)Math.Round(s / peak * 0.6 * short.MaxValue)).ToArray();
    }

    private static short[] Chirp(bool down)
    {
        var (from, to) = down ? (2_500.0, 500.0) : (500.0, 2_500.0);
        var duration = MarkerSamples / (double)Rate;
        return Enumerable.Range(0, MarkerSamples).Select(n =>
        {
            var t = n / (double)Rate;
            return (short)(0.6 * short.MaxValue * Math.Sin(2 * Math.PI * (from * t + (to - from) * t * t / (2 * duration))));
        }).ToArray();
    }

    /// <summary>Best normalised cross-correlation of the marker in [from, to).</summary>
    private static (int Position, double Score) FindMarker(short[] audio, short[] marker, int from, int to)
    {
        from = Math.Max(0, from);
        to = Math.Min(to, audio.Length - marker.Length);
        var markerEnergy = marker.Sum(s => (double)s * s);
        var best = (Position: from, Score: 0.0);
        var energy = 0.0;
        for (var n = from; n < from + marker.Length && n < audio.Length; n++)
            energy += (double)audio[n] * audio[n];

        for (var at = from; at < to; at++)
        {
            double dot = 0;
            for (var n = 0; n < marker.Length; n++)
                dot += (double)audio[at + n] * marker[n];
            if (energy > 1)
            {
                var score = Math.Abs(dot) / Math.Sqrt(energy * markerEnergy);
                if (score > best.Score)
                    best = (at, score);
            }

            energy += (double)audio[at + marker.Length] * audio[at + marker.Length] - (double)audio[at] * audio[at];
        }

        return best;
    }
}
