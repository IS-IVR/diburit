using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Diburit.Core.Transfer;

/// <summary>
/// Reliable stop-and-wait file transfer coordinator. It handles manifest/data ACKs,
/// retransmits timed-out frames, validates the final completion digest, and safely
/// persists fully verified incoming files. Audio/network I/O is supplied as a delegate.
/// </summary>
public sealed class ReliableFileTransferSession : IAsyncDisposable
{
    private readonly Func<TransferFrame, CancellationToken, ValueTask> _sendFrame;
    private readonly FileTransferReceiver _receiver;
    private readonly string _destinationDirectory;
    private readonly ConcurrentDictionary<(Guid TransferId, uint Sequence), TaskCompletionSource<TransferFrame>> _pendingAcknowledgements = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<TransferFrame>> _pendingCompletions = new();
    private readonly HashSet<Guid> _savedIncomingTransfers = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly SemaphoreSlim _sendFrameGate = new(1, 1);
    private readonly SemaphoreSlim _receiveGate = new(1, 1);
    private bool _disposed;

    public ReliableFileTransferSession(
        Func<TransferFrame, CancellationToken, ValueTask> sendFrame,
        string destinationDirectory,
        FileTransferReceiver? receiver = null)
    {
        _sendFrame = sendFrame ?? throw new ArgumentNullException(nameof(sendFrame));
        if (string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("A destination directory is required.", nameof(destinationDirectory));

        _destinationDirectory = Path.GetFullPath(destinationDirectory);
        _receiver = receiver ?? new FileTransferReceiver();
    }

    public int PendingAcknowledgementCount => _pendingAcknowledgements.Count;

    /// <summary>
    /// Sends a prepared file one frame at a time and waits for an ACK before continuing.
    /// The default 35-second ACK timeout accommodates the current low-rate 4-FSK profile.
    /// </summary>
    public async Task<TransferSendResult> SendFileAsync(
        ReadOnlyMemory<byte> content,
        string fileName,
        int chunkSizeBytes = FileTransferPacketizer.DefaultChunkSizeBytes,
        TimeSpan? acknowledgementTimeout = null,
        TimeSpan? completionTimeout = null,
        int maximumRetransmissions = 3,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var ackTimeout = acknowledgementTimeout ?? TimeSpan.FromSeconds(35);
        var completeTimeout = completionTimeout ?? TimeSpan.FromSeconds(35);
        if (ackTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(acknowledgementTimeout));
        if (completeTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(completionTimeout));
        if (maximumRetransmissions is < 0 or > 10)
            throw new ArgumentOutOfRangeException(nameof(maximumRetransmissions));

        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var prepared = FileTransferPacketizer.Create(content, fileName, chunkSizeBytes);
            var tracker = new TransferAcknowledgementTracker(prepared.Manifest.TransferId);
            var completionSource = new TaskCompletionSource<TransferFrame>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            if (!_pendingCompletions.TryAdd(prepared.Manifest.TransferId, completionSource))
                throw new InvalidOperationException("A completion waiter already exists for this transfer.");

            var retransmissions = 0;
            try
            {
                foreach (var frame in prepared.Frames)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var acknowledgementSequence = frame.Type == TransferFrameType.Manifest
                        ? TransferFrame.ManifestAcknowledgementSequence
                        : frame.Sequence;
                    var key = (frame.TransferId, acknowledgementSequence);
                    var acknowledgementSource = new TaskCompletionSource<TransferFrame>(
                        TaskCreationOptions.RunContinuationsAsynchronously);

                    if (!_pendingAcknowledgements.TryAdd(key, acknowledgementSource))
                        throw new InvalidOperationException("An acknowledgement waiter already exists for this frame.");

                    tracker.Track(frame, DateTimeOffset.UtcNow);
                    var frameToSend = frame;
                    try
                    {
                        while (true)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (acknowledgementSource.Task.IsCompleted)
                            {
                                var earlyAcknowledgement = await acknowledgementSource.Task.ConfigureAwait(false);
                                if (!tracker.Acknowledge(earlyAcknowledgement))
                                    throw new InvalidDataException("The peer returned an invalid frame acknowledgement.");
                                break;
                            }

                            await SendFrameSerializedAsync(frameToSend, cancellationToken).ConfigureAwait(false);
                            try
                            {
                                var acknowledgement = await acknowledgementSource.Task
                                    .WaitAsync(ackTimeout, cancellationToken)
                                    .ConfigureAwait(false);

                                if (!tracker.Acknowledge(acknowledgement))
                                    throw new InvalidDataException("The peer returned an invalid frame acknowledgement.");
                                break;
                            }
                            catch (TimeoutException)
                            {
                                var retry = tracker.GetDueForRetry(
                                    DateTimeOffset.UtcNow.Add(ackTimeout),
                                    ackTimeout,
                                    maximumRetransmissions);

                                if (retry.TimedOutSequences.Contains(acknowledgementSequence))
                                {
                                    throw new TimeoutException(
                                        $"Frame {acknowledgementSequence} was not acknowledged after " +
                                        $"{maximumRetransmissions} retransmissions.");
                                }

                                if (retry.FramesToResend.Count != 1)
                                    throw new InvalidOperationException("The retry tracker did not return the expected frame.");

                                frameToSend = retry.FramesToResend[0];
                                retransmissions++;
                            }
                        }
                    }
                    finally
                    {
                        _pendingAcknowledgements.TryRemove(key, out _);
                    }
                }

                TransferFrame completion;
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        completion = await completionSource.Task
                            .WaitAsync(completeTimeout, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    }
                    catch (TimeoutException) when (attempt < maximumRetransmissions)
                    {
                        // The completion was probably lost. A duplicate of the last packet
                        // makes the receiver repeat its ACK and completion.
                        retransmissions++;
                        await SendFrameSerializedAsync(prepared.Frames[^1], cancellationToken).ConfigureAwait(false);
                    }
                }

