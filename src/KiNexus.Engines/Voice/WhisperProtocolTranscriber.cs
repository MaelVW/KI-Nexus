using System.Text;
using System.Text.Json;
using KiNexus.Core.Processes;
using KiNexus.Core.Protocols;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.Voice;

/// <summary>
/// Protokoll (Bauplan N4): ruft python\voice\protokoll.py in der Sprach-Umgebung auf (faster-whisper, sherpa-onnx).
/// Ein Prozess pro Aufnahme; Fortschritt kommt als JSON-Zeilen.
/// </summary>
public sealed class WhisperProtocolTranscriber(Func<VoiceInstallation> installation, Func<string> whisperModel, ProcessSupervisor supervisor,
    ILogger<WhisperProtocolTranscriber> logger) : IProtocolTranscriber
{
    public string Script => Path.Combine(Path.GetDirectoryName(installation().WorkerScript)!, "protokoll.py");

    public string SpeakerModels => Path.Combine(installation().VoiceModelsDirectory, "sprecher");

    public string? Problem()
    {
        var voice = installation();
        if (!File.Exists(voice.PythonExe) || !File.Exists(Script))
        {
            return @"Für Protokolle fehlt die Sprache. Einrichten: scripts\setup-voice.ps1, danach scripts\setup-protokoll.ps1.";
        }

        return File.Exists(Path.Combine(voice.WhisperPath(whisperModel()), "model.bin"))
            ? null
            : $@"Das Whisper-Modell ""{whisperModel()}"" fehlt. Laden mit: scripts\setup-voice.ps1 -Whisper {whisperModel()}";
    }

    public async Task<TranscriptResult> TranscribeAsync(string audioPath, int speakers, IProgress<string>? progress, CancellationToken ct)
    {
        var voice = installation();
        var request = JsonSerializer.Serialize(new
        {
            audio = audioPath,
            whisper = voice.WhisperPath(whisperModel()),
            language = "de",
            speakers,
            segmentation = Path.Combine(SpeakerModels, "segmentation.onnx"),
            embedding = Path.Combine(SpeakerModels, "embedding.onnx"),
        });

        using var process = supervisor.Start(voice.PythonExe, ["-X", "utf8", Script], Path.GetDirectoryName(Script)!, info =>
        {
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.StandardErrorEncoding = Encoding.UTF8;
            info.Environment["PYTHONIOENCODING"] = "utf-8";
        });
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteLineAsync(request).ConfigureAwait(false);
        process.StandardInput.Close();

        TranscriptResult? result = null;
        string? error = null;
        try
        {
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith('{'))
                {
                    (result, error) = Handle(line, progress, result, error);
                }
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await supervisor.StopAsync(process, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        var log = await stderr.ConfigureAwait(false);
        if (log.Length > 0)
        {
            logger.LogInformation("protokoll.py: {Log}", log.Length > 4000 ? log[^4000..] : log);
        }

        return result ?? throw new InvalidOperationException(error ?? $"Die Spracherkennung ist abgestürzt (Code {process.ExitCode}). Details im Log.");
    }

    /// <summary>Eine JSON-Zeile von protokoll.py: Fortschritt, Ergebnis oder Fehler.</summary>
    public static (TranscriptResult? Result, string? Error) Handle(string line, IProgress<string>? progress, TranscriptResult? result, string? error)
    {
        using var json = JsonDocument.Parse(line);
        var root = json.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "progress":
                var stage = root.GetProperty("stage").GetString() == "sprecher" ? "Sprecher trennen" : "Transkript";
                progress?.Report($"{stage}: {root.GetProperty("percent").GetInt32()} %");
                return (result, error);
            case "result":
                var words = root.GetProperty("words").EnumerateArray()
                    .Select(w => new TranscriptWord(w[0].GetDouble(), w[1].GetDouble(), w[2].GetString() ?? "")).ToList();
                var turns = root.GetProperty("turns").EnumerateArray()
                    .Select(t => new SpeakerTurn(t[0].GetDouble(), t[1].GetDouble(), t[2].GetInt32())).ToList();
                var note = root.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                return (new TranscriptResult(root.GetProperty("duration").GetDouble(), words, turns, note), error);
            case "error":
                return (result, root.GetProperty("message").GetString());
            default:
                return (result, error);
        }
    }
}
