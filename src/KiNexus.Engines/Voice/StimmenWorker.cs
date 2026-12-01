using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using KiNexus.Core.Paths;
using KiNexus.Core.Processes;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.Voice;

/// <summary>Eine Datei vom Stimmen-Worker ist fertig. Path leer = Fehler.</summary>
public sealed record SpeechFileDone(int Id, string Path, double Seconds) : VoiceEvent;

/// <summary>Wo Chatterbox liegt (Bauplan Musik und Stimmen). Eingerichtet mit scripts\setup-stimmen.ps1.</summary>
public sealed record StimmenInstallation(string PythonExe, string WorkerScript, string ModelDirectory, string LogFile)
{
    /// <summary>Diese Dateien braucht Chatterbox Multilingual v3 (aus ResembleAI/chatterbox).</summary>
    public static readonly IReadOnlyList<string> ModelFiles =
        ["ve.pt", "t3_mtl23ls_v3.safetensors", "s3gen.pt", "grapheme_mtl_merged_expanded_v1.json", "conds.pt", "Cangjie5_TC.json"];

    public static StimmenInstallation For(AppPaths paths, string modelsDirectory) => new(
        Path.Combine(paths.Root, "python", "stimmen", ".venv", "Scripts", "python.exe"),
        Path.Combine(paths.Root, "python", "stimmen", "worker.py"),
        Path.Combine(modelsDirectory, "voice", "chatterbox"),
        Path.Combine(paths.LogsDirectory, "stimmen.log"));

    /// <summary>Was fehlt? Null = alles da.</summary>
    public string? Problem()
    {
        if (!File.Exists(PythonExe))
        {
            return "Die Stimmen (Chatterbox) sind noch nicht eingerichtet. Starte scripts\\setup-stimmen.ps1 (lädt ca. 6 GB).";
        }

        var missing = ModelFiles.Where(f => !File.Exists(Path.Combine(ModelDirectory, f))).ToList();
        return missing.Count == 0 ? null : $"Im Ordner {ModelDirectory} fehlen Dateien von Chatterbox ({string.Join(", ", missing)}). scripts\\setup-stimmen.ps1 lädt sie.";
    }
}

/// <summary>Befehle an den Stimmen-Worker (python/stimmen/worker.py).</summary>
public static class StimmenProtocol
{
    public static JsonObject Configure(string modelDirectory, string device) => new() { ["type"] = "configure", ["modelDir"] = modelDirectory, ["device"] = device };

    public static JsonObject Voice(string? reference, string language, double exaggeration, double cfg) => new()
    {
        ["type"] = "voice",
        ["reference"] = reference,
        ["language"] = language,
        ["exaggeration"] = exaggeration,
        ["cfg"] = cfg,
    };

    /// <summary>Ein Satz zum Abspielen, als PCM in der Rate des Lautsprechers (z.B. 22050 Hz wie Piper).</summary>
    public static JsonObject Speak(int id, string text, int sampleRate) => new() { ["type"] = "speak", ["id"] = id, ["text"] = text, ["sampleRate"] = sampleRate };

    public static JsonObject Synthesize(int id, string text, string output, string? reference, string language, double exaggeration, double cfg) => new()
    {
        ["type"] = "synthesize",
        ["id"] = id,
        ["text"] = text,
        ["out"] = output,
        ["reference"] = reference,
        ["language"] = language,
        ["exaggeration"] = exaggeration,
        ["cfg"] = cfg,
    };

    public static JsonObject StopSpeaking() => new() { ["type"] = "stop_speaking" };

    public static JsonObject Shutdown() => new() { ["type"] = "shutdown" };

    /// <summary>Wie <see cref="VoiceProtocol.Parse"/>, dazu "file_done".</summary>
    public static VoiceEvent? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        if (line.Contains("\"file_done\"", StringComparison.Ordinal))
        {
            using var document = System.Text.Json.JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.TryGetProperty("type", out var type) && type.GetString() == "file_done")
            {
                return new SpeechFileDone(
                    root.TryGetProperty("id", out var id) ? id.GetInt32() : 0,
                    root.TryGetProperty("path", out var path) ? path.GetString() ?? "" : "",
                    root.TryGetProperty("seconds", out var seconds) ? seconds.GetDouble() : 0);
            }
        }

        return VoiceProtocol.Parse(line);
    }
}

