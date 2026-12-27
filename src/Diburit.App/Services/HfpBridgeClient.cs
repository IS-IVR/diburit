using System.IO;
using System.Diagnostics;
using System.Text.Json;

namespace Diburit.App.Services;

/// <summary>
/// Starts the registered Windows app-execution alias for HfpBridge and exchanges
/// line-oriented commands and JSON events using the upstream bridge protocol.
/// </summary>
public sealed class HfpBridgeClient : IAsyncDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Process? _process;
    private int _disposed;

    public event Action<HfpBridgeMessage>? MessageReceived;
    public event Action<string>? Diagnostic;

    public bool IsRunning => _process is { HasExited: false };

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (IsRunning)
            return;

        var aliasPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "DiburitHfpBridge.exe");

        var executable = File.Exists(aliasPath) ? aliasPath : "DiburitHfpBridge.exe";
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Windows did not start the HFP bridge process.");
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new InvalidOperationException(
                "רכיב הדיבורית אינו רשום ב-Windows. יש ללחוץ על 'התקנת רכיב Bluetooth' ולאשר את ההתקנה.",
                ex);
        }

        _process?.Dispose();
        _process = process;
        _ = ReadOutputAsync(process, cancellationToken);
        _ = ReadErrorAsync(process, cancellationToken);
        await Task.Yield();
    }

    public async Task SendAsync(string command, string? argument = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Any(char.IsWhiteSpace))
            throw new ArgumentException("Bridge command must be a single token.", nameof(command));

        if (argument?.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            throw new ArgumentException("Bridge arguments cannot contain line breaks.", nameof(argument));

        await StartAsync(cancellationToken).ConfigureAwait(false);
        var process = _process;
        if (process is null || process.HasExited)
            throw new InvalidOperationException("HFP bridge process is not running.");

        var line = string.IsNullOrEmpty(argument) ? command : command + " " + argument;
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new InvalidOperationException("לא ניתן לשלוח פקודה לרכיב הדיבורית.", ex);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadOutputAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                    break;

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    var eventName = root.TryGetProperty("event", out var eventElement)
                        ? eventElement.GetString() ?? "unknown"
                        : "unknown";
                    MessageReceived?.Invoke(new HfpBridgeMessage(eventName, root.Clone()));
                }
                catch (JsonException)
                {
                    Diagnostic?.Invoke("התקבלה שורה שאינה JSON תקין מרכיב הדיבורית.");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Diagnostic?.Invoke("קריאת אירועים מרכיב הדיבורית נכשלה: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_process, process))
                Diagnostic?.Invoke("תהליך רכיב הדיבורית הסתיים.");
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
                Diagnostic?.Invoke(line);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Diagnostic?.Invoke("שגיאת קריאת יומן: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        var process = _process;
        _process = null;
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                await process.StandardInput.WriteLineAsync("quit").ConfigureAwait(false);
                await process.StandardInput.FlushAsync().ConfigureAwait(false);
                process.StandardInput.Close();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        }
        finally
        {
            process.Dispose();
            _writeLock.Dispose();
        }
    }
}