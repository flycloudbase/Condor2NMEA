using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Condor2Nmea.Core.Config;

namespace Condor2Nmea.Runtime.Elevation;

/// <summary>Exit code and captured output of an elevated script.</summary>
public sealed record ElevatedResult(int ExitCode, string Output);

/// <summary>
/// Runs a batch or PowerShell script with administrator rights (one UAC prompt) and returns its output and exit
/// code. The script lives in %ProgramData%\(program)\elevated: readable for the user and writable for the elevated
/// process, also when UAC asks for another administrator account (the user's %TEMP% would not be accessible then).
/// </summary>
public static class ElevatedRunner
{
    public static string WorkDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Product.Name, "elevated");

    /// <summary>
    /// Runs <paramref name="batchBody"/> (cmd syntax) elevated. stdout/stderr of the whole script go to the result.
    /// </summary>
    /// <exception cref="OperationCanceledException">The user declined the UAC prompt.</exception>
    /// <exception cref="TimeoutException">The script did not finish in time.</exception>
    public static Task<ElevatedResult> RunBatchAsync(string batchBody, TimeSpan timeout, CancellationToken token = default) =>
        RunAsync(".cmd", batchBody, script => ("cmd.exe", $"/c \"\"{script}\" > \"{script}.out\" 2>&1\""), timeout, token);

    /// <summary>Runs a PowerShell script elevated.</summary>
    public static Task<ElevatedResult> RunPowerShellAsync(string psBody, TimeSpan timeout, CancellationToken token = default) =>
        RunAsync(".ps1", psBody, script => ("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"& '{script}' *> '{script}.out'; exit $LASTEXITCODE\""),
            timeout, token);

    private static async Task<ElevatedResult> RunAsync(string extension, string body, Func<string, (string File, string Args)> command,
        TimeSpan timeout, CancellationToken token)
    {
        Directory.CreateDirectory(WorkDirectory);
        var script = Path.Combine(WorkDirectory, $"run-{Guid.NewGuid():N}{extension}");
        var output = script + ".out";
        // PowerShell 5 reads a BOM-less script as ANSI; cmd wants no BOM
        var encoding = extension == ".ps1" ? new UTF8Encoding(true) : new UTF8Encoding(false);
        await File.WriteAllTextAsync(script, body, encoding, token).ConfigureAwait(false);

        var (file, args) = command(script);
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = WorkDirectory,
        };
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{file} konnte nicht gestartet werden.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeout);
            try
            {
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException();
            }
            var text = File.Exists(output) ? ReadLenient(await File.ReadAllBytesAsync(output, token).ConfigureAwait(false)) : "";
            return new ElevatedResult(p.ExitCode, text);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Die Administrator-Abfrage wurde abgebrochen.", ex);
        }
        finally
        {
            foreach (var f in new[] { script, output })
            {
                try { File.Delete(f); } catch (Exception) { }
            }
        }
    }

    /// <summary>Console output is UTF-8 (chcp 65001), UTF-16 (PowerShell redirection) or the OEM code page.</summary>
    public static string ReadLenient(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    /// <summary>Quotes a value for a PowerShell single-quoted string.</summary>
    public static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";
}
