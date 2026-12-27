using System.Security.Cryptography;
using System.Text.Json;

namespace Diburit.Core.Transfer;

public static class FileTransferPacketizer
{
    public const int DefaultChunkSizeBytes = 256;
    public const int MaximumChunkSizeBytes = 1_024;
    public const long DefaultMaximumFileBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static PreparedTransfer Create(
        ReadOnlyMemory<byte> content,
        string fileName,
        int chunkSizeBytes = DefaultChunkSizeBytes,
        long maximumFileBytes = DefaultMaximumFileBytes,
        Guid? transferId = null)
    {
        if (maximumFileBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumFileBytes));

        if (content.Length > maximumFileBytes)
            throw new ArgumentOutOfRangeException(nameof(content), "File exceeds the configured transfer limit.");

        if (chunkSizeBytes is < 1 or > MaximumChunkSizeBytes)
            throw new ArgumentOutOfRangeException(nameof(chunkSizeBytes));

        var safeFileName = GetSafeFileName(fileName);
        var id = transferId ?? Guid.NewGuid();
        if (id == Guid.Empty)
            throw new ArgumentException("Transfer ID cannot be empty.", nameof(transferId));

        var packetCount = checked((uint)Math.Max(
            1L,
            ((long)content.Length + chunkSizeBytes - 1) / chunkSizeBytes));

        var sha256 = Convert.ToHexString(SHA256.HashData(content.Span)).ToLowerInvariant();
        var manifest = new TransferManifest(
            id,
            safeFileName,
            content.Length,
            chunkSizeBytes,
            packetCount,
            sha256);

        var frames = new List<TransferFrame>(checked((int)packetCount + 1));
        var manifestPayload = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        frames.Add(new TransferFrame(TransferFrameType.Manifest, id, 0, packetCount, manifestPayload));

        for (uint sequence = 0; sequence < packetCount; sequence++)
        {
            var offset = checked((int)sequence * chunkSizeBytes);
            var length = Math.Min(chunkSizeBytes, content.Length - offset);
            frames.Add(new TransferFrame(
                TransferFrameType.Data,
                id,
                sequence,
                packetCount,
                content.Slice(offset, length).ToArray()));
        }

        return new PreparedTransfer(manifest, frames);
    }

    public static string GetSafeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("File name is required.", nameof(fileName));

        var normalized = fileName.Trim().Replace('\\', '/');
        var safeName = Path.GetFileName(normalized);

        if (string.IsNullOrWhiteSpace(safeName) ||
            safeName is "." or ".." ||
            safeName.Length > 180 ||
            safeName.Any(char.IsControl) ||
            safeName.IndexOfAny("<>:\"|?*".ToCharArray()) >= 0)
        {
            throw new ArgumentException("File name contains unsupported characters.", nameof(fileName));
        }

        return safeName;
    }
}
