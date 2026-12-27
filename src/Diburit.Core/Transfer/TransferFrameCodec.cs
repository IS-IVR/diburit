using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Diburit.Core.Transfer;

/// <summary>
/// Binary envelope for the independent Diburit transfer protocol.
/// This is not a Titanium-compatible wire format.
/// </summary>
public static class TransferFrameCodec
{
    private static readonly byte[] Magic = "DBRT"u8.ToArray();

    public const byte ProtocolVersion = 1;
    public const int HeaderLength = 32;
    public const int CrcLength = 4;
    public const int MaximumPayloadLength = 4_096;
    public const int MaximumFrameLength = HeaderLength + MaximumPayloadLength + CrcLength;

    public static byte[] Encode(TransferFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Validate(frame);

        var encoded = new byte[HeaderLength + frame.Payload.Length + CrcLength];
        Magic.CopyTo(encoded, 0);
        encoded[4] = ProtocolVersion;
        encoded[5] = (byte)frame.Type;
        frame.TransferId.ToByteArray().CopyTo(encoded, 6);
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(22, 4), frame.Sequence);
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(26, 4), frame.TotalPackets);
        BinaryPrimitives.WriteUInt16BigEndian(encoded.AsSpan(30, 2), checked((ushort)frame.Payload.Length));
        frame.Payload.CopyTo(encoded, HeaderLength);

        var crc = ComputeCrc32(encoded.AsSpan(0, HeaderLength + frame.Payload.Length));
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(encoded.Length - CrcLength), crc);
        return encoded;
    }

    public static TransferFrame Decode(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length < HeaderLength + CrcLength || encoded.Length > MaximumFrameLength)
            throw new InvalidDataException("Transfer frame length is outside the permitted range.");

        if (!encoded[..Magic.Length].SequenceEqual(Magic))
            throw new InvalidDataException("Transfer frame magic value is invalid.");

        if (encoded[4] != ProtocolVersion)
            throw new InvalidDataException($"Unsupported transfer protocol version: {encoded[4]}.");

        var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(encoded.Slice(30, 2));
        if (payloadLength > MaximumPayloadLength ||
            encoded.Length != HeaderLength + payloadLength + CrcLength)
        {
            throw new InvalidDataException("Transfer frame payload length is invalid.");
        }

        var expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(encoded[^CrcLength..]);
        var actualCrc = ComputeCrc32(encoded[..^CrcLength]);
        if (expectedCrc != actualCrc)
            throw new InvalidDataException("Transfer frame CRC check failed.");

        var frame = new TransferFrame(
            (TransferFrameType)encoded[5],
            new Guid(encoded.Slice(6, 16)),
            BinaryPrimitives.ReadUInt32BigEndian(encoded.Slice(22, 4)),
            BinaryPrimitives.ReadUInt32BigEndian(encoded.Slice(26, 4)),
            encoded.Slice(HeaderLength, payloadLength).ToArray());

        Validate(frame);
        return frame;
    }

    private static void Validate(TransferFrame frame)
    {
        if (!Enum.IsDefined(typeof(TransferFrameType), frame.Type))
            throw new InvalidDataException("Unknown transfer frame type.");

        if (frame.TransferId == Guid.Empty)
            throw new InvalidDataException("Transfer ID cannot be empty.");

        if (frame.Payload is null)
            throw new InvalidDataException("Transfer frame payload cannot be null.");

        if (frame.Payload.Length > MaximumPayloadLength)
            throw new InvalidDataException("Transfer frame payload is too large.");

        switch (frame.Type)
        {
            case TransferFrameType.Manifest:
                if (frame.Sequence != 0 || frame.TotalPackets == 0 || frame.Payload.Length == 0)
                    throw new InvalidDataException("Manifest frame fields are invalid.");
                break;

            case TransferFrameType.Data:
                if (frame.TotalPackets == 0 || frame.Sequence >= frame.TotalPackets)
                    throw new InvalidDataException("Data frame sequence is invalid.");
                break;

            case TransferFrameType.Acknowledgement:
                if (frame.TotalPackets != 0 || frame.Payload.Length != 0)
                    throw new InvalidDataException("Acknowledgement frame fields are invalid.");
                break;

            case TransferFrameType.Complete:
                if (frame.TotalPackets == 0 || frame.Payload.Length != 32)
                    throw new InvalidDataException("Completion frame must contain a SHA-256 digest.");
                break;
        }
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        const uint polynomial = 0xEDB88320;
        var crc = 0xFFFFFFFFu;

        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ polynomial : crc >> 1;
        }

        return ~crc;
    }
}
