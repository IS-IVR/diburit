using System.Threading.Channels;
using Diburit.Core.Transfer;

namespace Diburit.Core.Tests;

/// <summary>Lost messages, foreign frames and abandoned transfers must not break reception.</summary>
public sealed class TransferFaultTests
{
    [Fact]
    public async Task ReceiveAsync_SkipsBadFramesAndStillReceivesTheFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DiburitTests", Guid.NewGuid().ToString("N"));
        try
        {
            var abandoned = FileTransferPacketizer.Create(new byte[500], "old.bin", 100);
            var wanted = FileTransferPacketizer.Create(new byte[] { 1, 2, 3, 4, 5 }, "new.bin", 2);
            var frames = Channel.CreateUnbounded<TransferFrame>();
            var garbage = wanted.Frames[0] with { Payload = "not json"u8.ToArray() };

            foreach (var frame in new[]
                     {
                         wanted.Frames[1],       // data before any manifest
                         garbage,                // unreadable manifest
                         abandoned.Frames[0],    // a transfer the sender gave up on
                         abandoned.Frames[1],
                         wanted.Frames[0],
                         abandoned.Frames[2]     // foreign data during the new transfer
                     }.Concat(wanted.Frames.Skip(1)))
            {
                frames.Writer.TryWrite(frame);
            }

            frames.Writer.Complete();
            var received = new List<ReceivedFileReceipt>();
            var rejected = new List<Exception>();
            await using var session = new ReliableFileTransferSession((_, _) => ValueTask.CompletedTask, directory);

            await session.ReceiveAsync(
                frames.Reader.ReadAllAsync(),
                (receipt, _) => { received.Add(receipt); return ValueTask.CompletedTask; },
                rejected.Add);

            Assert.Equal(3, rejected.Count);
            var file = Assert.Single(received);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, await File.ReadAllBytesAsync(file.FullPath));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SendFileAsync_AsksAgainWhenTheCompletionIsLost()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DiburitTests", Guid.NewGuid().ToString("N"));
        ReliableFileTransferSession? sender = null;
        ReliableFileTransferSession? receiver = null;
        var lost = 0;
        try
        {
            sender = new ReliableFileTransferSession(
                async (frame, token) => await receiver!.ProcessIncomingFrameAsync(frame, token), directory);
            receiver = new ReliableFileTransferSession(
                async (frame, token) =>
                {
                    if (frame.Type == TransferFrameType.Complete && Interlocked.Exchange(ref lost, 1) == 0)
                        return;
                    await sender.ProcessIncomingFrameAsync(frame, token);
                },
                directory);

            var result = await sender.SendFileAsync(
                new byte[] { 7, 8, 9 }, "once.bin", completionTimeout: TimeSpan.FromMilliseconds(100));

            Assert.Equal(1, result.RetransmissionCount);
            Assert.Single(Directory.GetFiles(directory)); // the duplicate packet was not saved twice
        }
        finally
        {
            if (sender is not null) await sender.DisposeAsync();
            if (receiver is not null) await receiver.DisposeAsync();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
