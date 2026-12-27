using System.Threading.Channels;
using Diburit.Core.Transfer;

namespace Diburit.Core.Tests;

public sealed class ReliableFileTransferSessionTests
{
    [Fact]
    public async Task ReliableSessions_TransferAndPersistFileWithRetransmission()
    {
        var senderToReceiver = Channel.CreateUnbounded<TransferFrame>();
        var receiverToSender = Channel.CreateUnbounded<TransferFrame>();
        var senderDirectory = CreateTemporaryDirectory();
        var receiverDirectory = CreateTemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        var receivedFile = new TaskCompletionSource<ReceivedFileReceipt>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var droppedFirstData = 0;

        await using var sender = new ReliableFileTransferSession(
            async (frame, token) =>
            {
                if (frame.Type == TransferFrameType.Data &&
                    Interlocked.CompareExchange(ref droppedFirstData, 1, 0) == 0)
                {
                    return;
                }

                await senderToReceiver.Writer.WriteAsync(frame, token);
            },
            senderDirectory);

        await using var receiver = new ReliableFileTransferSession(
            async (frame, token) => await receiverToSender.Writer.WriteAsync(frame, token),
            receiverDirectory);

        var senderPump = PumpSenderAcksAsync(receiverToSender.Reader, sender, cancellation.Token);
        var receiverPump = PumpForCompletionAsync(senderToReceiver.Reader, receiver, receivedFile, cancellation.Token);
        var content = Enumerable.Range(0, 777).Select(index => (byte)(index * 43)).ToArray();

        try
        {
            var result = await sender.SendFileAsync(
                content,
                "בדיקת-העברה.bin",
                chunkSizeBytes: 128,
                acknowledgementTimeout: TimeSpan.FromMilliseconds(120),
                completionTimeout: TimeSpan.FromSeconds(3),
                maximumRetransmissions: 2,
                cancellationToken: cancellation.Token);

            var receipt = await receivedFile.Task.WaitAsync(TimeSpan.FromSeconds(2), cancellation.Token);
            Assert.Equal(1, result.RetransmissionCount);
            Assert.Equal(7, result.DataPacketCount);
            Assert.Equal(content.LongLength, receipt.FileLength);
            Assert.Equal("בדיקת-העברה.bin", receipt.FileName);
            Assert.Equal(content, await File.ReadAllBytesAsync(receipt.FullPath, cancellation.Token));
            Assert.Equal(result.Sha256, receipt.Sha256);
        }
        finally
        {
            cancellation.Cancel();
            await IgnoreCancellation(senderPump);
            await IgnoreCancellation(receiverPump);
            senderToReceiver.Writer.TryComplete();
            receiverToSender.Writer.TryComplete();
            DeleteDirectory(senderDirectory);
            DeleteDirectory(receiverDirectory);
        }
    }

    [Fact]
    public async Task ReliableSessions_AcceptASecondFileAfterFirstTransferCompletes()
    {
        var senderToReceiver = Channel.CreateUnbounded<TransferFrame>();
        var receiverToSender = Channel.CreateUnbounded<TransferFrame>();
        var senderDirectory = CreateTemporaryDirectory();
        var receiverDirectory = CreateTemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        var received = Channel.CreateUnbounded<ReceivedFileReceipt>();

        await using var sender = new ReliableFileTransferSession(
            async (frame, token) => await senderToReceiver.Writer.WriteAsync(frame, token),
            senderDirectory);
        await using var receiver = new ReliableFileTransferSession(
            async (frame, token) => await receiverToSender.Writer.WriteAsync(frame, token),
            receiverDirectory);

        var senderPump = PumpSenderAcksAsync(receiverToSender.Reader, sender, cancellation.Token);
        var receiverPump = PumpToChannelAsync(senderToReceiver.Reader, receiver, received.Writer, cancellation.Token);

        try
        {
            var first = new byte[] { 1, 2, 3, 4 };
            var second = new byte[] { 9, 8, 7, 6, 5 };
            await sender.SendFileAsync(first, "first.bin", chunkSizeBytes: 4,
                acknowledgementTimeout: TimeSpan.FromSeconds(2), completionTimeout: TimeSpan.FromSeconds(2),
                cancellationToken: cancellation.Token);
            await sender.SendFileAsync(second, "second.bin", chunkSizeBytes: 3,
                acknowledgementTimeout: TimeSpan.FromSeconds(2), completionTimeout: TimeSpan.FromSeconds(2),
                cancellationToken: cancellation.Token);

            var firstReceipt = await received.Reader.ReadAsync(cancellation.Token);
            var secondReceipt = await received.Reader.ReadAsync(cancellation.Token);
            Assert.Equal(first, await File.ReadAllBytesAsync(firstReceipt.FullPath, cancellation.Token));
            Assert.Equal(second, await File.ReadAllBytesAsync(secondReceipt.FullPath, cancellation.Token));
        }
        finally
        {
            cancellation.Cancel();
            await IgnoreCancellation(senderPump);
            await IgnoreCancellation(receiverPump);
            senderToReceiver.Writer.TryComplete();
            receiverToSender.Writer.TryComplete();
            DeleteDirectory(senderDirectory);
            DeleteDirectory(receiverDirectory);
        }
    }

    private static async Task PumpForCompletionAsync(
        ChannelReader<TransferFrame> source,
        ReliableFileTransferSession destination,
        TaskCompletionSource<ReceivedFileReceipt> completion,
        CancellationToken cancellationToken)
    {
        await foreach (var frame in source.ReadAllAsync(cancellationToken))
        {
            var receipt = await destination.ProcessIncomingFrameAsync(frame, cancellationToken);
            if (receipt is not null)
                completion.TrySetResult(receipt);
        }
    }

    private static async Task PumpToChannelAsync(
        ChannelReader<TransferFrame> source,
        ReliableFileTransferSession destination,
        ChannelWriter<ReceivedFileReceipt> received,
        CancellationToken cancellationToken)
    {
        await foreach (var frame in source.ReadAllAsync(cancellationToken))
        {
            var receipt = await destination.ProcessIncomingFrameAsync(frame, cancellationToken);
            if (receipt is not null)
                await received.WriteAsync(receipt, cancellationToken);
        }
    }

    private static async Task PumpSenderAcksAsync(
        ChannelReader<TransferFrame> source,
        ReliableFileTransferSession destination,
        CancellationToken cancellationToken)
    {
        await foreach (var frame in source.ReadAllAsync(cancellationToken))
            await destination.ProcessIncomingFrameAsync(frame, cancellationToken);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "DiburitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static async Task IgnoreCancellation(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
    }
}
