using System.Security.Cryptography;
using System.Text.Json;
using Diburit.Core.Transfer;

namespace Diburit.Core.Tests;

public sealed class FileTransferProtocolTests
{
    [Fact]
    public void FrameCodec_RoundTripsDataFrame()
    {
        var frame = new TransferFrame(TransferFrameType.Data, Guid.NewGuid(), 2, 5, new byte[] { 1, 2, 3, 4 });
        var decoded = TransferFrameCodec.Decode(TransferFrameCodec.Encode(frame));

        Assert.Equal(frame.Type, decoded.Type);
        Assert.Equal(frame.TransferId, decoded.TransferId);
        Assert.Equal(frame.Sequence, decoded.Sequence);
        Assert.Equal(frame.TotalPackets, decoded.TotalPackets);
        Assert.Equal(frame.Payload, decoded.Payload);
    }

    [Fact]
    public void FrameCodec_RejectsCorruptedPayload()
    {
        var encoded = TransferFrameCodec.Encode(new TransferFrame(
            TransferFrameType.Data, Guid.NewGuid(), 0, 1, new byte[] { 10, 20, 30 }));
        encoded[TransferFrameCodec.HeaderLength] ^= 0x40;

        Assert.Throws<InvalidDataException>(() => TransferFrameCodec.Decode(encoded));
    }

    [Fact]
    public void FrameCodec_RejectsInvalidPacketNumber()
    {
        var frame = new TransferFrame(TransferFrameType.Data, Guid.NewGuid(), 1, 1, new byte[] { 1 });

        Assert.Throws<InvalidDataException>(() => TransferFrameCodec.Encode(frame));
    }

    [Fact]
    public void Packetizer_CreatesManifestAndBoundedPackets()
    {
        var bytes = Enumerable.Range(0, 600).Select(value => (byte)value).ToArray();
        var transfer = FileTransferPacketizer.Create(bytes, @"C:\temp\מסמך.bin", 256, transferId: Guid.NewGuid());

        Assert.Equal("מסמך.bin", transfer.Manifest.FileName);
        Assert.Equal(3u, transfer.Manifest.TotalPackets);
        Assert.Equal(4, transfer.Frames.Count);
        Assert.Equal(TransferFrameType.Manifest, transfer.Frames[0].Type);
        Assert.Equal(new[] { 256, 256, 88 }, transfer.Frames.Skip(1).Select(frame => frame.Payload.Length));
    }

    [Fact]
    public void Packetizer_RepresentsEmptyFileWithOneEmptyPacket()
    {
        var transfer = FileTransferPacketizer.Create(
            ReadOnlyMemory<byte>.Empty,
            "empty.dat",
            transferId: Guid.NewGuid());

        Assert.Equal(1u, transfer.Manifest.TotalPackets);
        Assert.Empty(transfer.Frames[1].Payload);
    }

    [Fact]
    public void Receiver_ReassemblesOutOfOrderPacketsAndVerifiesHash()
    {
        var bytes = RandomNumberGenerator.GetBytes(550);
        var transfer = FileTransferPacketizer.Create(bytes, "data.bin", 200, transferId: Guid.NewGuid());
        var receiver = new FileTransferReceiver();

        var manifestResult = receiver.Accept(transfer.Frames[0]);
        Assert.Equal(TransferFrameType.Acknowledgement, manifestResult.ResponseFrames[0].Type);
        Assert.Equal(TransferFrame.ManifestAcknowledgementSequence, manifestResult.ResponseFrames[0].Sequence);

        receiver.Accept(transfer.Frames[2]);
        receiver.Accept(transfer.Frames[1]);
        var final = receiver.Accept(transfer.Frames[3]);

        Assert.Equal(TransferReceiveStatus.FileCompleted, final.Status);
        Assert.NotNull(final.CompletedFile);
        Assert.Equal("data.bin", final.CompletedFile.FileName);
        Assert.Equal(bytes, final.CompletedFile.Content);
        Assert.Equal(transfer.Manifest.Sha256, final.CompletedFile.Sha256);
        Assert.Contains(final.ResponseFrames, frame => frame.Type == TransferFrameType.Complete);
    }

    [Fact]
    public void Receiver_AcknowledgesIdenticalDuplicateWithoutCountingItTwice()
    {
        var transfer = FileTransferPacketizer.Create(new byte[300], "dup.bin", 200, transferId: Guid.NewGuid());
        var receiver = new FileTransferReceiver();
        receiver.Accept(transfer.Frames[0]);

        var first = receiver.Accept(transfer.Frames[1]);
        var duplicate = receiver.Accept(transfer.Frames[1]);

        Assert.Equal(TransferReceiveStatus.PacketAccepted, first.Status);
        Assert.Equal(TransferReceiveStatus.DuplicatePacket, duplicate.Status);
        Assert.Equal(1, duplicate.ReceivedPackets);
        Assert.Single(duplicate.ResponseFrames);
    }

