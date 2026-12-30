using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Diburit.Core.Transfer.Blocks;

public sealed record BlockManifest(int FileLength, string Sha256, string FileName);

/// <summary>Splits a file into manifest blocks followed by data blocks.</summary>
public static class BlockFile
{
    /// <summary>The 16-bit unit number limits a file to 2 MiB, far above what 100 bit/s can carry.</summary>
    public const int MaximumFileBytes = 65_536 * BlockCodec.UnitBytes;

    internal const byte ManifestVersion = 1;
    internal const int ManifestFixedBytes = 1 + 4 + 32 + 2;

    public static IReadOnlyList<TransferBlock> Create(ReadOnlySpan<byte> content, string fileName, int payloadSize = 64)
    {
        BlockCodec.ParityBytes(payloadSize); // validates the size
        if (content.Length > MaximumFileBytes)
            throw new ArgumentOutOfRangeException(nameof(content), "File exceeds the block transfer limit.");

        var name = Encoding.UTF8.GetBytes(FileTransferPacketizer.GetSafeFileName(fileName));
        var hash = SHA256.HashData(content);
        var tag = BinaryPrimitives.ReadUInt16BigEndian(hash);

        var manifest = new byte[ManifestFixedBytes + name.Length];
        manifest[0] = ManifestVersion;
        BinaryPrimitives.WriteUInt32BigEndian(manifest.AsSpan(1), (uint)content.Length);
        hash.CopyTo(manifest, 5);
        BinaryPrimitives.WriteUInt16BigEndian(manifest.AsSpan(37), (ushort)name.Length);
        name.CopyTo(manifest, ManifestFixedBytes);

        var blocks = new List<TransferBlock>();
        AddBlocks(blocks, BlockKind.Manifest, tag, manifest, payloadSize);
        AddBlocks(blocks, BlockKind.Data, tag, content, payloadSize);
        return blocks;
    }

    private static void AddBlocks(List<TransferBlock> blocks, BlockKind kind, ushort tag, ReadOnlySpan<byte> bytes, int size)
    {
        for (var offset = 0; offset < bytes.Length; offset += size)
        {
            var payload = new byte[size]; // the last block is zero padded
            bytes.Slice(offset, Math.Min(size, bytes.Length - offset)).CopyTo(payload);
            blocks.Add(new TransferBlock(kind, tag, (ushort)(offset / BlockCodec.UnitBytes), payload));
        }
    }
}

public enum BlockAcceptStatus
{
    Accepted,
    Duplicate,
    /// <summary>The block belongs to another file, or its manifest is not acceptable.</summary>
    Ignored,
    Completed,
    /// <summary>All blocks arrived but the SHA-256 does not match; the data blocks were discarded.</summary>
    DigestMismatch
}

/// <summary>
/// Collects the blocks of one file in any order, across as many calls as needed, and releases the
/// file only after its SHA-256 matches. Not thread safe.
/// </summary>
public sealed class BlockFileAssembler
{
    private readonly Dictionary<int, byte[]> _manifestUnits = new();
    private readonly Dictionary<int, byte[]> _dataUnits = new();

    public ushort? FileTag { get; private set; }
    public BlockManifest? Manifest { get; private set; }
    public ReceivedTransferFile? CompletedFile { get; private set; }

    public BlockAcceptStatus Accept(TransferBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        FileTag ??= block.FileTag;
        if (block.FileTag != FileTag)
            return BlockAcceptStatus.Ignored;
        if (CompletedFile is not null)
            return BlockAcceptStatus.Duplicate;

        var units = block.Kind == BlockKind.Manifest ? _manifestUnits : _dataUnits;
        var changed = false;
        for (var index = 0; index < block.Payload.Length / BlockCodec.UnitBytes; index++)
        {
            var unit = block.Unit + index;
            var chunk = block.Payload.AsSpan(index * BlockCodec.UnitBytes, BlockCodec.UnitBytes);
            if (units.TryGetValue(unit, out var existing) && chunk.SequenceEqual(existing))
                continue;

            units[unit] = chunk.ToArray();
            changed = true;
        }

        if (!changed)
            return BlockAcceptStatus.Duplicate;

        if (Manifest is null && block.Kind == BlockKind.Manifest && !TryReadManifest(out var rejected) && rejected)
        {
            _manifestUnits.Clear();
            return BlockAcceptStatus.Ignored;
        }

        return TryComplete();
    }

