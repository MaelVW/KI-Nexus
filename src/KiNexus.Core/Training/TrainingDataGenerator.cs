using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Training;

/// <summary>Woraus die KI Trainingsbeispiele schreibt.</summary>
public enum TrainingSource
{
    /// <summary>Beschreibung, wie die neue KI sein soll (Name, Ton, Regeln).</summary>
    Description,

    /// <summary>Unterlagen (eingefügt oder aus einer Datei): Fragen und Antworten daraus.</summary>
    Text,

    /// <summary>Bestehende Beispiele besser oder anders formulieren.</summary>
    Improve,
}

/// <summary>Auftrag an den Generator. TextParts: bei Text die Stücke der Unterlagen (der Reihe nach, pro Teil eines).</summary>
public sealed record TrainingGeneratorRequest(TrainingSource Source, string Description, IReadOnlyList<string> TextParts,
    IReadOnlyList<TrainingExample> Existing, int Count, string Style, string? SystemPrompt);

/// <summary>Stand nach einem Teil: wie viele behalten, doppelt oder leer, und ein Fehler, falls der Teil nicht ging.</summary>
public sealed record TrainingGeneratorProgress(int Part, int Parts, int Kept, int Duplicates, int Empty, string? Error);

/// <summary>
/// Trainingsset mit einer KI erzeugen (Bauplan N6): in Teilen zu je 10 Beispielen, mit JSON-Schema, ohne Doppelte.
/// Die Beispiele kommen in eine Vorschau, nicht direkt in den Datensatz.
/// </summary>
public static class TrainingDataGenerator
{
    public const int PerPart = 10;
    public const int MinCount = 1;
    public const int MaxCount = 200;

    /// <summary>Höchstens so viele schon erzeugte Fragen gehen als „gibt es schon“ in die nächste Anfrage.</summary>
    public const int MaxKnownQuestions = 40;

