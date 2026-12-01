using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using KiNexus.Core.Processes;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.HuggingFace;

/// <summary>Die Stufen, in die KI-Nexus ein safetensors-Modell umwandeln kann (Bauplan K3).</summary>
public static class ConversionQuants
{
    /// <summary>Q4_K_M: klein, kaum schlechter. Q5_K_M: etwas genauer. Q8_0: fast wie das Original, doppelt so gross wie Q4.</summary>
    public static readonly IReadOnlyList<string> All = ["Q4_K_M", "Q5_K_M", "Q8_0"];

    /// <summary>Bits pro Gewicht (Durchschnitt) für die Grössen-Schätzung.</summary>
    public static double BitsPerWeight(string quant) => quant.ToUpperInvariant() switch
    {
        "Q4_K_M" => 4.9,
        "Q5_K_M" => 5.7,
        "Q8_0" => 8.5,
        _ => 16,
    };

    /// <summary>Geschätzte Grösse der GGUF-Datei aus der Grösse der safetensors (bf16/fp16 = 2 Byte pro Gewicht, fp32 = 4).</summary>
    public static long EstimateBytes(long safetensorsBytes, string quant, int bytesPerSourceWeight = 2) =>
        (long)(safetensorsBytes / (double)Math.Max(1, bytesPerSourceWeight) * BitsPerWeight(quant) / 8);
}

/// <summary>Was das Umwandeln erzeugt hat (Dateinamen im Arbeitsordner).</summary>
public sealed record ConversionResult(string ModelFile, string? ProjectorFile);

/// <summary>Wandelt ein heruntergeladenes Hugging-Face-Modell (safetensors) in GGUF um.</summary>
public interface IModelConverter
{
    /// <summary>Was fehlt, damit umgewandelt werden kann? Null = alles da.</summary>
    string? Problem();

    /// <summary>Kennt das Umwandlungs-Skript diese Hugging-Face-Architektur (z.B. "Qwen3ForCausalLM")? Null = unbekannt (Liste nicht lesbar).</summary>
    bool? Supports(string hfArchitecture);

    /// <param name="directory">Ordner mit config.json, Tokenizer und *.safetensors. Das Ergebnis landet auch dort.</param>
    /// <param name="baseName">Name ohne Endung, z.B. "Qwen3-4B".</param>
    /// <param name="status">Kurzer Text für die Oberfläche, z.B. "Wandle um (1/2) …".</param>
    Task<ConversionResult> ConvertAsync(string directory, string baseName, string quant, bool withProjector, Action<string> status, CancellationToken ct);
}

