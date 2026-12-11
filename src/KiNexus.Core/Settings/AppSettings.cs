namespace KiNexus.Core.Settings;

/// <summary>
/// Alle App-Einstellungen. Wird als data/settings.json gespeichert.
/// Jeder Wert hat einen Standard. So fehlt nie etwas, auch wenn die Datei alt ist.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Version des Formats. Steigt, wenn sich die Struktur ändert.</summary>
    public int SchemaVersion { get; set; } = 1;

    public PathSettings Paths { get; set; } = new();
    public PortSettings Ports { get; set; } = new();
    public EngineOrder EngineOrder { get; set; } = EngineOrder.LlamaCppFirst;

    /// <summary>Id der Standard-KI (Dateiname in kis/ ohne .json). Null = noch keine.</summary>
    public string? DefaultKiId { get; set; }

    public ChatStyle DefaultChatStyle { get; set; } = ChatStyle.Simple;

    /// <summary>Akzentfarbe als Hex-Wert, z.B. "#00E5FF".</summary>
    public string AccentColor { get; set; } = HexColor.DefaultAccent.ToString();

    public ChatSettings Chat { get; set; } = new();
    public VoiceSettings Voice { get; set; } = new();
    public BackgroundTaskSettings BackgroundTasks { get; set; } = new();
    public OpenWebUiSettings OpenWebUi { get; set; } = new();
    public VideoSettings Video { get; set; } = new();
    public WindowSettings Window { get; set; } = new();
    public ToolSettings Tools { get; set; } = new();
    public TrainingSettings Training { get; set; } = new();
    public ArenaSettings Arena { get; set; } = new();
}

/// <summary>Arena (Bauplan A4): Vermittlungsserver fürs Internet-Spiel, der Reihe nach probiert (z.B. Cloudflare Worker, dann eigener Server).</summary>
public sealed class ArenaSettings
{
    /// <summary>Adressen wie https://kinexus-arena.name.workers.dev oder http://unraid:8080. Leer = nur Heimnetz.</summary>
    public List<string> RelayServers { get; set; } = [];
}

/// <summary>Tools im Chat (Bauplan W1).</summary>
public sealed class ToolSettings
{
    /// <summary>Suchanbieter der Websuche: "duckduckgo" (Standard). "searxng" kommt später (eigene Instanz unter <see cref="SearxngUrl"/>).</summary>
    public string SearchProvider { get; set; } = "duckduckgo";

    /// <summary>Adresse einer eigenen SearXNG-Instanz, z.B. http://127.0.0.1:8888 (für später).</summary>
    public string SearxngUrl { get; set; } = "";

    /// <summary>Weitere Ordner, in denen das Tool „Dateien“ lesen und schreiben darf (zusätzlich zu data\arbeitsordner).</summary>
    public List<string> AllowedFolders { get; set; } = [];

    /// <summary>Ordner, die das Tool „Wissen“ einliest (Bauplan Module N1). Nur lesen, nie schreiben.</summary>
    public List<string> KnowledgeFolders { get; set; } = [];

    /// <summary>Code ausführen (N2): so viele Sekunden höchstens pro Lauf.</summary>
    public int CodeTimeoutSeconds { get; set; } = 60;

    /// <summary>Code ausführen (N2): vor jedem Lauf nachfragen und den Code zeigen.</summary>
    public bool CodeAskBeforeRun { get; set; } = true;

    /// <summary>Wann Tools nachfragen: "manuell" (immer fragen), "auto" (Harmloses ohne Nachfrage, Heikles fragen) oder "immer" (alles erlauben).</summary>
    public string ConfirmMode { get; set; } = KiNexus.Core.Tools.ConfirmModes.Manual;

    /// <summary>
    /// PC steuern: Schutzregeln (vor Speichern, Inhalt ersetzen, Löschen, Senden/Kaufen-Knöpfen fragen; vorhandene Dateien nicht ändern).
    /// Standard an. Passwortfelder und Esc-Stopp bleiben immer.
    /// </summary>
    public bool DesktopSafeguards { get; set; } = true;

    /// <summary>So viele Werkzeug-Schritte höchstens pro Tool-Lauf.</summary>
    public int MaxSteps { get; set; } = 8;

    /// <summary>Fremde Tool-Server (MCP, Bauplan Module). Ihre Werkzeuge nutzt das Tool „Externe Tools“.</summary>
    public List<KiNexus.Core.Mcp.McpServerConfig> McpServers { get; set; } = [];
}

/// <summary>Video-Tab (Bauplan Video).</summary>
public sealed class VideoSettings
{
    public const int DefaultIdleStopMinutes = 10;

    /// <summary>ComfyUI nach so vielen Minuten ohne Video beenden (gibt RAM und VRAM frei). 0 = erst beim Schliessen der App.</summary>
    public int IdleStopMinutes { get; set; } = DefaultIdleStopMinutes;

    /// <summary>Zuletzt gewähltes Videomodell (Pfad zur GGUF-Datei). Null = das offizielle LTX-2.3 aus setup-video.ps1.</summary>
    public string? ModelPath { get; set; }

