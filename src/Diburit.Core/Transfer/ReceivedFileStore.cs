using System.Security.Cryptography;

namespace Diburit.Core.Transfer;

/// <summary>
/// Saves a fully verified received file through a temporary sibling file.
/// Existing destinations are never overwritten unless explicitly requested.
/// </summary>
public static class ReceivedFileStore
{
    public static async Task<string> SaveAsync(
        ReceivedTransferFile receivedFile,
        string destinationDirectory,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivedFile);

        if (receivedFile.Content is null)
            throw new InvalidDataException("Received file content is missing.");

        var safeName = FileTransferPacketizer.GetSafeFileName(receivedFile.FileName);
        if (!string.Equals(safeName, receivedFile.FileName, StringComparison.Ordinal))
            throw new InvalidDataException("Received file name must be a base file name.");

        if (string.IsNullOrWhiteSpace(receivedFile.Sha256) ||
            receivedFile.Sha256.Length != 64 ||
            receivedFile.Sha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new InvalidDataException("Received file SHA-256 digest is invalid.");
        }

        var expectedHash = Convert.FromHexString(receivedFile.Sha256);
        var actualHash = SHA256.HashData(receivedFile.Content);
        if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
            throw new InvalidDataException("Received file failed SHA-256 verification before saving.");

        if (string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("A destination directory is required.", nameof(destinationDirectory));

        var fullDirectory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullDirectory);

        var destinationPath = Path.GetFullPath(Path.Combine(fullDirectory, safeName));
        var directoryPrefix = Path.EndsInDirectorySeparator(fullDirectory)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;

        if (!destinationPath.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Destination path escaped the selected directory.");

        var temporaryPath = Path.Combine(fullDirectory, $".diburit-{Guid.NewGuid():N}.partial");

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(receivedFile.Content.AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, destinationPath, overwrite);
            return destinationPath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
