namespace Diburit.Core.Transfer;

public enum TransferFrameType : byte
{
    Manifest = 1,
    Data = 2,
    Acknowledgement = 3,
    Complete = 4
}

/// <summary>
/// A transport-independent transfer frame. The audio modem is responsible only
/// for moving the encoded bytes; this protocol owns ordering and integrity.
/// </summary>
public sealed record TransferFrame(
    TransferFrameType Type,
    Guid TransferId,
    uint Sequence,
    uint TotalPackets,
    byte[] Payload)
{
    public const uint ManifestAcknowledgementSequence = uint.MaxValue;
}

public sealed record TransferManifest(
    Guid TransferId,
    string FileName,
    long FileLength,
    int ChunkSizeBytes,
    uint TotalPackets,
    string Sha256);

public sealed record PreparedTransfer(
    TransferManifest Manifest,
    IReadOnlyList<TransferFrame> Frames);

public enum TransferReceiveStatus
{
    ManifestAccepted,
    PacketAccepted,
    DuplicatePacket,
    FileCompleted
}

public sealed record ReceivedTransferFile(
    Guid TransferId,
    string FileName,
    byte[] Content,
    string Sha256);

public sealed record TransferReceiveResult(
    TransferReceiveStatus Status,
    IReadOnlyList<TransferFrame> ResponseFrames,
    int ReceivedPackets,
    int TotalPackets,
    ReceivedTransferFile? CompletedFile);

public sealed record TransferRetryBatch(
    IReadOnlyList<TransferFrame> FramesToResend,
    IReadOnlyList<uint> TimedOutSequences);
