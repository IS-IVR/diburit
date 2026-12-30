using System.Buffers.Binary;

namespace Diburit.Core.Transfer.Blocks;

public enum BlockKind : byte
{
    Manifest = 1,
    Data = 2
}

/// <summary>
/// One independently synchronised and protected piece of a transfer. <paramref name="Unit"/> is
/// the payload's offset in 32-byte units, so blocks of different sizes address the same bytes.
/// </summary>
public sealed record TransferBlock(BlockKind Kind, ushort FileTag, ushort Unit, byte[] Payload);

/// <summary>
/// Block format version 2 (see docs/BLOCK-FORMAT.md):
/// header(5) + payload(32, 64 or 128) + CRC-16(2) + Reed-Solomon parity, then scrambled.
/// </summary>
public static class BlockCodec
{
    public const int UnitBytes = 32;
    public const int HeaderBytes = 5;
    public const int CrcBytes = 2;
    private const byte Version = 2;

    private static readonly byte[] Scrambler = CreateScramblerSequence(255);

    public static IReadOnlyList<int> PayloadSizes { get; } = new[] { 32, 64, 128 };

    public static int ParityBytes(int payloadSize) => payloadSize switch
    {
        32 => 16,
        64 => 24,
        128 => 40,
        _ => throw new ArgumentOutOfRangeException(nameof(payloadSize), "Block payload must be 32, 64 or 128 bytes.")
    };

    public static int CodewordBytes(int payloadSize) =>
        HeaderBytes + payloadSize + CrcBytes + ParityBytes(payloadSize);

    public static byte[] Encode(TransferBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(block.Payload);
        var parity = ParityBytes(block.Payload.Length);

        var data = new byte[HeaderBytes + block.Payload.Length + CrcBytes];
        data[0] = (byte)((Version << 4) | (byte)block.Kind);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(1), block.FileTag);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(3), block.Unit);
        block.Payload.CopyTo(data, HeaderBytes);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(data.Length - CrcBytes), Crc16(data.AsSpan(0, data.Length - CrcBytes)));

        var codeword = ReedSolomon.Encode(data, parity);
        Scramble(codeword);
        return codeword;
    }

    /// <summary>Descrambles, error-corrects and validates a received codeword.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> received, int payloadSize, out TransferBlock? block, out int correctedBytes)
    {
        block = null;
        correctedBytes = 0;
        if (received.Length != CodewordBytes(payloadSize))
            return false;

        var codeword = received.ToArray();
        Scramble(codeword);
        if (!ReedSolomon.TryCorrect(codeword, ParityBytes(payloadSize), out correctedBytes))
            return false;

        var dataLength = HeaderBytes + payloadSize + CrcBytes;
        var expected = BinaryPrimitives.ReadUInt16BigEndian(codeword.AsSpan(dataLength - CrcBytes));
        var kind = (BlockKind)(codeword[0] & 0x0F);
        if (codeword[0] >> 4 != Version ||
            kind is not (BlockKind.Manifest or BlockKind.Data) ||
            Crc16(codeword.AsSpan(0, dataLength - CrcBytes)) != expected)
        {
            return false;
        }

        block = new TransferBlock(
            kind,
            BinaryPrimitives.ReadUInt16BigEndian(codeword.AsSpan(1)),
            BinaryPrimitives.ReadUInt16BigEndian(codeword.AsSpan(3)),
            codeword.AsSpan(HeaderBytes, payloadSize).ToArray());
        return true;
    }

    /// <summary>CRC-16/CCITT-FALSE: polynomial 0x1021, initial value 0xFFFF ("123456789" gives 0x29B1).</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var value in data)
        {
            crc ^= (ushort)(value << 8);
            for (var bit = 0; bit < 8; bit++)
                crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }

        return crc;
    }

    // XOR with a fixed pseudo-random sequence, so that runs of equal bytes (zero padding, for
    // example) do not become one long steady tone that noise suppression would remove.
    private static void Scramble(Span<byte> codeword)
    {
        for (var index = 0; index < codeword.Length; index++)
            codeword[index] ^= Scrambler[index];
    }

    private static byte[] CreateScramblerSequence(int length)
    {
        var sequence = new byte[length];
        var state = 0xACE1; // 16-bit Fibonacci LFSR, taps 16, 14, 13, 11
        for (var index = 0; index < length; index++)
        {
            for (var bit = 0; bit < 8; bit++)
            {
                sequence[index] = (byte)((sequence[index] << 1) | (state & 1));
                var feedback = (state ^ (state >> 2) ^ (state >> 3) ^ (state >> 5)) & 1;
                state = (state >> 1) | (feedback << 15);
            }
        }

        return sequence;
    }
}