    /// <summary>Gewählter Ablauf pro Modell (Pfad → true = dev, false = distilled). Fehlt ein Modell, gilt die Art aus dem Dateinamen.</summary>
    public Dictionary<string, bool> DevByModel { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Ordner. Relative Pfade gelten ab dem Projektordner.</summary>
public sealed class PathSettings
{
    public string Models { get; set; } = "models";
    public string Engines { get; set; } = "engines";
    public string OpenWebUiData { get; set; } = @"%USERPROFILE%\ki\open-webui";
}

public sealed class PortSettings
{
    public const int DefaultLlamaServer = 8090;
    public const int DefaultOllama = 11434;
    public const int DefaultOpenWebUi = 8080;
    public const int DefaultComfyUi = 8188;

    public int LlamaServer { get; set; } = DefaultLlamaServer;
    public int Ollama { get; set; } = DefaultOllama;
    public int OpenWebUi { get; set; } = DefaultOpenWebUi;

    /// <summary>ComfyUI für Videomodelle (Bauplan Video).</summary>
    public int ComfyUi { get; set; } = DefaultComfyUi;

    /// <summary>Embedding- und Reranker-Server fürs Tool „Wissen“ (Bauplan Module N1).</summary>
    public int KnowledgeEmbedding { get; set; } = 8094;

    public int KnowledgeRerank { get; set; } = 8095;
}

/// <summary>Einstellungen der Chat-Ansicht, die sich die App merkt.</summary>
public sealed class ChatSettings
{
    /// <summary>Gedanken (Thinking) anzeigen oder verstecken.</summary>
    public bool ShowThinking { get; set; } = true;

    /// <summary>Seitenleiste mit den Chats offen?</summary>
    public bool IsSidebarOpen { get; set; } = true;

    /// <summary>Dieser Chat wird beim Start wieder geöffnet.</summary>
    public long? LastChatId { get; set; }
}

public sealed class VoiceSettings
{
    /// <summary>Wo Chatterbox (eigene Stimmen) rechnet. Grafikkarte: schnell, braucht ca. 4 GB VRAM. Prozessor: langsam, VRAM bleibt frei.</summary>
    public ComputeDevice CloneDevice { get; set; } = ComputeDevice.Gpu;

    /// <summary>Name des Mikrofons. Null = Windows-Standard.</summary>
    public string? Microphone { get; set; }

    /// <summary>Name der Piper-Stimme. Null = Standardstimme.</summary>
    public string? Voice { get; set; }

    public ComputeDevice SpeechRecognitionDevice { get; set; } = ComputeDevice.Cpu;
    public string PushToTalkKey { get; set; } = "Space";

    /// <summary>Whisper-Modell in models/voice/whisper-&lt;name&gt;/. "large-v3-turbo" erkennt am besten, "small" ist schneller.</summary>
    public string WhisperModel { get; set; } = "large-v3-turbo";

    /// <summary>Freihändig: So lange Stille, bis die App annimmt, dass du fertig bist (Millisekunden).</summary>
    public int SilenceMs { get; set; } = 800;

    /// <summary>Im Gespräch "Antworte kurz und so, wie man spricht." an den Systemprompt hängen.</summary>
    public bool ShortSpokenAnswers { get; set; } = true;

    /// <summary>Sprechtempo für Piper: 1 = normal, grösser = ruhiger und langsamer. Gilt für KIs ohne eigenes Tempo.</summary>
    public double LengthScale { get; set; } = 1.0;

    /// <summary>Freihändig: Sprichst du, während die KI antwortet, hört sie auf (Unterbrechen). Am besten mit Kopfhörern.</summary>
    public bool BargeIn { get; set; } = true;

    /// <summary>Freihändig: Beim Öffnen des Gesprächs gleich zuhören (sonst erst nach einem Klick auf den Orb).</summary>
    public bool AutoListen { get; set; } = true;
}

public sealed class BackgroundTaskSettings
{
    /// <summary>Chat-Titel nach der ersten Antwort vom Modell erzeugen lassen.</summary>
    public bool GenerateChatTitles { get; set; } = true;
}

public sealed class OpenWebUiSettings
{
    public bool StopOnExit { get; set; } = true;

    /// <summary>Feste Version, z.B. "0.6.30". Null oder leer = immer die neueste (@latest).</summary>
    public string? PinnedVersion { get; set; }
}

/// <summary>Grösse und Lage des Hauptfensters, dazu der zuletzt offene Tab.</summary>
public sealed class WindowSettings
{
    public const double MinWidth = 1100;
    public const double MinHeight = 700;

    /// <summary>Null = Fenster in der Bildschirmmitte öffnen.</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 800;
    public bool IsMaximized { get; set; }
    public string LastTab { get; set; } = "chat";

    /// <summary>Weggeklickte Tipps (ihre Kennung). Einstellungen → „Tipps wieder zeigen“ leert die Liste.</summary>
    public List<string> ClosedTips { get; set; } = [];

    /// <summary>
    /// Prüft, ob die Titelleiste des Fensters auf dem Bildschirm sichtbar wäre.
    /// Sonst könnte das Fenster nach dem Abstecken eines Monitors unsichtbar sein.
    /// </summary>
    public bool IsOnScreen(double screenLeft, double screenTop, double screenWidth, double screenHeight)
    {
        if (Left is not double left || Top is not double top)
        {
            return false;
        }

        const double minVisible = 100;
        var visibleWidth = Math.Min(left + Width, screenLeft + screenWidth) - Math.Max(left, screenLeft);
        var titleBarInside = top >= screenTop && top <= screenTop + screenHeight - minVisible;
        return visibleWidth >= minVisible && titleBarInside;
    }
}

public enum ChatStyle
{
    Terminal,
    Simple,
    Conversation,
}

public enum EngineOrder
{
    LlamaCppFirst,
    OllamaFirst,
}

public enum ComputeDevice
{
    Cpu,
    Gpu,
}
