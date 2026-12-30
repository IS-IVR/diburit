using System.Security.Cryptography;
using Diburit.Core.Transfer;
using Diburit.Core.Transfer.Blocks;

namespace Diburit.Core.Tests;

public sealed class BlockTransferTests
{
    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(128)]
    public void Codec_CorrectsUpToHalfTheParity_AndRejectsMore(int size)
    {
        var random = new Random(size);
        var block = new TransferBlock(BlockKind.Data, 0x1234, 7, Bytes(size, size));
        var limit = BlockCodec.ParityBytes(size) / 2;

        for (var trial = 0; trial < 200; trial++)
        {
            var codeword = BlockCodec.Encode(block);
            var errors = trial % 2 == 0 ? limit : random.Next(limit + 4, limit + 20);
            foreach (var index in Enumerable.Range(0, codeword.Length).OrderBy(_ => random.Next()).Take(errors))
                codeword[index] ^= (byte)random.Next(1, 256);

            var decoded = BlockCodec.TryDecode(codeword, size, out var result, out var corrected);

            Assert.Equal(errors == limit, decoded);
            if (decoded)
            {
                Assert.Equal(limit, corrected);
                Assert.Equal(block.Payload, result!.Payload);
                Assert.Equal(block.Unit, result.Unit);
            }
        }
    }

    [Fact]
    public void Codec_CrcMatchesTheStandardCheckValue() =>
        Assert.Equal((ushort)0x29B1, BlockCodec.Crc16("123456789"u8));

    /// <summary>Shared with the server encoder (tools/reference-encoder): the bytes must never drift.</summary>
    [Fact]
    public void Codec_MatchesTheSharedTestVector()
    {
        var payload = Enumerable.Range(0, 32).Select(index => (byte)index).ToArray();

        var codeword = BlockCodec.Encode(new TransferBlock(BlockKind.Data, 0x1234, 7, payload));

        Assert.Equal(
            "A52770E2EB23B8C5AB154FF16F748CF0098E41DE8C16E6E67A1FB11A82D0CCAD833A205694140F520CE9E20B7AEBE67FB3C55FF68C76F8",
            Convert.ToHexString(codeword));
    }

    [Fact]
    public void Decoder_ReadsAllSizesFromArbitrarilySplitAudio()
    {
        var blocks = new[] { 32, 64, 128, 64, 32 }
            .Select((size, index) => new TransferBlock(BlockKind.Data, 9, (ushort)index, Bytes(size, index)))
            .ToArray();
        var pcm = new short[1_234].Concat(BlockModem.Modulate(blocks)).ToArray();
        var decoder = new BlockStreamDecoder();
        var decoded = new List<TransferBlock>();
        var chunks = new[] { 1, 37, 800, 4_096 };

        for (int offset = 0, turn = 0; offset < pcm.Length; turn++)
        {
            var count = Math.Min(chunks[turn % chunks.Length], pcm.Length - offset);
            decoded.AddRange(decoder.Append(pcm.AsSpan(offset, count)));
            offset += count;
        }

        Assert.Equal(blocks.Length, decoded.Count);
        for (var index = 0; index < blocks.Length; index++)
            Assert.Equal(blocks[index].Payload, decoded[index].Payload);
        Assert.Equal(0L, decoder.FailedBlocks);
    }

    [Fact]
    public void Decoder_LosesAtMostOneBlockToADropoutOf200Milliseconds()
    {
        var blocks = Enumerable.Range(0, 5)
            .Select(index => new TransferBlock(BlockKind.Data, 9, (ushort)(index * 2), Bytes(64, index)))
            .ToArray();
        var pcm = BlockModem.Modulate(blocks);
        var middle = pcm.Length / 2;

        var muted = (short[])pcm.Clone();
        Array.Clear(muted, middle, 1_600);
        var cut = pcm.Take(middle).Concat(pcm.Skip(middle + 1_600)).ToArray();

        Assert.Equal(5, new BlockStreamDecoder().Append(muted).Count); // a mute is repaired by the parity
        var survivors = new BlockStreamDecoder().Append(cut);
        Assert.Equal(new ushort[] { 0, 2, 6, 8 }, survivors.Select(block => block.Unit).ToArray());
    }

    [Theory]
    [InlineData(0.9995)]
    [InlineData(1.0005)]
    public void Decoder_ToleratesSoundClockDrift(double ratio)
    {
        var blocks = new[] { 64, 128 }
            .Select((size, index) => new TransferBlock(BlockKind.Data, 9, (ushort)index, Bytes(size, index)))
            .ToArray();
        var pcm = BlockModem.Modulate(blocks);
        var drifted = new short[(int)(pcm.Length / ratio) - 1];
        for (var index = 0; index < drifted.Length; index++)
        {
            var position = index * ratio;
            var left = (int)position;
            drifted[index] = (short)(pcm[left] + (pcm[left + 1] - pcm[left]) * (position - left));
        }

        Assert.Equal(2, new BlockStreamDecoder().Append(drifted).Count);
    }

    [Fact]
    public void Assembler_ReportsMissingBlocksAndCompletesInAnyOrder()
    {
        var content = Bytes(500, 3);
        var name = "דוח רבעוני עם שם ארוך מאוד לבדיקה.docx";
        var blocks = BlockFile.Create(content, name, 64);
        var manifest = blocks.Where(block => block.Kind == BlockKind.Manifest).ToArray();
        var data = blocks.Where(block => block.Kind == BlockKind.Data).ToArray();
        var assembler = new BlockFileAssembler();

        Assert.True(manifest.Length >= 2); // a long Hebrew name spans two blocks
        Assert.Equal(8, data.Length);
        foreach (var block in data.Reverse().Where(block => block.Unit != 4))
            Assert.Equal(BlockAcceptStatus.Accepted, assembler.Accept(block));
        assembler.Accept(manifest[0]);
        Assert.Equal(new[] { 1 }, assembler.MissingManifestBlocks(64).ToArray());
        foreach (var block in manifest.Skip(1))
            assembler.Accept(block);

        Assert.Equal(name, assembler.Manifest!.FileName);
        Assert.Equal(new[] { 2 }, assembler.MissingDataBlocks(64).ToArray());
        Assert.Equal(BlockAcceptStatus.Ignored, assembler.Accept(data[2] with { FileTag = (ushort)(data[2].FileTag + 1) }));
        Assert.Equal(BlockAcceptStatus.Completed, assembler.Accept(data[2]));
        Assert.Equal(content, assembler.CompletedFile!.Content);
    }

    [Fact]
    public void Assembler_DiscardsDataThatFailsTheDigest_AndAcceptsAResend()
    {
        var blocks = BlockFile.Create(Bytes(100, 1), "a.bin", 32);
        var assembler = new BlockFileAssembler();
        var damaged = blocks[^1] with { Payload = new byte[32] };

        foreach (var block in blocks.SkipLast(1))
            assembler.Accept(block);

        Assert.Equal(BlockAcceptStatus.DigestMismatch, assembler.Accept(damaged));
        Assert.Null(assembler.CompletedFile);
        Assert.Equal(new[] { 0, 1, 2, 3 }, assembler.MissingDataBlocks(32).ToArray());
        foreach (var block in blocks.Where(block => block.Kind == BlockKind.Data))
            assembler.Accept(block);
        Assert.NotNull(assembler.CompletedFile);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5_000)]
    public async Task FileTravelsThroughAudioAndIsSaved(int length)
    {
        var content = RandomNumberGenerator.GetBytes(length);
        var directory = Path.Combine(Path.GetTempPath(), "DiburitTests", Guid.NewGuid().ToString("N"));
        var assembler = new BlockFileAssembler();
        var pcm = BlockModem.Modulate(BlockFile.Create(content, "קובץ.bin"));

        foreach (var block in new BlockStreamDecoder().Append(pcm))
            assembler.Accept(block);

        try
        {
            var path = await ReceivedFileStore.SaveAsync(assembler.CompletedFile!, directory);
            Assert.Equal(content, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