    /// <summary>Manifest block numbers still needed, for the given block size.</summary>
    public IReadOnlyList<int> MissingManifestBlocks(int payloadSize)
    {
        if (Manifest is not null)
            return Array.Empty<int>();

        var length = BlockFile.ManifestFixedBytes;
        if (TryGetPrefix(_manifestUnits, length, out var header))
            length += BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(37));

        return Missing(_manifestUnits, length, payloadSize);
    }

    /// <summary>Data block numbers still needed. Empty while the manifest (and so the length) is unknown.</summary>
    public IReadOnlyList<int> MissingDataBlocks(int payloadSize) =>
        Manifest is null || CompletedFile is not null
            ? Array.Empty<int>()
            : Missing(_dataUnits, Manifest.FileLength, payloadSize);

    public void Reset()
    {
        _manifestUnits.Clear();
        _dataUnits.Clear();
        FileTag = null;
        Manifest = null;
        CompletedFile = null;
    }

    private BlockAcceptStatus TryComplete()
    {
        if (Manifest is null || !TryGetPrefix(_dataUnits, Manifest.FileLength, out var content))
            return BlockAcceptStatus.Accepted;

        var hash = SHA256.HashData(content);
        if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(Manifest.Sha256)))
        {
            _dataUnits.Clear();
            return BlockAcceptStatus.DigestMismatch;
        }

        CompletedFile = new ReceivedTransferFile(Guid.NewGuid(), Manifest.FileName, content, Manifest.Sha256);
        return BlockAcceptStatus.Completed;
    }

    // Returns false while parts are missing; "rejected" reports a complete but unacceptable manifest.
    private bool TryReadManifest(out bool rejected)
    {
        rejected = false;
        if (!TryGetPrefix(_manifestUnits, BlockFile.ManifestFixedBytes, out var header))
            return false;

        var nameLength = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(37));
        var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        rejected = header[0] != BlockFile.ManifestVersion ||
                   length > BlockFile.MaximumFileBytes ||
                   nameLength is 0 or > 720 ||
                   BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(5)) != FileTag;
        if (rejected || !TryGetPrefix(_manifestUnits, BlockFile.ManifestFixedBytes + nameLength, out var bytes))
            return false;

        string name;
        try
        {
            name = FileTransferPacketizer.GetSafeFileName(
                Encoding.UTF8.GetString(bytes, BlockFile.ManifestFixedBytes, nameLength));
        }
        catch (ArgumentException)
        {
            rejected = true;
            return false;
        }

        Manifest = new BlockManifest((int)length, Convert.ToHexString(bytes, 5, 32).ToLowerInvariant(), name);
        return true;
    }

    private static bool TryGetPrefix(Dictionary<int, byte[]> units, int length, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var count = (length + BlockCodec.UnitBytes - 1) / BlockCodec.UnitBytes;
        for (var unit = 0; unit < count; unit++)
        {
            if (!units.ContainsKey(unit))
                return false;
        }

        bytes = new byte[length];
        for (var unit = 0; unit < count; unit++)
        {
            var offset = unit * BlockCodec.UnitBytes;
            units[unit].AsSpan(0, Math.Min(BlockCodec.UnitBytes, length - offset)).CopyTo(bytes.AsSpan(offset));
        }

        return true;
    }

    private static IReadOnlyList<int> Missing(Dictionary<int, byte[]> units, int length, int payloadSize)
    {
        var missing = new List<int>();
        var unitCount = (length + BlockCodec.UnitBytes - 1) / BlockCodec.UnitBytes;
        var unitsPerBlock = payloadSize / BlockCodec.UnitBytes;
        for (var unit = 0; unit < unitCount; unit++)
        {
            var block = unit / unitsPerBlock;
            if (!units.ContainsKey(unit) && (missing.Count == 0 || missing[^1] != block))
                missing.Add(block);
        }

        return missing;
    }
}