                if (!tracker.AcceptCompletion(completion, prepared.Manifest.Sha256))
                    throw new InvalidDataException("The remote completion message does not match the sent file.");

                return new TransferSendResult(
                    prepared.Manifest.TransferId,
                    checked((int)prepared.Manifest.TotalPackets),
                    retransmissions,
                    prepared.Manifest.FileLength,
                    prepared.Manifest.Sha256);
            }
            finally
            {
                _pendingCompletions.TryRemove(prepared.Manifest.TransferId, out _);
            }
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>
    /// Processes one received frame. ACK and completion frames satisfy outgoing waits;
    /// manifest/data frames are assembled, acknowledged, and saved after hash validation.
    /// </summary>
    public async Task<ReceivedFileReceipt?> ProcessIncomingFrameAsync(
        TransferFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();

        if (frame.Type == TransferFrameType.Acknowledgement)
        {
            var key = (frame.TransferId, frame.Sequence);
            if (_pendingAcknowledgements.TryGetValue(key, out var acknowledgementSource))
                acknowledgementSource.TrySetResult(frame);
            return null;
        }

        if (frame.Type == TransferFrameType.Complete)
        {
            if (_pendingCompletions.TryGetValue(frame.TransferId, out var completionSource))
                completionSource.TrySetResult(frame);
            return null;
        }

        if (frame.Type is not (TransferFrameType.Manifest or TransferFrameType.Data))
            throw new InvalidDataException("Unsupported incoming transfer frame type.");

        await _receiveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = _receiver.Accept(frame);
            foreach (var response in result.ResponseFrames.Where(item => item.Type == TransferFrameType.Acknowledgement))
                await SendFrameSerializedAsync(response, cancellationToken).ConfigureAwait(false);

            ReceivedFileReceipt? receipt = null;
            if (result.CompletedFile is not null)
            {
                var completedFile = result.CompletedFile;
                if (_savedIncomingTransfers.Add(completedFile.TransferId))
                {
                    try
                    {
                        var savedPath = await ReceivedFileStore.SaveAsync(
                            completedFile,
                            _destinationDirectory,
                            overwrite: false,
                            cancellationToken).ConfigureAwait(false);

                        receipt = new ReceivedFileReceipt(
                            completedFile.TransferId,
                            completedFile.FileName,
                            savedPath,
                            completedFile.Content.LongLength,
                            completedFile.Sha256);
                    }
                    catch
                    {
                        _savedIncomingTransfers.Remove(completedFile.TransferId);
                        throw;
                    }
                }

                foreach (var response in result.ResponseFrames.Where(item => item.Type == TransferFrameType.Complete))
                    await SendFrameSerializedAsync(response, cancellationToken).ConfigureAwait(false);
            }

            return receipt;
        }
        finally
        {
            _receiveGate.Release();
        }
    }

    /// <summary>
    /// Runs the receive pipeline until the frame source ends. A corrupt, foreign or out-of-order
    /// frame (or a failed save) is reported and skipped; it never ends the loop.
    /// </summary>
    public async Task ReceiveAsync(
        IAsyncEnumerable<TransferFrame> frames,
        Func<ReceivedFileReceipt, CancellationToken, ValueTask> onFileReceived,
        Action<Exception>? onFrameRejected = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(onFileReceived);

        await foreach (var frame in frames.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            ReceivedFileReceipt? receipt;
            try
            {
                receipt = await ProcessIncomingFrameAsync(frame, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is InvalidDataException or InvalidOperationException or JsonException
                    or IOException or UnauthorizedAccessException
                && exception is not ObjectDisposedException)
            {
                onFrameRejected?.Invoke(exception);
                continue;
            }

            if (receipt is not null)
                await onFileReceived(receipt, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        await _sendGate.WaitAsync().ConfigureAwait(false);
        await _receiveGate.WaitAsync().ConfigureAwait(false);
        await _sendFrameGate.WaitAsync().ConfigureAwait(false);
        _sendFrameGate.Release();
        _receiveGate.Release();
        _sendGate.Release();
        _sendGate.Dispose();
        _sendFrameGate.Dispose();
        _receiveGate.Dispose();
        GC.SuppressFinalize(this);
    }

    private async ValueTask SendFrameSerializedAsync(TransferFrame frame, CancellationToken cancellationToken)
    {
        await _sendFrameGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _sendFrame(frame, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendFrameGate.Release();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}

public sealed record TransferSendResult(
    Guid TransferId,
    int DataPacketCount,
    int RetransmissionCount,
    long FileLength,
    string Sha256);

public sealed record ReceivedFileReceipt(
    Guid TransferId,
    string FileName,
    string FullPath,
    long FileLength,
    string Sha256);
