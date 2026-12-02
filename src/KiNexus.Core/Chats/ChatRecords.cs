using KiNexus.Core.Inference;

namespace KiNexus.Core.Chats;

/// <summary>Ein Chat (Tabelle "chats").</summary>
public sealed record ChatRecord(
    long Id,
    string Title,
    string? KiId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool ThinkEnabled,
    string? VoiceMode)
{
    public const string DefaultTitle = "Neuer Chat";

    /// <summary>Die geladenen Tools dieses Chats (W1), z.B. ["websuche", "dateien"].</summary>
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>Zusammenfassung der älteren Nachrichten (C2 Komprimieren). Leer = nie komprimiert.</summary>
    public string Summary { get; init; } = "";

    /// <summary>Nachrichten bis zu dieser Id stecken in <see cref="Summary"/> und gehen nicht mehr ans Modell (bleiben aber sichtbar).</summary>
    public long SummaryUntil { get; init; }

    public long? ProjectId { get; init; }

    public bool IsCompacted => SummaryUntil > 0 && Summary.Length > 0;

    public bool HasDefaultTitle => Title == DefaultTitle;
}

public sealed record ChatProject(long Id, string Name);

/// <summary>Eine Nachricht in einem Chat (Tabelle "messages").</summary>
public sealed record MessageRecord
{
    public long Id { get; init; }
    public long ChatId { get; init; }
    public ChatRole Role { get; init; }
    public string Content { get; init; } = "";
    public string Thinking { get; init; } = "";

    /// <summary>Wie lange die KI nachgedacht hat (für "Nachgedacht für X Sekunden").</summary>
    public long? ThinkingMs { get; init; }

    public string? KiId { get; init; }
    public string? Engine { get; init; }

    /// <summary>Angehängte Bilder als volle Pfade in data/attachments.</summary>
    public IReadOnlyList<string> AttachmentPaths { get; init; } = [];

    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }
    public double? TokensPerSecond { get; init; }
    public long? DurationMs { get; init; }

    /// <summary>Wie viele Token nach dieser Antwort im Kontext belegt sind.</summary>
    public int? ContextTokens { get; init; }

    /// <summary>Bewertung: 1 = Daumen hoch, -1 = Daumen runter, null = keine.</summary>
    public int? Rating { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Tool-Läufe dieser Antwort (W1): für die Tool-Karte und für spätere Läufe (z.B. letztes Bild).</summary>
    public IReadOnlyList<KiNexus.Core.Tools.ToolRun> ToolRuns { get; init; } = [];

    /// <summary>Bilder gehen nur mit eigenen Nachrichten ans Modell. Bilder der KI (Tool „Bild“) bleiben nur im Chat.</summary>
    public ChatMessage ToChatMessage() => new(Role, Content, Role == ChatRole.User ? AttachmentPaths : null);
}