/// <summary>
/// Startet und steuert den Stimmen-Worker mit Chatterbox (Sprechen mit eigenen Stimmen, Dateien erzeugen).
/// Läuft getrennt vom Sprach-Worker (Whisper, Piper), weil Chatterbox PyTorch mit CUDA braucht.
/// </summary>
public sealed class StimmenWorker(ProcessSupervisor supervisor, ILogger<StimmenWorker> logger) : IAsyncDisposable
{
    /// <summary>Chatterbox lädt ca. 3 GB, auf der CPU deutlich länger.</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(180);

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly Dictionary<int, TaskCompletionSource<SpeechFileDone>> _files = [];
    private Process? _process;
    private VoiceReady? _ready;
    private TaskCompletionSource<VoiceReady>? _pendingReady;
    private TaskCompletionSource<bool>? _pendingVoice;
    private string? _voiceKey;
    private int _nextFileId = 1;

    /// <summary>Ereignisse (nicht im UI-Thread): VoiceAudio, VoiceSpeakDone, SpeechFileDone, VoiceError, VoiceExited.</summary>
    public event Action<VoiceEvent>? EventReceived;

    public bool IsRunning => _process is { HasExited: false };

    public VoiceReady? Ready => _ready;

    public async Task<VoiceReady> StartAsync(StimmenInstallation installation, string device, CancellationToken ct)
    {
        await _startLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsRunning && _ready is not null)
            {
                return _ready;
            }

            if (installation.Problem() is { } problem)
            {
                throw new InvalidOperationException(problem);
            }

            StartProcess(installation);
            _voiceKey = null;
            _pendingReady = new TaskCompletionSource<VoiceReady>(TaskCreationOptions.RunContinuationsAsynchronously);
            await SendAsync(StimmenProtocol.Configure(installation.ModelDirectory, device), ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(StartTimeout);
            try
            {
                _ready = await _pendingReady.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Chatterbox ist nicht rechtzeitig bereit geworden. Details in data\\logs\\stimmen.log.");
            }

            logger.LogInformation("Stimmen-Worker bereit ({Device}) in {Ms} ms.", _ready.Device, _ready.LoadMs);
            return _ready;
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>Stimme fürs Sprechen wählen (Vorlage = eigene Stimme, null = eingebaute). Gleiche Stimme: nichts passiert.</summary>
    public async Task SetVoiceAsync(string? reference, string language, double exaggeration, double cfg, CancellationToken ct)
    {
        var key = FormattableString.Invariant($"{reference}|{language}|{exaggeration}|{cfg}");
        if (key == _voiceKey)
        {
            return;
        }

        _pendingVoice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendAsync(StimmenProtocol.Voice(reference, language, exaggeration, cfg), ct).ConfigureAwait(false);
        await _pendingVoice.Task.WaitAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        _voiceKey = key;
    }

    /// <summary>Text in eine WAV-Datei sprechen (Stimmen-Tab, Tool sprechen). Wartet, bis die Datei fertig ist.</summary>
    public async Task<SpeechFileDone> SynthesizeAsync(string text, string output, string? reference, string language, double exaggeration, double cfg,
        CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextFileId);
        var done = new TaskCompletionSource<SpeechFileDone>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_files)
        {
            _files[id] = done;
        }

