using System.IO;
using System.Diagnostics;

namespace Diburit.App.Services;

/// <summary>
/// Controls the upstream Voice.exe recorder. The recorder captures the Windows
/// communications render endpoint(s) and microphone into one 16 kHz mono WAV.
/// It is a recording component, not a raw SCO stream or a live modem transport.
/// </summary>
public sealed class CallRecorderClient : IAsyncDisposable
{
    private Process? _process;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public event Action<string>? StatusChanged;
    public bool IsRecording => _process is { HasExited: false };

    public async Task StartAsync(string wavPath, CancellationToken cancellationToken = default)
    {
        if (IsRecording)
            throw new InvalidOperationException("כבר מתבצעת הקלטה.");

        if (string.IsNullOrWhiteSpace(wavPath))
            throw new ArgumentException("נתיב קובץ ההקלטה חסר.", nameof(wavPath));

        var executable = Path.Combine(AppContext.BaseDirectory, "Voice.exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException("רכיב ההקלטה Voice.exe לא נמצא לצד התוכנה.", executable);

        var fullPath = Path.GetFullPath(wavPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "record " + Quote(fullPath),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("לא ניתן להפעיל את רכיב ההקלטה.");

        _process = process;
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ReadOutputAsync(process, started, cancellationToken);
        _ = ReadErrorAsync(process, cancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));

        try
        {
            if (!await started.Task.WaitAsync(timeout.Token).ConfigureAwait(false))
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("מקליט השיחה לא התחיל. קוד יציאה: " + process.ExitCode);
            }
        }
        catch
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ReadOutputAsync(
        Process process,
        TaskCompletionSource<bool> started,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                    break;

                if (line.Equals("started", StringComparison.OrdinalIgnoreCase))
                    started.TrySetResult(true);
                else if (line.StartsWith("done ", StringComparison.OrdinalIgnoreCase))
                    StatusChanged?.Invoke(line);
                else
                    StatusChanged?.Invoke(line);
            }

            if (!started.Task.IsCompleted)
                started.TrySetResult(false);
        }
        catch (OperationCanceledException)
        {
            if (!started.Task.IsCompleted)
                started.TrySetCanceled(cancellationToken);
        }
        catch (Exception ex)
        {
            started.TrySetException(ex);
            StatusChanged?.Invoke("קריאת מצב ההקלטה נכשלה: " + ex.Message);
        }
    }

    private async Task ReadErrorAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                    break;
                StatusChanged?.Invoke(line);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusChanged?.Invoke("יומן ההקלטה: " + ex.Message);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var process = _process;
        if (process is null)
            return;

        _process = null;
        try
        {
            if (!process.HasExited)
            {
                await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await process.StandardInput.WriteLineAsync("stop").ConfigureAwait(false);
                    await process.StandardInput.FlushAsync().ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                finally
                {
                    _writeLock.Release();
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("רכיב ההקלטה הסתיים עם קוד " + process.ExitCode);
            }
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        finally
        {
            process.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch { }
        _writeLock.Dispose();
    }

    public async Task SetMutedAsync(bool muted, CancellationToken cancellationToken = default)
    {
        var process = _process;
        if (process is null || process.HasExited)
            return;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteLineAsync(muted ? "mute" : "unmute").ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
