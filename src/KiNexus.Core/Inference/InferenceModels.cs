using System.Text.Json.Serialization;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Inference;

/// <summary>Welche Engine rechnet. In JSON: "llamacpp" oder "ollama" (Bauplan, Kapitel 9).</summary>
public enum EngineKind
{
    [JsonStringEnumMemberName("llamacpp")]
    LlamaCpp,

    [JsonStringEnumMemberName("ollama")]
    Ollama,
}

public enum BackendState
{
    /// <summary>Die Engine fehlt (z.B. engines/llama.cpp leer oder Ollama nicht installiert).</summary>
    NotInstalled,

    /// <summary>Installiert, aber nicht erreichbar (z.B. Ollama nicht gestartet).</summary>
    NotRunning,

    /// <summary>Bereit, aber kein Modell geladen.</summary>
    Idle,

    Loading,

    /// <summary>Ein Modell ist geladen und kann antworten.</summary>
    Ready,
}

/// <summary>Zustand einer Engine, mit einer kurzen Meldung auf Deutsch.</summary>
public sealed record BackendStatus(EngineKind Engine, BackendState State, string Message, string? LoadedKiId = null);

/// <summary>Ein Modell, das eine Engine kennt (z.B. aus "ollama list").</summary>
public sealed record ModelInfo(string Name, long SizeBytes, string? Details = null);

public enum ChatRole
{
    System,
    User,
    Assistant,

    /// <summary>Ergebnis eines Tool-Aufrufs (W1). Wird nur innerhalb einer Antwort geschickt, nie gespeichert.</summary>
    Tool,
}

/// <summary>Eine Nachricht an das Modell. Bilder als volle Dateipfade (nur wenn die KI Bilder versteht).</summary>
public sealed record ChatMessage(ChatRole Role, string Content, IReadOnlyList<string>? ImagePaths = null)
{
    public bool HasImages => ImagePaths is { Count: > 0 };

    /// <summary>Bei der KI (Assistant): die Tools, die sie aufrufen will.</summary>
    public IReadOnlyList<ToolCall>? ToolCalls { get; init; }

    /// <summary>Bei Role = Tool: zu welchem Aufruf das Ergebnis gehört.</summary>
    public string? ToolCallId { get; init; }
}

/// <summary>Ein Tool-Aufruf der KI: Name und Argumente als JSON-Text (so wie das Modell sie schreibt).</summary>
public sealed record ToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>Ein Tool, wie das Modell es sieht (OpenAI-Format "function"): Name, ein Satz, Parameter als JSON-Schema.</summary>
public sealed record ToolDefinition(string Name, string Description, System.Text.Json.Nodes.JsonObject Parameters);

/// <summary>
/// Eine Anfrage an die Engine. Messages enthält schon den Systemprompt (siehe ContextBudget).
/// MaxTokens überschreibt die maximale Antwortlänge der KI, z.B. für kurze Hintergrund-Aufgaben.
/// ResponseSchema (JSON-Schema): Die Engine muss die Antwort genau in dieser Form schreiben (llama.cpp "json_schema", Ollama "format").
/// </summary>
/// Tools: Werkzeuge, die das Modell aufrufen darf (W1). Ruft es eines auf, kommt am Ende ein <see cref="ChatChunk"/> mit ToolCalls.
public sealed record ChatRequest(KiProfile Ki, IReadOnlyList<ChatMessage> Messages, bool Think, int? MaxTokens = null,
    System.Text.Json.Nodes.JsonObject? ResponseSchema = null, IReadOnlyList<ToolDefinition>? Tools = null)
{
    public int EffectiveMaxTokens => MaxTokens ?? Ki.Parameters.MaxTokens;
}

/// <summary>
/// Ein Stück der gestreamten Antwort: Text, Gedanken (Thinking) oder am Ende die Statistik.
/// </summary>
public sealed record ChatChunk(string Text, string Thinking, bool IsDone, ChatStats? Stats)
{
    /// <summary>Gesetzt, wenn das Modell Tools aufrufen will (kommt einmal, kurz vor dem Ende).</summary>
    public IReadOnlyList<ToolCall>? ToolCalls { get; init; }

    public static ChatChunk FromToolCalls(IReadOnlyList<ToolCall> calls) => new("", "", false, null) { ToolCalls = calls };

    public static ChatChunk FromText(string text) => new(text, "", false, null);

    public static ChatChunk FromThinking(string thinking) => new("", thinking, false, null);

    public static ChatChunk Done(ChatStats stats) => new("", "", true, stats);
}

/// <summary>
/// Statistik einer Antwort: Token, Tempo, Dauer, Engine.
/// PromptTokens = neu gelesene Token. ContextTokens = alles, was danach im Kontext steht (auch aus dem Cache).
/// </summary>
public sealed record ChatStats(
    int PromptTokens,
    int CompletionTokens,
    double PromptTokensPerSecond,
    double TokensPerSecond,
    TimeSpan Duration,
    EngineKind Engine,
    int ContextTokens = 0);

/// <summary>Fehler mit einer verständlichen Meldung auf Deutsch, die die App direkt anzeigen kann.</summary>
public sealed class InferenceException(string message, Exception? inner = null) : Exception(message, inner);