/// <summary>
/// Umwandeln mit den Werkzeugen von llama.cpp: <c>convert_hf_to_gguf.py</c> (in der Python-Umgebung vom Training)
/// erzeugt eine bf16- oder Q8_0-Datei, <c>llama-quantize.exe</c> verkleinert sie auf Q4_K_M oder Q5_K_M.
/// Die Original-Dateien (safetensors) und Zwischendateien werden danach gelöscht. Das Log: data/logs/convert.log.
/// </summary>
public sealed partial class GgufConverter(ProcessSupervisor supervisor, string pythonExe, string convertDirectory, string quantizeExe,
    string logFile, ILogger<GgufConverter> logger) : IModelConverter
{
    private IReadOnlySet<string>? _supported;

    public string? Problem()
    {
        if (!File.Exists(pythonExe))
        {
            return @"Zum Umwandeln braucht es die Python-Umgebung vom Training. Einmal scripts\setup-training.ps1 ausführen (ca. 2.3 GB) – der Knopf „Einrichten“ macht das.";
        }

        if (!File.Exists(Path.Combine(convertDirectory, "convert_hf_to_gguf.py")))
        {
            return @"Das Umwandlungs-Skript von llama.cpp fehlt. scripts\setup-training.ps1 nochmals ausführen.";
        }

        return File.Exists(quantizeExe) ? null : "llama-quantize.exe fehlt in engines\\llama.cpp. KI-Nexus neu starten (lädt llama.cpp neu).";
    }

    public bool? Supports(string hfArchitecture)
    {
        _supported ??= ReadSupported(convertDirectory);
        return _supported.Count == 0 ? null : _supported.Contains(hfArchitecture);
    }

    /// <summary>Alle Namen aus <c>@ModelBase.register("…", "…")</c> in den Umwandlungs-Skripten.</summary>
    public static IReadOnlySet<string> ReadSupported(string convertDirectory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(convertDirectory))
        {
            return names;
        }

        foreach (var file in Directory.EnumerateFiles(convertDirectory, "*.py", SearchOption.AllDirectories))
        {
            foreach (Match register in Register().Matches(File.ReadAllText(file)))
            {
                foreach (Match name in QuotedName().Matches(register.Groups[1].Value))
                {
                    names.Add(name.Groups[1].Value);
                }
            }
        }

        return names;
    }

    public async Task<ConversionResult> ConvertAsync(string directory, string baseName, string quant, bool withProjector, Action<string> status,
        CancellationToken ct)
    {
        if (Problem() is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        var directQ8 = quant.Equals("Q8_0", StringComparison.OrdinalIgnoreCase);
        var final = Path.Combine(directory, $"{baseName}-{quant.ToUpperInvariant()}.gguf");
        var intermediate = directQ8 ? final : Path.Combine(directory, $"{baseName}-bf16.gguf");
        var steps = directQ8 ? 1 : 2;

        status($"Wandle in GGUF um (1/{steps}) …");
        await RunAsync(pythonExe, ["-X", "utf8", "-u", Path.Combine(convertDirectory, "convert_hf_to_gguf.py"), directory,
            "--outfile", intermediate, "--outtype", directQ8 ? "q8_0" : "bf16"], ct).ConfigureAwait(false);

        if (!directQ8)
        {
            status($"Verkleinere auf {quant} (2/{steps}) …");
            await RunAsync(quantizeExe, [intermediate, final, quant.ToUpperInvariant()], ct).ConfigureAwait(false);
            File.Delete(intermediate);
        }

        string? projector = null;
        if (withProjector)
        {
            status("Bild-Projektor (mmproj) …");
            var projectorFile = Path.Combine(directory, $"mmproj-{baseName}-f16.gguf");
            try
            {
                await RunAsync(pythonExe, ["-X", "utf8", "-u", Path.Combine(convertDirectory, "convert_hf_to_gguf.py"), directory, "--mmproj",
                    "--outfile", projectorFile, "--outtype", "f16"], ct).ConfigureAwait(false);
                projector = File.Exists(projectorFile) ? Path.GetFileName(projectorFile) : null;
            }
            catch (InvalidOperationException ex)
            {
                // Nicht jedes Bild-Modell lässt sich so umwandeln. Dann geht es ohne Bilder.
                logger.LogWarning(ex, "Projektor für {Name} nicht umgewandelt.", baseName);
            }
        }

        // Die Originale werden nicht mehr gebraucht (oft doppelt so gross wie das Ergebnis).
        foreach (var source in Directory.EnumerateFiles(directory, "*.safetensors"))
        {
            File.Delete(source);
        }

        return new ConversionResult(Path.GetFileName(final), projector);
    }

    private async Task RunAsync(string exe, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        await File.AppendAllTextAsync(logFile, $"{Environment.NewLine}=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {Path.GetFileName(exe)} {string.Join(' ', arguments)}{Environment.NewLine}", ct)
            .ConfigureAwait(false);

        using var process = supervisor.Start(exe, arguments, configure: info =>
        {
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.StandardErrorEncoding = Encoding.UTF8;
            info.Environment["PYTHONUTF8"] = "1";
            info.Environment["PYTHONIOENCODING"] = "utf-8";

            // Wie beim Training (train.py): Das Skript braucht seinen eigenen Ordner (Paket "conversion") und gguf-py im Suchpfad.
            // Darum ohne "-I" (das würde beides ausblenden).
            info.Environment["PYTHONPATH"] = Path.Combine(convertDirectory, "gguf-py");
            info.WorkingDirectory = convertDirectory;
        });
        var tail = new Queue<string>();
        async Task PumpAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                lock (tail)
                {
                    File.AppendAllText(logFile, line + Environment.NewLine);
                    tail.Enqueue(line);
                    if (tail.Count > 20)
                    {
                        tail.Dequeue();
                    }
                }
            }
        }

        var pumps = Task.WhenAll(PumpAsync(process.StandardOutput), PumpAsync(process.StandardError));
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Schon beendet.
            }

            throw;
        }

        await pumps.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            string last;
            lock (tail)
            {
                last = tail.LastOrDefault(l => l.Contains("Error", StringComparison.OrdinalIgnoreCase)) ?? tail.LastOrDefault() ?? "";
            }

            var hint = ExplainFailure(last);
            throw new InvalidOperationException($"Umwandeln fehlgeschlagen ({Path.GetFileName(exe)}, Code {process.ExitCode}): {hint}{last.Trim()} Details: {logFile}");
        }
    }

    /// <summary>Häufige Gründe in klaren Worten (K2). Leer = unbekannt, dann zählt die Original-Zeile.</summary>
    internal static string ExplainFailure(string line) =>
        line.Contains("Can not map tensor", StringComparison.OrdinalIgnoreCase)
            ? "Das Repository hat ein altes oder ungewöhnliches Format (die Gewichte heissen anders, als llama.cpp erwartet). Lösung: eine GGUF-Version oder ein neueres Repository desselben Modells suchen. "
            : line.Contains("not supported", StringComparison.OrdinalIgnoreCase) || line.Contains("NotImplementedError", StringComparison.Ordinal)
                ? "Diese Architektur kann llama.cpp nicht umwandeln. Lösung: eine GGUF-Version suchen. "
                : line.Contains("MemoryError", StringComparison.Ordinal) || line.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
                    ? "Zu wenig Arbeitsspeicher zum Umwandeln. Lösung: andere Programme schliessen oder direkt Q8_0 wählen (ohne Zwischenschritt). "
                    : "";

    [GeneratedRegex(@"\.register\(([^)]*)\)")]
    private static partial Regex Register();

    [GeneratedRegex("\"([A-Za-z0-9_]+)\"")]
    private static partial Regex QuotedName();
}