    [Fact]
    public void Receiver_RejectsConflictingDuplicate()
    {
        var transfer = FileTransferPacketizer.Create(new byte[300], "dup.bin", 200, transferId: Guid.NewGuid());
        var receiver = new FileTransferReceiver();
        receiver.Accept(transfer.Frames[0]);

        var original = transfer.Frames[1];
        var changed = original with { Payload = original.Payload.Select(value => (byte)(value ^ 0xFF)).ToArray() };

        receiver.Accept(original);
        Assert.Throws<InvalidDataException>(() => receiver.Accept(changed));
    }

    [Fact]
    public void Receiver_RejectsFileWhenFinalDigestDoesNotMatch()
    {
        var transfer = FileTransferPacketizer.Create(new byte[] { 1, 2, 3 }, "tampered.bin", transferId: Guid.NewGuid());
        var wrongManifest = transfer.Manifest with { Sha256 = new string('0', 64) };
        var wrongPayload = JsonSerializer.SerializeToUtf8Bytes(
            wrongManifest,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var manifestFrame = transfer.Frames[0] with { Payload = wrongPayload };
        var receiver = new FileTransferReceiver();

        receiver.Accept(manifestFrame);

        Assert.Throws<InvalidDataException>(() => receiver.Accept(transfer.Frames[1]));
    }

    [Fact]
    public void Receiver_RejectsDataBeforeManifest()
    {
        var transfer = FileTransferPacketizer.Create(new byte[] { 1, 2 }, "x.bin", transferId: Guid.NewGuid());
        var receiver = new FileTransferReceiver();

        Assert.Throws<InvalidOperationException>(() => receiver.Accept(transfer.Frames[1]));
    }

    [Fact]
    public void Receiver_RejectsFilesAboveConfiguredLimit()
    {
        var transfer = FileTransferPacketizer.Create(new byte[20], "large.bin", transferId: Guid.NewGuid());
        var receiver = new FileTransferReceiver(maximumFileBytes: 10);

        Assert.Throws<InvalidDataException>(() => receiver.Accept(transfer.Frames[0]));
    }

    [Fact]
    public void AcknowledgementTracker_RetriesOnlyAfterTimeoutAndHonorsRetryLimit()
    {
        var transfer = FileTransferPacketizer.Create(new byte[20], "retry.bin", transferId: Guid.NewGuid());
        var tracker = new TransferAcknowledgementTracker(transfer.Manifest.TransferId);
        var now = DateTimeOffset.UtcNow;
        tracker.Track(transfer.Frames[1], now);

        var early = tracker.GetDueForRetry(now.AddSeconds(1), TimeSpan.FromSeconds(3), maximumRetransmissions: 1);
        Assert.Empty(early.FramesToResend);
        Assert.Empty(early.TimedOutSequences);

        var retry = tracker.GetDueForRetry(now.AddSeconds(3), TimeSpan.FromSeconds(3), maximumRetransmissions: 1);
        Assert.Single(retry.FramesToResend);
        Assert.Empty(retry.TimedOutSequences);

        var timeout = tracker.GetDueForRetry(now.AddSeconds(6), TimeSpan.FromSeconds(3), maximumRetransmissions: 1);
        Assert.Empty(timeout.FramesToResend);
        Assert.Equal(new uint[] { 0 }, timeout.TimedOutSequences);
        Assert.Equal(0, tracker.PendingCount);
    }

    [Fact]
    public void AcknowledgementTracker_RequiresAllAcksAndMatchingFinalDigest()
    {
        var transfer = FileTransferPacketizer.Create(new byte[] { 1, 2, 3 }, "ok.bin", transferId: Guid.NewGuid());
        var tracker = new TransferAcknowledgementTracker(transfer.Manifest.TransferId);
        var now = DateTimeOffset.UtcNow;

        tracker.Track(transfer.Frames[0], now);
        tracker.Track(transfer.Frames[1], now);

        var manifestAck = new TransferFrame(
            TransferFrameType.Acknowledgement,
            transfer.Manifest.TransferId,
            TransferFrame.ManifestAcknowledgementSequence,
            0,
            Array.Empty<byte>());
        var packetAck = new TransferFrame(
            TransferFrameType.Acknowledgement,
            transfer.Manifest.TransferId,
            0,
            0,
            Array.Empty<byte>());

        Assert.True(tracker.Acknowledge(manifestAck));
        var completion = new TransferFrame(
            TransferFrameType.Complete,
            transfer.Manifest.TransferId,
            0,
            transfer.Manifest.TotalPackets,
            Convert.FromHexString(transfer.Manifest.Sha256));

        Assert.False(tracker.AcceptCompletion(completion, transfer.Manifest.Sha256));
        Assert.True(tracker.Acknowledge(packetAck));
        Assert.True(tracker.AcceptCompletion(completion, transfer.Manifest.Sha256));
        Assert.True(tracker.IsCompleted);
    }
}
