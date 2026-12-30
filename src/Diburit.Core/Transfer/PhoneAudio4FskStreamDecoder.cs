using System.Runtime.InteropServices;

namespace Diburit.Core.Transfer;

/// <summary>
/// Incremental 4-FSK decoder for live PCM streams. It scans each possible preamble
/// offset once, waits for the frame header to learn the exact frame size, and only
/// then invokes the validated batch decoder. Memory use is bounded by the maximum
/// protocol frame size plus a partial preamble/header.
/// </summary>
public sealed class PhoneAudio4FskStreamDecoder
{
    private const int PreambleSamples =
        FourTonePhoneAudioModemProfile.PreambleSymbolCount *
        FourTonePhoneAudioModemProfile.SamplesPerSymbol;

    private readonly List<short> _samples = new();
    private readonly int _maximumBufferedSamples;
    private int _nextSearchOffset;
    private int? _candidateStart;
    private bool _candidateRefined;

    public PhoneAudio4FskStreamDecoder()
    {
        const int maximumFrameSymbols =
            FourTonePhoneAudioModemProfile.PreambleSymbolCount +
            16 + 8 + 8 + 8 + (TransferFrameCodec.MaximumFrameLength * 4);

        _maximumBufferedSamples = checked(
            maximumFrameSymbols * FourTonePhoneAudioModemProfile.SamplesPerSymbol +
            PreambleSamples +
            FourTonePhoneAudioModemProfile.SearchStrideSamples);
    }

    /// <summary>Number of samples currently retained while a frame is being assembled.</summary>
    public int BufferedSampleCount => _samples.Count;

    /// <summary>Number of candidate frames rejected because their header, signal, or CRC was invalid.</summary>
    public long RejectedFrameCount { get; private set; }

    /// <summary>
    /// Appends another PCM block and returns every complete frame found in it.
    /// Blocks may split symbols, headers, or frames at arbitrary sample boundaries.
    /// </summary>
    public IReadOnlyList<TransferFrame> Append(ReadOnlySpan<short> pcm)
    {
        if (pcm.IsEmpty)
            return Array.Empty<TransferFrame>();

        if (pcm.Length > _maximumBufferedSamples - _samples.Count)
        {
            throw new InvalidDataException(
                "The incoming PCM block exceeds the bounded modem decoder buffer.");
        }

        for (var index = 0; index < pcm.Length; index++)
            _samples.Add(pcm[index]);

        var decodedFrames = new List<TransferFrame>();

        while (true)
        {
            if (_candidateStart is null)
            {
                if (!TryFindNextCandidate())
                {
                    CompactScannedPrefix();
                    break;
                }
            }

            var candidateStart = _candidateStart!.Value;
            var buffered = CollectionsMarshal.AsSpan(_samples);
            if (!_candidateRefined)
            {
                // Refinement looks one symbol ahead, so wait until those samples arrived.
                if (buffered.Length < candidateStart + PreambleSamples + FourTonePhoneAudioModemProfile.SamplesPerSymbol)
                    break;

                candidateStart = PhoneAudio4FskDemodulator.RefineStart(buffered, candidateStart);
                _candidateStart = candidateStart;
                _candidateRefined = true;
            }

            var headerStatus = PhoneAudio4FskDemodulator.TryReadFrameSampleCountAt(
                buffered,
                candidateStart,
                out var requiredFrameSamples);

            if (headerStatus == FrameSampleCountStatus.NeedMoreSamples)
                break;

            if (headerStatus == FrameSampleCountStatus.InvalidHeader)
            {
                RejectedFrameCount++;
                _nextSearchOffset = candidateStart + FourTonePhoneAudioModemProfile.SearchStrideSamples;
                _candidateStart = null;
                continue;
            }

            var frameEnd = checked(candidateStart + requiredFrameSamples);
            if (_samples.Count < frameEnd)
                break;

            TransferFrame? frame = null;
            try
            {
                var framePcm = CollectionsMarshal.AsSpan(_samples)
                    .Slice(candidateStart, requiredFrameSamples);
                if (PhoneAudio4FskDemodulator.TryDecodeFrame(
                        framePcm,
                        out frame,
                        out _,
                        maximumSearchSamples: 0) &&
                    frame is not null)
                {
                    decodedFrames.Add(frame);
                }
                else
                {
                    RejectedFrameCount++;
                }
            }
            catch (InvalidDataException)
            {
                RejectedFrameCount++;
            }

            _samples.RemoveRange(0, frameEnd);
            _candidateStart = null;
            _nextSearchOffset = 0;
        }

        return decodedFrames;
    }

    /// <summary>Clears buffered samples and search state without changing lifetime counters.</summary>
    public void Reset()
    {
        _samples.Clear();
        _nextSearchOffset = 0;
        _candidateStart = null;
    }

    private bool TryFindNextCandidate()
    {
        var samples = CollectionsMarshal.AsSpan(_samples);
        var latestStart = samples.Length - PreambleSamples;

        while (_nextSearchOffset <= latestStart)
        {
            var candidate = _nextSearchOffset;
            _nextSearchOffset += FourTonePhoneAudioModemProfile.SearchStrideSamples;

            if (PhoneAudio4FskDemodulator.ScorePreambleAt(samples, candidate) >=
                FourTonePhoneAudioModemProfile.MinimumPreambleMatches)
            {
                _candidateStart = candidate;
                _candidateRefined = false;
                return true;
            }
        }

        return false;
    }

    private void CompactScannedPrefix()
    {
        // Preserve the first not-yet-tested candidate position and enough following
        // samples for its complete preamble to arrive in a later PCM block.
        var maximumDiscard = Math.Max(0, _samples.Count - PreambleSamples + 1);
        var discard = Math.Min(_nextSearchOffset, maximumDiscard);
        if (discard <= 0)
            return;

        _samples.RemoveRange(0, discard);
        _nextSearchOffset -= discard;
    }
}

internal enum FrameSampleCountStatus
{
    NeedMoreSamples,
    InvalidHeader,
    Ready
}