    public static readonly JsonObject Schema = new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["beispiele"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["frage"] = new JsonObject { ["type"] = "string" }, ["antwort"] = new JsonObject { ["type"] = "string" } },
                    ["required"] = new JsonArray("frage", "antwort"),
                },
            },
        },
        ["required"] = new JsonArray("beispiele"),
    };

    public static async Task<IReadOnlyList<TrainingExample>> GenerateAsync(TrainingGeneratorRequest request, KiProfile ki,
        Func<ChatRequest, CancellationToken, Task<string>> ask, IProgress<TrainingGeneratorProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var count = Math.Clamp(request.Count, MinCount, MaxCount);
        var parts = (count + PerPart - 1) / PerPart;
        var result = new List<TrainingExample>();
        var seen = new HashSet<string>(request.Existing.Select(e => Normalize(e.Question)));
        for (var part = 0; part < parts && result.Count < count; part++)
        {
            ct.ThrowIfCancellationRequested();
            var wanted = Math.Min(PerPart, count - result.Count);
            int duplicates = 0, empty = 0;
            string? error = null;
            try
            {
                var messages = BuildMessages(request, part, wanted, result.Select(e => e.Question).TakeLast(MaxKnownQuestions).ToList());
                var schema = (JsonObject)Schema.DeepClone();
                var answer = await ask(new ChatRequest(ki, messages, Think: false, MaxTokens: 4096, ResponseSchema: schema), ct).ConfigureAwait(false);
                foreach (var example in Parse(answer, request.SystemPrompt))
                {
                    if (example.Question.Length == 0 || example.Answer.Length == 0)
                    {
                        empty++;
                    }
                    else if (!seen.Add(Normalize(example.Question)) && request.Source != TrainingSource.Improve)
                    {
                        duplicates++;
                    }
                    else if (result.Count < count)
                    {
                        result.Add(example);
                    }
                }
            }
            catch (Exception ex) when (ex is InferenceException or HttpRequestException or IOException or JsonException or InvalidOperationException)
            {
                error = ex.Message;
            }

            progress?.Report(new TrainingGeneratorProgress(part + 1, parts, result.Count, duplicates, empty, error));
        }

        return result;
    }

    public static IReadOnlyList<ChatMessage> BuildMessages(TrainingGeneratorRequest request, int part, int wanted, IReadOnlyList<string> known)
    {
        var style = string.IsNullOrWhiteSpace(request.Style) ? "Deutsch, natürlich" : request.Style.Trim();
        var system = $"""
            Du schreibst Trainingsbeispiele (Frage des Benutzers und ideale Antwort der KI) für das Feintuning einer kleinen KI.
            Sprache und Stil der Antworten: {style}.
            Regeln: abwechslungsreiche, realistische Fragen; Antworten genau so, wie die neue KI antworten soll; nichts erfinden,
            was der Auftrag nicht hergibt. Antworte nur mit JSON: {"{"}"beispiele":[{"{"}"frage":"…","antwort":"…"{"}"}]{"}"}.
            """;

        var task = new StringBuilder();
        switch (request.Source)
        {
            case TrainingSource.Description:
                task.Append("So soll die neue KI sein:\n").Append(request.Description.Trim()).Append("\n\n")
                    .Append(CultureInfo.InvariantCulture, $"Schreib {wanted} Beispiele, die genau dieses Verhalten zeigen (auch Fragen nach Name, Ton und Grenzen).");
                break;
            case TrainingSource.Text:
                var text = request.TextParts.Count == 0 ? "" : request.TextParts[part % request.TextParts.Count];
                task.Append("Unterlagen:\n").Append(text.Trim()).Append("\n\n")
                    .Append(CultureInfo.InvariantCulture, $"Schreib {wanted} Fragen, die man zu diesen Unterlagen stellen könnte, mit richtigen Antworten nur aus den Unterlagen.");
                if (request.Description.Trim().Length > 0)
                {
                    task.Append("\nZusätzlich: ").Append(request.Description.Trim());
                }

                break;
            case TrainingSource.Improve:
                var slice = request.Existing.Skip(part * PerPart).Take(PerPart).ToList();
                task.Append("Diese Beispiele gibt es:\n");
                foreach (var example in slice)
                {
                    task.Append("- Frage: ").Append(example.Question).Append("\n  Antwort: ").Append(example.Answer).Append('\n');
                }

                task.Append(CultureInfo.InvariantCulture, $"\nSchreib {wanted} verbesserte Beispiele: klarere Antworten, und dieselben Fragen anders formuliert.");
                if (request.Description.Trim().Length > 0)
                {
                    task.Append("\nWunsch: ").Append(request.Description.Trim());
                }

                break;
        }

        if (known.Count > 0 && request.Source != TrainingSource.Improve)
        {
            task.Append("\n\nDiese Fragen gibt es schon, schreib andere:\n").AppendJoin('\n', known.Select(q => "- " + Short(q, 120)));
        }

        return [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, task.ToString())];
    }

    /// <summary>Liest die Antwort: JSON mit „beispiele“ (auch in ```-Blöcken), sonst Zeile für Zeile wie ein JSONL-Import.</summary>
    public static IReadOnlyList<TrainingExample> Parse(string answer, string? systemPrompt)
    {
        var text = Compaction.Clean(answer ?? "");
        var system = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt.Trim();
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                if (JsonNode.Parse(text[start..(end + 1)])?["beispiele"] is JsonArray items)
                {
                    return [.. items.OfType<JsonObject>().Select(item => new TrainingExample(
                        Value(item, "frage"), Value(item, "antwort"), system))];
                }
            }
            catch (JsonException)
            {
                // weiter mit dem toleranten Lesen
            }
        }

        return [.. text.Split('\n').Select(TrainingDataset.ParseLine).OfType<TrainingExample>().Select(e => e with { System = system ?? e.System })];
    }

    /// <summary>Für den Vergleich auf Doppelte: klein, ohne Satzzeichen und doppelte Leerzeichen.</summary>
    public static string Normalize(string question)
    {
        var text = new StringBuilder();
        foreach (var c in question.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                text.Append(c);
            }
            else if (text.Length > 0 && text[^1] != ' ')
            {
                text.Append(' ');
            }
        }

        return text.ToString().Trim();
    }

    /// <summary>Teilt Unterlagen in Stücke von etwa maxChars (an Absätzen), für einen Teil je ein Stück.</summary>
    public static IReadOnlyList<string> SplitText(string text, int maxChars = 3000)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var paragraph in text.Replace("\r", "", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length > 0 && current.Length + paragraph.Length > maxChars)
            {
                parts.Add(current.ToString().Trim());
                current.Clear();
            }

            current.Append(paragraph.Length > maxChars ? paragraph[..maxChars] : paragraph).Append("\n\n");
        }

        if (current.ToString().Trim().Length > 0)
        {
            parts.Add(current.ToString().Trim());
        }

        return parts;
    }

    private static string Value(JsonObject item, string name) => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
