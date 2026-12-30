using System.Security.Cryptography;
using System.Text.Json;

namespace Diburit.Core.Transfer;

public sealed class FileTransferReceiver
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly long _maximumFileBytes;
    private ReceiveAssembly? _assembly;

    public FileTransferReceiver(long maximumFileBytes = FileTransferPacketizer.DefaultMaximumFileBytes)
    {
        if (maximumFileBytes <= 0 || maximumFileBytes > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maximumFileBytes));

        _maximumFileBytes = maximumFileBytes;
    }

    public bool IsActive => _assembly is not null;

    public void Reset() => _assembly = null;

    public TransferReceiveResult Accept(TransferFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        return frame.Type switch
        {
            TransferFrameType.Manifest => AcceptManifest(frame),
            TransferFrameType.Data => AcceptData(frame),
            _ => throw new InvalidDataException("Receiver accepts only manifest and data frames.")
        };
    }

    private TransferReceiveResult AcceptManifest(TransferFrame frame)
    {
        var manifest = JsonSerializer.Deserialize<TransferManifest>(frame.Payload, JsonOptions)
            ?? throw new InvalidDataException("Manifest payload is empty or invalid.");

        ValidateManifest(frame, manifest);

        if (_assembly is not null)
        {
            if (_assembly.Manifest.TransferId == manifest.TransferId)
            {
                if (_assembly.Manifest != manifest)
                    throw new InvalidDataException("The active transfer ID was reused with different manifest data.");

                return new TransferReceiveResult(
                    TransferReceiveStatus.ManifestAccepted,
                    new[] { CreateManifestAcknowledgement(manifest.TransferId) },
                    _assembly.ReceivedCount,
                    checked((int)manifest.TotalPackets),
                    _assembly.CompletedFile);
            }
        }

        // A new valid manifest supersedes an unfinished transfer (the sender gave up on it).
        // Keep a completed assembly until a new manifest arrives so a retransmitted
        // final data packet can still receive its ACK and completion response.
        _assembly = new ReceiveAssembly(manifest);
        return new TransferReceiveResult(
            TransferReceiveStatus.ManifestAccepted,
            new[] { CreateManifestAcknowledgement(manifest.TransferId) },
            0,
            checked((int)manifest.TotalPackets),
            null);
    }

    private TransferReceiveResult AcceptData(TransferFrame frame)
    {
        var assembly = _assembly
            ?? throw new InvalidOperationException("A manifest must be received before data packets.");

        if (frame.TransferId != assembly.Manifest.TransferId)
            throw new InvalidDataException("Data frame belongs to a different transfer.");

        if (frame.TotalPackets != assembly.Manifest.TotalPackets ||
            frame.Sequence >= assembly.Manifest.TotalPackets)
        {
            throw new InvalidDataException("Data frame packet numbering does not match the manifest.");
        }

        var expectedLength = GetExpectedPacketLength(assembly.Manifest, frame.Sequence);
        if (frame.Payload.Length != expectedLength)
            throw new InvalidDataException("Data packet length does not match its position in the file.");

        var index = checked((int)frame.Sequence);
        var existing = assembly.Packets[index];
        if (existing is not null)
        {
            if (!existing.AsSpan().SequenceEqual(frame.Payload))
                throw new InvalidDataException("A duplicate packet arrived with different content.");

            return CreateDataResult(assembly, TransferReceiveStatus.DuplicatePacket, frame.Sequence);
        }

        assembly.Packets[index] = frame.Payload.ToArray();
        assembly.ReceivedCount++;

        if (assembly.ReceivedCount == assembly.Packets.Length)
        {
            try
            {
                CompleteAssembly(assembly);
            }
            catch (InvalidDataException)
            {
                _assembly = null; // so that a resend of the file can start cleanly
                throw;
            }
        }

        return CreateDataResult(
            assembly,
            assembly.CompletedFile is null
                ? TransferReceiveStatus.PacketAccepted
                : TransferReceiveStatus.FileCompleted,
            frame.Sequence);
    }

    private static TransferReceiveResult CreateDataResult(
        ReceiveAssembly assembly,
        TransferReceiveStatus status,
        uint sequence)
    {
        var responses = new List<TransferFrame>
        {
            new(
                TransferFrameType.Acknowledgement,
                assembly.Manifest.TransferId,
                sequence,
                0,
                Array.Empty<byte>())
        };

        if (assembly.CompletedFile is not null)
        {
            responses.Add(new TransferFrame(
                TransferFrameType.Complete,
                assembly.Manifest.TransferId,
                0,
                assembly.Manifest.TotalPackets,
                Convert.FromHexString(assembly.Manifest.Sha256)));
        }

        return new TransferReceiveResult(
            status,
            responses,
            assembly.ReceivedCount,
            checked((int)assembly.Manifest.TotalPackets),
            assembly.CompletedFile);
    }

    private static void CompleteAssembly(ReceiveAssembly assembly)
    {
        var manifest = assembly.Manifest;
        var content = new byte[checked((int)manifest.FileLength)];
        var offset = 0;

        foreach (var packet in assembly.Packets)
        {
            if (packet is null)
                throw new InvalidOperationException("Assembly count is inconsistent.");

            packet.CopyTo(content, offset);
            offset += packet.Length;
        }

        if (offset != content.Length)
            throw new InvalidDataException("Reassembled file length does not match the manifest.");

        var expectedHash = Convert.FromHexString(manifest.Sha256);
        var actualHash = SHA256.HashData(content);
        if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
            throw new InvalidDataException("Reassembled file SHA-256 check failed.");

        assembly.CompletedFile = new ReceivedTransferFile(
            manifest.TransferId,
            manifest.FileName,
            content,
            Convert.ToHexString(actualHash).ToLowerInvariant());
    }

    private void ValidateManifest(TransferFrame frame, TransferManifest manifest)
    {
        if (frame.Sequence != 0 ||
            frame.TransferId != manifest.TransferId ||
            frame.TotalPackets != manifest.TotalPackets ||
            manifest.TransferId == Guid.Empty)
        {
            throw new InvalidDataException("Manifest frame and manifest fields do not agree.");
        }

        if (manifest.FileLength < 0 || manifest.FileLength > _maximumFileBytes)
            throw new InvalidDataException("Incoming file exceeds the configured size limit.");

        if (manifest.ChunkSizeBytes is < 1 or > FileTransferPacketizer.MaximumChunkSizeBytes)
            throw new InvalidDataException("Manifest chunk size is invalid.");

        string safeName;
        try
        {
            safeName = FileTransferPacketizer.GetSafeFileName(manifest.FileName);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Manifest file name is invalid.", exception);
        }

        if (safeName != manifest.FileName)
            throw new InvalidDataException("Manifest file name is not a safe base name.");

        if (string.IsNullOrWhiteSpace(manifest.Sha256) ||
            manifest.Sha256.Length != 64 ||
            manifest.Sha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new InvalidDataException("Manifest SHA-256 digest is invalid.");
        }

        var expectedPackets = Math.Max(
            1L,
            (manifest.FileLength + manifest.ChunkSizeBytes - 1) / manifest.ChunkSizeBytes);

        if (manifest.TotalPackets != expectedPackets)
            throw new InvalidDataException("Manifest packet count does not match the file length.");
    }

    private static int GetExpectedPacketLength(TransferManifest manifest, uint sequence)
    {
        var offset = (long)sequence * manifest.ChunkSizeBytes;
        var remaining = manifest.FileLength - offset;
        return checked((int)Math.Clamp(remaining, 0, manifest.ChunkSizeBytes));
    }

    private static TransferFrame CreateManifestAcknowledgement(Guid transferId) =>
        new(
            TransferFrameType.Acknowledgement,
            transferId,
            TransferFrame.ManifestAcknowledgementSequence,
            0,
            Array.Empty<byte>());

    private sealed class ReceiveAssembly(TransferManifest manifest)
    {
        public TransferManifest Manifest { get; } = manifest;
        public byte[]?[] Packets { get; } = new byte[checked((int)manifest.TotalPackets)][];
        public int ReceivedCount { get; set; }
        public ReceivedTransferFile? CompletedFile { get; set; }
    }
}
