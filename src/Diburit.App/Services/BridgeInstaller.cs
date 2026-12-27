using System.IO;
using System.Diagnostics;

namespace Diburit.App.Services;

public static class BridgeInstaller
{
    public static async Task<string> InstallAsync(CancellationToken cancellationToken = default)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "Install-Bridge.ps1");
        if (!File.Exists(script))
            throw new FileNotFoundException("קובץ התקנת רכיב Bluetooth לא נמצא לצד התוכנה.", script);

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoLogo -NoProfile -ExecutionPolicy Bypass -File " + Quote(script),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("לא ניתן להפעיל את מתקין רכיב Bluetooth.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        var output = (stdout + Environment.NewLine + stderr).Trim();

        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(output)
                ? "התקנת רכיב Bluetooth נכשלה."
                : output);

        return string.IsNullOrWhiteSpace(output) ? "רכיב Bluetooth נרשם בהצלחה." : output;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
