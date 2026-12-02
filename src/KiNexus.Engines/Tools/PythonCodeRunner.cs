using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KiNexus.Core.Processes;
using KiNexus.Core.Tools;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.Tools;

/// <summary>
/// Startet python/code/runner.py für jeden Lauf neu (Bauplan Module N2).
/// Harte Grenzen von aussen: eigenes Job Object mit Speichergrenze, Zeitlimit (danach wird der Prozess beendet).
/// </summary>
public sealed class PythonCodeRunner(string codeDirectory, ProcessSupervisor supervisor, ILogger<PythonCodeRunner> logger, long memoryLimitBytes = 2L * 1024 * 1024 * 1024)
    : ICodeRunner
{
    public string Python => Path.Combine(codeDirectory, ".venv", "Scripts", "python.exe");

    public string Runner => Path.Combine(codeDirectory, "runner.py");

    public string? Problem() => File.Exists(Python) && File.Exists(Runner)
        ? null
        : "Die Python-Umgebung für Code fehlt. Einrichten: scripts\\setup-code.ps1 (ca. 300 MB).";

    public async Task<CodeRunResult> RunAsync(string code, string folder, TimeSpan timeout, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        using var process = supervisor.Start(Python, ["-I", "-X", "utf8", Runner], folder, info =>
        {
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.StandardErrorEncoding = Encoding.UTF8;
            info.Environment["PYTHONIOENCODING"] = "utf-8";
            info.Environment["MPLBACKEND"] = "Agg";
            // Kein Proxy, damit nichts über Umwege ins Netz geht (das Netz sperrt der Runner selbst).
            info.Environment.Remove("HTTP_PROXY");
            info.Environment.Remove("HTTPS_PROXY");
        });
        using var limits = new JobObject(killOnClose: true, memoryLimitBytes: memoryLimitBytes);
        try
        {
            limits.Assign(process);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            logger.LogWarning(e, "Speichergrenze für den Code-Lauf liess sich nicht setzen.");
        }

        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { code, folder })).ConfigureAwait(false);
        process.StandardInput.Close();

        var stopwatch = Stopwatch.StartNew();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await supervisor.StopAsync(process, CancellationToken.None).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new CodeRunResult(false, "", "", [], [], stopwatch.Elapsed.TotalSeconds) { TimedOut = true };
        }

        var output = await stdout.ConfigureAwait(false);
        var errors = await stderr.ConfigureAwait(false);
        return Parse(output, errors, process.ExitCode, stopwatch.Elapsed.TotalSeconds);
    }

    /// <summary>Liest die letzte JSON-Zeile des Runners. Fehlt sie (Absturz, Speichergrenze), kommt der Grund aus stderr.</summary>
    public static CodeRunResult Parse(string stdout, string stderr, int exitCode, double seconds)
    {
        var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.StartsWith('{'));
        if (line is null)
        {
            var reason = stderr.Trim();
            if (reason.Contains("MemoryError", StringComparison.Ordinal) || exitCode == unchecked((int)0xC0000017))
            {
                reason = "Zu viel Speicher gebraucht (Grenze 2 GB). Weniger Daten auf einmal laden.";
            }

            return new CodeRunResult(false, "", reason.Length > 0 ? reason[..Math.Min(4000, reason.Length)] : $"Python ist abgestürzt (Code {exitCode}).", [], [], seconds);
        }

        using var json = JsonDocument.Parse(line);
        var root = json.RootElement;
        return new CodeRunResult(
            root.GetProperty("ok").GetBoolean(),
            root.GetProperty("stdout").GetString() ?? "",
            root.GetProperty("error").GetString() ?? "",
            [.. root.GetProperty("images").EnumerateArray().Select(i => i.GetString() ?? "").Where(i => i.Length > 0)],
            root.TryGetProperty("files", out var files) ? [.. files.EnumerateArray().Select(f => f.GetString() ?? "").Where(f => f.Length > 0)] : [],
            root.TryGetProperty("seconds", out var s) ? s.GetDouble() : seconds);
    }
}
