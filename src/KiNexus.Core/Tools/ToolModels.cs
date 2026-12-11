using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>
/// Ein Tool für den Chat (Bauplan W1). Im Hauptchat steht davon nur Name und ein Satz.
/// Die eigentliche Arbeit macht das Tool in einem eigenen Unter-Chat (siehe <see cref="SubAgent"/>),
/// damit Anleitungen und Zwischenergebnisse den Kontext des Hauptchats nicht füllen.
/// </summary>
public interface ITool
{
    /// <summary>Name für das Modell, z.B. "websuche" (nur Kleinbuchstaben und _).</summary>
    string Name { get; }

    /// <summary>Für die Oberfläche, z.B. "Websuche".</summary>
    string DisplayName { get; }

    /// <summary>Ein Satz für den Hauptchat: wann das Tool hilft.</summary>
    string ShortDescription { get; }

    /// <summary>Warum das Tool mit dieser KI gerade nicht geht (z.B. "braucht NVIDIA"). Null = geht.</summary>
    string? Unavailable(KiProfile ki);

    Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct);
}

/// <summary>Was die Hauptchat-KI dem Tool gibt: einen Auftrag in eigenen Worten.</summary>
/// <param name="PreviousRuns">Frühere Läufe dieses Tools im selben Chat (z.B. das letzte Bild für „heller“).</param>
public sealed record ToolInvocation(long ChatId, KiProfile Ki, string Task, IReadOnlyList<ToolRun> PreviousRuns)
{
    /// <summary>Bilder, die der Benutzer an die Frage gehängt hat (volle Pfade bei den Anhängen des Chats).</summary>
    public IReadOnlyList<string> UserImages { get; init; } = [];

    /// <summary>Alle Bilder und Videos im Chat (angehängt oder aus Tools), älteste zuerst. Für „mach daraus ein Video“ oder „mach weiter“.</summary>
    public IReadOnlyList<string> ChatMedia { get; init; } = [];
}

/// <summary>Was ein Tool von der App braucht: das Modell, Rückfragen und den Fortschritt für die Tool-Karte.</summary>
public interface IToolHost
{
    /// <summary>Fragt die KI (Unter-Chat). Lädt das Modell bei Bedarf.</summary>
    IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, CancellationToken ct);

    /// <summary>Fragt den Benutzer (z.B. vor dem Schreiben einer Datei). True = erlaubt.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>
    /// Wie oben, mit Risiko: Je nach Einstellung (Manuell / Auto / Immer erlauben) erlaubt die App das ohne Nachfrage.
    /// Hosts ohne Modus (z.B. in Tests) fragen einfach.
    /// </summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText, ConfirmRisk risk) => ConfirmAsync(title, message, confirmText);

    /// <summary>Ein Schritt für die Tool-Karte (live).</summary>
    void Report(ToolStep step);
}

/// <summary>Wie heikel eine Aktion ist, die der Benutzer bestätigen soll.</summary>
public enum ConfirmRisk
{
    /// <summary>Leicht rückgängig oder abgeschottet (Datei im Arbeitsordner mit .bak, Code ohne Internet). „Auto“ erlaubt das.</summary>
    Low,

    /// <summary>Kann etwas kaufen, senden oder fremde Dateien ändern. „Auto“ fragt, nur „Immer erlauben“ nicht.</summary>
    High,

    /// <summary>Eine echte Frage der KI an den Benutzer (ja/nein). Wird immer gefragt.</summary>
    Question,
}

/// <summary>Einstellung, wann Tools nachfragen (<see cref="Settings.ToolSettings.ConfirmMode"/>).</summary>
public static class ConfirmModes
{
    public const string Manual = "manuell";
    public const string Auto = "auto";
    public const string Always = "immer";

    /// <summary>True = ohne Nachfrage erlauben.</summary>
    public static bool AutoAllows(string? mode, ConfirmRisk risk) => risk switch
    {
        ConfirmRisk.Question => false,
        ConfirmRisk.Low => mode is Auto or Always,
        _ => mode is Always,
    };
}

/// <summary>Ein Schritt im Unter-Chat, für die Tool-Karte.</summary>
/// <param name="Kind">"aufruf", "ergebnis", "hinweis", "fehler", "auto" (ohne Nachfrage erlaubt) oder "änderung" (Datei, Detail = Diff).</param>
public sealed record ToolStep(string Kind, string Title, string Detail = "");

