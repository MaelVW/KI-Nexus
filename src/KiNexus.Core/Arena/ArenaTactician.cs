using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Arena;

/// <summary>Die Antwort der KI im Kampf: Taktik, Tempo und ein kurzer Spruch für die Anzeige.</summary>
public sealed record ArenaTactic(string Tactic, double Speed, string Comment);

/// <summary>
/// KI-Taktik im Kampf (Bauplan A2): Die KI bekommt alle paar Sekunden einen kurzen Lagebericht und wählt eine Taktik.
/// Der Bot führt sie bis zur nächsten Entscheidung aus. Antwort als JSON nach Schema, damit auch kleine Modelle gültig antworten.
/// Dauert es zu lange, bleibt die alte Taktik (der Kampf wartet nie auf die KI).
/// </summary>
public sealed class ArenaTactician(Func<ChatRequest, CancellationToken, IAsyncEnumerable<ChatChunk>> stream)
{
    /// <summary>Wie in sim.js (TAKTIKEN).</summary>
    public static readonly string[] Tactics = ["angreifen", "zurueckziehen", "umkreisen", "zurMitte", "vonGrubeWeg", "warten", "regeln"];

    public static readonly TimeSpan MaxThinking = TimeSpan.FromSeconds(6);

    public static string Instructions(string botName) => $"""
        Du steuerst den Kampfroboter „{botName}“ in einer Arena (wie Robot Wars). Alle paar Sekunden bekommst du die Lage
        und wählst eine Taktik für die nächsten Sekunden. Antworte nur mit JSON.
        Taktiken: angreifen (auf den Gegner zu), zurueckziehen (weg vom Gegner, z.B. bis die Waffe wieder bereit ist),
        umkreisen (seitlich um ihn herum, gut für Angriffe von der Seite), zurMitte, vonGrubeWeg, warten (stehen, zum Gegner drehen),
        regeln (deine vorbereiteten Regeln).
        tempo: 0 bis 1. kommentar: ein kurzer, frecher Satz für das Publikum (höchstens 60 Zeichen).
        Verloren hat, wer kein Leben mehr hat, aus der Arena fliegt, in die offene Grube fällt oder lange festliegt.
        Ist die Grube offen und der Gegner nahe daran: hineinschieben. Bist du nahe an der Grube: vonGrubeWeg.
        """;

    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["kommentar"] = new JsonObject { ["type"] = "string", ["maxLength"] = 80 },
            ["taktik"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Tactics.Select(t => (JsonNode?)t)]) },
            ["tempo"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
        },
        ["required"] = new JsonArray("kommentar", "taktik", "tempo"),
    };

    /// <summary>Fragt die KI. Null, wenn sie zu lange braucht oder Unsinn antwortet.</summary>
    public async Task<ArenaTactic?> DecideAsync(KiProfile ki, string botName, JsonObject situation, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MaxThinking);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, Instructions(botName)),
            new(ChatRole.User, "Lage:\n" + situation.ToJsonString()),
        };
        var answer = new StringBuilder();
        try
        {
            await foreach (var chunk in stream(new ChatRequest(ki, messages, Think: false, MaxTokens: 120, ResponseSchema: Schema()), timeout.Token)
                               .ConfigureAwait(false))
            {
                answer.Append(chunk.Text);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(ArenaBotBuilder.ExtractJson(answer.ToString())) is not JsonObject json)
            {
                return null;
            }

            var tactic = json["taktik"] is JsonValue t && t.TryGetValue<string>(out var s) && Tactics.Contains(s) ? s : null;
            if (tactic is null)
            {
                return null;
            }

            var speed = json["tempo"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
                ? Math.Clamp(double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture), 0, 1)
                : 1;
            var comment = json["kommentar"] is JsonValue c && c.TryGetValue<string>(out var text) ? text.Trim() : "";
            return new ArenaTactic(tactic, Math.Round(speed, 2), comment.Length > 80 ? comment[..80] : comment);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