        try
        {
            await SendAsync(StimmenProtocol.Synthesize(id, text, output, reference, language, exaggeration, cfg), ct).ConfigureAwait(false);
            await using var registration = ct.Register(() => _ = TrySendAsync(StimmenProtocol.StopSpeaking()));
            var result = await done.Task.WaitAsync(ct).ConfigureAwait(false);
            return result.Path.Length == 0 ? throw new InvalidOperationException("Chatterbox konnte den Text nicht sprechen. Details in data\\logs\\stimmen.log.") : result;
        }
        finally
        {
            lock (_files)
            {
                _files.Remove(id);
            }
        }
    }

    public async Task SendAsync(JsonObject command, CancellationToken ct)
    {
        var process = _process;
        if (process is not { HasExited: false })
        {
            throw new InvalidOperationException("Der Stimmen-Worker läuft nicht.");
        }

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteLineAsync(command.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task TrySendAsync(JsonObject command)
    {
        if (!IsRunning)
        {
            return;
        }

        try
        {
            await SendAsync(command, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning(ex, "Befehl an den Stimmen-Worker ging nicht durch.");
        }
    }

    /// <summary>Beendet den Worker (gibt VRAM und RAM frei).</summary>
    public async Task StopAsync()
    {
        var process = _process;
        if (process is null)
        {
            return;
        }

        await TrySendAsync(StimmenProtocol.Shutdown()).ConfigureAwait(false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await supervisor.StopAsync(process, CancellationToken.None).ConfigureAwait(false);
        }

        _ready = null;
        _voiceKey = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _process?.Dispose();
        _process = null;
    }

    private void StartProcess(StimmenInstallation installation)
    {
        _process?.Dispose();
        _process = supervisor.Start(installation.PythonExe, ["-I", "-u", installation.WorkerScript], Path.GetDirectoryName(installation.WorkerScript) ?? "", target =>
        {
            target.RedirectStandardInput = true;
            target.RedirectStandardOutput = true;
            target.RedirectStandardError = true;
            target.StandardInputEncoding = new UTF8Encoding(false);
            target.StandardOutputEncoding = Encoding.UTF8;
            target.StandardErrorEncoding = Encoding.UTF8;
            target.Environment["PYTHONIOENCODING"] = "utf-8";
            target.Environment["PYTHONUTF8"] = "1";
            // Alles lokal: Modelle liegen in models\voice\chatterbox, nie aus dem Worker herunterladen.
            target.Environment["HF_HUB_OFFLINE"] = "1";
            target.Environment["KINEXUS_STIMMEN_LOG"] = installation.LogFile;
        });

        var process = _process;
        _ = Task.Run(() => ReadEventsAsync(process, installation.LogFile));
    }

    private async Task ReadEventsAsync(Process process, string logFile)
    {
        var stderr = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
                while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (line.Length > 0 && !line.Contains("Warning", StringComparison.Ordinal))
                    {
                        await File.AppendAllTextAsync(logFile, line + Environment.NewLine).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                logger.LogDebug(ex, "Log vom Stimmen-Worker beendet.");
            }
        });

        try
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                VoiceEvent? voiceEvent;
                try
                {
                    voiceEvent = StimmenProtocol.Parse(line);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException)
                {
                    logger.LogWarning(ex, "Unlesbare Zeile vom Stimmen-Worker: {Line}", line);
                    continue;
                }

                if (voiceEvent is not null)
                {
                    Dispatch(voiceEvent);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Lesen vom Stimmen-Worker beendet.");
        }

        await stderr.ConfigureAwait(false);
        var exitCode = process.HasExited ? process.ExitCode : -1;
        logger.LogInformation("Stimmen-Worker beendet (Code {Code}).", exitCode);
        _ready = null;
        _voiceKey = null;
        _pendingReady?.TrySetException(new InvalidOperationException("Chatterbox ist beim Start beendet worden. Details in data\\logs\\stimmen.log."));
        _pendingVoice?.TrySetException(new InvalidOperationException("Der Stimmen-Worker wurde beendet."));
        lock (_files)
        {
            foreach (var pending in _files.Values)
            {
                pending.TrySetResult(new SpeechFileDone(0, "", 0));
            }
        }

        EventReceived?.Invoke(new VoiceExited(exitCode));
    }

    private void Dispatch(VoiceEvent voiceEvent)
    {
        switch (voiceEvent)
        {
            case VoiceReady ready:
                _pendingReady?.TrySetResult(ready);
                break;
            case VoiceChanged:
                _pendingVoice?.TrySetResult(true);
                break;
            case SpeechFileDone file:
                lock (_files)
                {
                    if (_files.TryGetValue(file.Id, out var pending))
                    {
                        pending.TrySetResult(file);
                    }
                }

                break;
            case VoiceError { Fatal: true } error when _pendingReady is { Task.IsCompleted: false }:
                _pendingReady.TrySetException(new InvalidOperationException(error.Message));
                break;
            case VoiceError error:
                logger.LogWarning("Stimmen-Worker meldet: {Message}", error.Message);
                _pendingVoice?.TrySetException(new InvalidOperationException(error.Message));
                break;
        }

        EventReceived?.Invoke(voiceEvent);
    }
}
