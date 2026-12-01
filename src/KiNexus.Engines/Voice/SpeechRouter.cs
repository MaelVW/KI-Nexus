using KiNexus.Core.Voice;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.Voice;

/// <summary>
/// Leitet das Sprechen an die richtige Engine (Bauplan Musik und Stimmen): Piper im Sprach-Worker oder Chatterbox im
/// Stimmen-Worker (eigene, geklonte Stimmen). Gespräch-Stil und Fun-Tab sprechen nur noch über diese Klasse.
/// Zuhören (Whisper) bleibt immer beim Sprach-Worker.
/// </summary>
public sealed class SpeechRouter
{
    private readonly VoiceWorker _piper;
    private readonly StimmenWorker _chatterbox;
    private readonly VoiceLibrary _library;
    private readonly Func<StimmenInstallation> _installation;
    private readonly Func<string> _device;
    private readonly ILogger<SpeechRouter> _logger;

    public SpeechRouter(VoiceWorker piper, StimmenWorker chatterbox, VoiceLibrary library, Func<StimmenInstallation> installation, Func<string> device,
        ILogger<SpeechRouter> logger)
    {
        _piper = piper;
        _chatterbox = chatterbox;
        _library = library;
        _installation = installation;
        _device = device;
        _logger = logger;
        _chatterbox.EventReceived += e =>
        {
            // Nur was fürs Abspielen zählt. Fehler beim Sprechen kommen als VoiceError (nicht schlimm, der Satz fällt weg).
            if (_active is not null && e is VoiceAudio or VoiceSpeakDone or VoiceError { Fatal: false })
            {
                EventReceived?.Invoke(e);
            }
        };
    }

    /// <summary>Audio und "fertig gesprochen" von Chatterbox (nicht im UI-Thread). Piper meldet sich weiter über den Sprach-Worker.</summary>
    public event Action<VoiceEvent>? EventReceived;

    private string? _active;

    /// <summary>Spricht gerade Chatterbox (eigene Stimme)?</summary>
    public bool UsesChatterbox => _active is not null;

    /// <summary>Name der aktiven eigenen Stimme für die Anzeige, sonst null.</summary>
    public string? ActiveName { get; private set; }

    /// <summary>
    /// Stimme wählen. Piper-Stimmen: nichts weiter (die lädt der Sprach-Worker). Chatterbox-Stimmen: Stimmen-Worker starten
    /// und die Stimme vorbereiten. Gibt einen Hinweis zurück, wenn das nicht ging (dann spricht Piper weiter).
    /// </summary>
    public async Task<string?> SelectAsync(string? voice, CancellationToken ct)
    {
        if (!VoiceRefs.IsChatterbox(voice))
        {
            _active = null;
            ActiveName = null;
            return null;
        }

        string? reference = null;
        var language = "de";
        var exaggeration = 0.5;
        var cfg = 0.5;
        var name = "Chatterbox (eingebaut)";
        if (VoiceRefs.IsClone(voice))
        {
            if (_library.Load(VoiceRefs.CloneId(voice!)) is not { } clone)
            {
                _active = null;
                return "Die eigene Stimme gibt es nicht mehr. Es spricht die Standardstimme.";
            }

            reference = _library.ReferencePath(clone);
            (language, exaggeration, cfg, name) = (clone.Language, clone.Exaggeration, clone.Cfg, clone.Name);
        }

        try
        {
            await _chatterbox.StartAsync(_installation(), _device(), ct).ConfigureAwait(false);
            await _chatterbox.SetVoiceAsync(reference, language, exaggeration, cfg, ct).ConfigureAwait(false);
            _active = voice;
            ActiveName = name;
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Eigene Stimme konnte nicht geladen werden.");
            _active = null;
            ActiveName = null;
            return "Die eigene Stimme ging nicht (" + ex.Message + "). Es spricht die Standardstimme.";
        }
    }

    /// <summary>Einen Satz sprechen. sampleRate = Rate des Lautsprechers (vom Sprach-Worker, Piper meist 22050 Hz).</summary>
    public Task SpeakAsync(int id, string text, int sampleRate) => _active is null
        ? _piper.TrySendAsync(VoiceProtocol.Speak(id, text))
        : _chatterbox.TrySendAsync(StimmenProtocol.Speak(id, text, sampleRate));

    /// <summary>Alles Ausstehende verwerfen (bei beiden, falls gerade gewechselt wurde).</summary>
    public async Task StopSpeakingAsync()
    {
        await _piper.TrySendAsync(VoiceProtocol.StopSpeaking()).ConfigureAwait(false);
        await _chatterbox.TrySendAsync(StimmenProtocol.StopSpeaking()).ConfigureAwait(false);
    }

    /// <summary>Speicher freigeben (Knopf "Entladen", Ende des Gesprächs).</summary>
    public async Task UnloadAsync()
    {
        _active = null;
        ActiveName = null;
        await _chatterbox.StopAsync().ConfigureAwait(false);
    }
}
