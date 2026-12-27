using System.Security.Cryptography;

namespace Diburit.Core.Transfer;

public sealed class TransferAcknowledgementTracker
{
    private readonly Guid _transferId;
    private readonly Dictionary<uint, PendingFrame> _pending = new();

    public TransferAcknowledgementTracker(Guid transferId)
    {
        if (transferId == Guid.Empty)
            throw new ArgumentException("Transfer ID cannot be empty.", nameof(transferId));

        _transferId = transferId;
    }

    public int PendingCount => _pending.Count;
    public bool IsFullyAcknowledged => _pending.Count == 0;
    public bool IsCompleted { get; private set; }

    public void Track(TransferFrame frame, DateTimeOffset sentAt)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (frame.TransferId != _transferId)
            throw new InvalidOperationException("Frame belongs to a different transfer.");

        if (frame.Type is not (TransferFrameType.Manifest or TransferFrameType.Data))
            throw new ArgumentException("Only manifest and data frames require acknowledgements.", nameof(frame));

        var key = frame.Type == TransferFrameType.Manifest
            ? TransferFrame.ManifestAcknowledgementSequence
            : frame.Sequence;

        if (!_pending.TryAdd(key, new PendingFrame(
            new TransferFrame(frame.Type, frame.TransferId, frame.Sequence, frame.TotalPackets, frame.Payload.ToArray()),
            sentAt)))
        {
            throw new InvalidOperationException("Frame is already being tracked.");
        }
    }

    public bool Acknowledge(TransferFrame acknowledgement)
    {
        ArgumentNullException.ThrowIfNull(acknowledgement);

        if (acknowledgement.Type != TransferFrameType.Acknowledgement ||
            acknowledgement.TransferId != _transferId ||
            acknowledgement.TotalPackets != 0 ||
            acknowledgement.Payload.Length != 0)
        {
            return false;
        }

        return _pending.Remove(acknowledgement.Sequence);
    }

    public TransferRetryBatch GetDueForRetry(
        DateTimeOffset now,
        TimeSpan retryAfter,
        int maximumRetransmissions)
    {
        if (retryAfter <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(retryAfter));

        if (maximumRetransmissions < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumRetransmissions));

        var resend = new List<TransferFrame>();
        var timedOut = new List<uint>();

        foreach (var item in _pending.ToArray())
        {
            var key = item.Key;
            var pending = item.Value;

            if (now < pending.LastSentAt || now - pending.LastSentAt < retryAfter)
                continue;

            if (pending.Retransmissions >= maximumRetransmissions)
            {
                _pending.Remove(key);
                timedOut.Add(key);
                continue;
            }

            pending.Retransmissions++;
            pending.LastSentAt = now;
            resend.Add(pending.Frame);
        }

        return new TransferRetryBatch(resend, timedOut);
    }

    public bool AcceptCompletion(TransferFrame completion, string expectedSha256)
    {
        ArgumentNullException.ThrowIfNull(completion);

        if (completion.Type != TransferFrameType.Complete ||
            completion.TransferId != _transferId ||
            completion.Sequence != 0 ||
            completion.TotalPackets == 0 ||
            completion.Payload.Length != 32 ||
            _pending.Count != 0 ||
            expectedSha256.Length != 64)
        {
            return false;
        }

        byte[] expected;
        try
        {
            expected = Convert.FromHexString(expectedSha256);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(completion.Payload, expected))
            return false;

        IsCompleted = true;
        return true;
    }

    private sealed class PendingFrame(TransferFrame frame, DateTimeOffset sentAt)
    {
        public TransferFrame Frame { get; } = frame;
        public DateTimeOffset LastSentAt { get; set; } = sentAt;
        public int Retransmissions { get; set; }
    }
}
