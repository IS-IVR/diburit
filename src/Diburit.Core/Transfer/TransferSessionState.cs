namespace Diburit.Core.Transfer;

public enum TransferSessionState
{
    Idle,
    Preparing,
    Sending,
    Receiving,
    Verifying,
    Completed,
    Cancelled,
    Failed
}

public sealed record TransferProgress(
    TransferSessionState State,
    long BytesProcessed,
    long? TotalBytes,
    string Message);