/// <summary>Ergebnis eines Tools.</summary>
/// <param name="Text">Geht als Tool-Ergebnis zurück an die Hauptchat-KI (kurz halten).</param>
/// <param name="Images">Bilder für den Chat (volle Pfade, schon bei den Anhängen des Chats).</param>
/// <param name="EndsTurn">True = die Antwort ist fertig, ohne dass die Hauptchat-KI nochmals schreibt (z.B. nach einem Bild: Modell ist entladen).</param>
/// <param name="Data">Was sich das Tool für spätere Läufe merken will (z.B. Prompt und Seed des Bildes).</param>
public sealed record ToolResult(string Text, IReadOnlyList<string>? Images = null, bool EndsTurn = false, IReadOnlyDictionary<string, string>? Data = null)
{
    public bool Failed { get; init; }

    public static ToolResult Error(string message) => new(message) { Failed = true };
}

/// <summary>Ein fertiger Tool-Lauf, gespeichert bei der Antwort (chats.db, Spalte tool_runs).</summary>
public sealed record ToolRun
{
    public string Tool { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Task { get; init; } = "";
    public IReadOnlyList<ToolStep> Steps { get; init; } = [];
    public string Result { get; init; } = "";
    public bool Failed { get; init; }

    /// <summary>Token im Unter-Chat (so viel hat der Hauptchat gespart).</summary>
    public int SubTokens { get; init; }

    public long DurationMs { get; init; }
    public IReadOnlyList<string> Images { get; init; } = [];
    public IReadOnlyDictionary<string, string> Data { get; init; } = new Dictionary<string, string>();

    /// <summary>Eine Zeile für die zugeklappte Karte, z.B. "Websuche · 4 Schritte · 1 820 Token im Unter-Chat · 12 s".</summary>
    public string Summary => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{DisplayName} · {Steps.Count(s => s.Kind == "aufruf")} Schritte · {SubTokens:N0} Token im Unter-Chat · {DurationMs / 1000.0:0.#} s{(Failed ? " · Fehler" : "")}")
        .Replace(",", "'", StringComparison.Ordinal);
}

/// <summary>Ein Werkzeug im Unter-Chat (z.B. "suchen", "seite_lesen").</summary>
public sealed record SubTool(string Name, string Description, JsonObject Parameters, Func<JsonElement, CancellationToken, Task<SubToolOutput>> Execute)
{
    public ToolDefinition Definition => new(Name, Description, Parameters);
}

/// <summary>Antwort eines Unter-Werkzeugs.</summary>
/// <param name="Finish">True = der Unter-Chat ist damit fertig (z.B. Bild erzeugt), kein weiterer Schritt.</param>
public sealed record SubToolOutput(string Text, IReadOnlyList<string>? Images = null, bool Finish = false, IReadOnlyDictionary<string, string>? Data = null)
{
    /// <summary>Bilder, die das Modell im Unter-Chat sehen soll (z.B. ein Bildschirmfoto im Browser). Nur bei KIs, die Bilder verstehen.</summary>
    public IReadOnlyList<string> SeeImages { get; init; } = [];
}

/// <summary>Kleine Helfer für JSON-Schemas der Werkzeuge.</summary>
public static class ToolSchema
{
    /// <summary>Ein Objekt mit Text-Feldern, z.B. Object(("anfrage", "Suchbegriffe", true)).</summary>
    public static JsonObject Object(params (string Name, string Description, bool Required)[] fields) => Object(
        fields.Select(f => (f.Name, (JsonNode)new JsonObject { ["type"] = "string", ["description"] = f.Description }, f.Required)).ToArray());

    public static JsonObject Object(params (string Name, JsonNode Schema, bool Required)[] fields)
    {
        var properties = new JsonObject();
        foreach (var field in fields)
        {
            properties[field.Name] = field.Schema;
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(fields.Where(f => f.Required).Select(f => (JsonNode)f.Name).ToArray()),
        };
    }

    public static JsonNode Text(string description) => new JsonObject { ["type"] = "string", ["description"] = description };

    public static JsonNode Number(string description) => new JsonObject { ["type"] = "integer", ["description"] = description };

    public static JsonNode Choice(string description, params string[] values) =>
        new JsonObject { ["type"] = "string", ["description"] = description, ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()) };

    public static JsonNode Flag(string description) => new JsonObject { ["type"] = "boolean", ["description"] = description };

    /// <summary>Liest ein Text-Argument. Fehlt es, kommt "" zurück.</summary>
    public static string GetText(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString()
            : "";

    public static int? GetNumber(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number
            : value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed) ? parsed : null
            : null;

    public static bool GetFlag(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
        && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && value.GetString() is "true" or "ja"));
}
