using System.Security.Cryptography;
using Diburit.Core.Transfer;

namespace Diburit.Core.Tests;

public sealed class ReceivedFileStoreTests
{
    [Fact]
    public async Task SaveAsync_WritesVerifiedFileToSelectedDirectory()
    {
        var directory = CreateTemporaryDirectory();
        var content = RandomNumberGenerator.GetBytes(4_096);
        var received = CreateReceivedFile("מסמך.bin", content);

        try
        {
            var path = await ReceivedFileStore.SaveAsync(received, directory);

            Assert.Equal(Path.Combine(directory, "מסמך.bin"), path);
            Assert.Equal(content, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_UsesNumberedNameInsteadOfOverwriting()
    {
        var directory = CreateTemporaryDirectory();
        var existingContent = new byte[] { 1, 2, 3 };
        var incomingContent = new byte[] { 9, 8, 7 };
        var path = Path.Combine(directory, "existing.bin");
        await File.WriteAllBytesAsync(path, existingContent);

        try
        {
            var second = await ReceivedFileStore.SaveAsync(
                CreateReceivedFile("existing.bin", incomingContent), directory);
            var third = await ReceivedFileStore.SaveAsync(
                CreateReceivedFile("existing.bin", incomingContent), directory);

            Assert.Equal(Path.Combine(directory, "existing (2).bin"), second);
            Assert.Equal(Path.Combine(directory, "existing (3).bin"), third);
            Assert.Equal(incomingContent, await File.ReadAllBytesAsync(second));
            Assert.Equal(existingContent, await File.ReadAllBytesAsync(path));
            Assert.Empty(Directory.GetFiles(directory, "*.partial"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_RejectsInvalidDigest()
    {
        var directory = CreateTemporaryDirectory();
        var received = CreateReceivedFile("bad.bin", new byte[] { 1, 2, 3 }) with
        {
            Sha256 = new string('0', 64)
        };

        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ReceivedFileStore.SaveAsync(received, directory));

            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_RejectsPathComponentsInFileName()
    {
        var directory = CreateTemporaryDirectory();
        var received = CreateReceivedFile(@"..\outside.bin", new byte[] { 1, 2, 3 });

        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ReceivedFileStore.SaveAsync(received, directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DiburitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static ReceivedTransferFile CreateReceivedFile(string fileName, byte[] content) =>
        new(
            Guid.NewGuid(),
            fileName,
            content,
            Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant());
}
