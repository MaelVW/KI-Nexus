using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Arena;

/// <summary>Was der KI-Bauer zurückgibt. Plan ist null, wenn in der Zeit kein gültiger Bot entstand.</summary>
/// <param name="Repaired">Was der Code automatisch geändert hat (leer = die KI hat es selbst geschafft).</param>
public sealed record ArenaBuildResult(JsonObject? Plan, ArenaCheck? Check, int Attempts, double Seconds, IReadOnlyList<string>? Repaired = null);

/// <summary>
/// Vorbereitungsphase der Arena (Bauplan A1): Eine KI baut aus dem Katalog einen Bot. Sie antwortet als JSON
/// (Schema mit den erlaubten Teilen), der Code prüft Budget und Regeln. Bei Fehlern bekommt sie die Fehler und versucht es nochmals,
/// bis die Zeit (Standard 3 Minuten) um ist.
/// </summary>
public sealed class ArenaBotBuilder(Func<ChatRequest, CancellationToken, IAsyncEnumerable<ChatChunk>> stream)
{
    public static readonly TimeSpan DefaultTime = TimeSpan.FromMinutes(3);

    /// <summary>Das feste Arena-Modell für den Modus „Gleiches Modell“ (Entscheid Mael, 11.12.2026).</summary>
    public static KiProfile ArenaModel() => new()
    {
        Id = "arena-qwen3-1.7b",
        DisplayName = "Qwen3 1.7B (Arena)",
        BaseModel = new BaseModelRef { Path = "models/qwen3-1.7b/qwen3-1.7b-q8_0.gguf" },
        Parameters = new KiParameters { Temperature = 0.7, TopP = 0.9, ContextLength = 8192, MaxTokens = 1500 },
    };

    /// <summary>Ein gültiger Beispiel-Bot für die Anleitung (kleine Modelle halten sich gern an ein Beispiel).</summary>
    private const string Example = """
        {"idee":"Schneller Spinner, nach dem Schlag kurz zurück","name":"Kreisel","farbe":"#2f7bff","rumpf":"mittel","antrieb":"schnell","waffe":"drehbalken","panzerung":"keine","batterie":"gross","aufrichter":"nein","zusatz":"keine","verhalten":[{"wenn":{"waffeBereit":false,"gegnerDistanz":{"max":2}},"dann":{"fahren":-0.7,"drehen":"zumGegner"}},{"wenn":{},"dann":{"fahren":1,"drehen":"zumGegner"}}]}
        """;

    public static string Instructions(ArenaCatalog catalog, string mode) => $"""
        Du baust einen Kampfroboter für eine Arena (wie Robot Wars). Antworte nur mit JSON.
        Die Arena ist rund (Radius 9 m) mit Bande. In der Mitte ist eine Grube, sie öffnet sich nach 60 Sekunden.
        Verloren hat ein Bot, wenn sein Leben 0 ist, er aus der Arena fliegt, in die Grube fällt
        oder 5 Sekunden auf dem Rücken liegt (ausser er ist invertierbar oder hat einen Aufrichter). Wer 8 Sekunden nicht fahren kann
        (z.B. hochkant an der Bande), verliert auch; der Aufrichter hilft. Nach 2 Minuten gewinnt mehr Leben.

        Teile (genau eins pro Art, Summe der Punkte höchstens Budget, Summe der Masse höchstens Höchstgewicht):
        {catalog.Describe(mode)}
        Verhalten: Liste von Regeln, die erste passende gilt (jede Sechzigstelsekunde neu). Die letzte Regel sollte immer passen (wenn: {"{}"}).
        wenn (alle angegebenen müssen stimmen): gegnerDistanz {"{min, max}"} in Metern, waffeBereit, nahAnWand, lebenUnter (0 bis 1),
        grubeOffen, nahAnGrube, aufDemRuecken (true/false).
        dann: fahren -1 (rückwärts) bis 1 (voll vorwärts), drehen: zumGegner, zurMitte, weg (vom Gegner weg), vonGrubeWeg.
        Tipps: Rechne die Punkte nach. Spinner brauchen Zeit zum Aufladen (dann kurz zurück). Wenn die Grube offen ist, nicht zur Mitte fahren.
        Beispiel für einen gültigen Bot (18 + 18 + 34 + 0 + 12 + 0 + 0 = 82 Punkte, 43 kg):
        {Example}
        Schreib in "idee" auch deine Punkte-Rechnung.
        Schreib zuerst in "idee" in einem Satz deinen Plan, dann den Bot. name: kurz und frech, farbe: #rrggbb.
        """;

    public async Task<ArenaBuildResult> BuildAsync(KiProfile ki, ArenaCatalog catalog, string mode, string wish, JsonObject? enemy,
        IProgress<string>? progress, TimeSpan time, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(time);
        var clock = Stopwatch.StartNew();
        var schema = catalog.Schema(mode);
        var task = new StringBuilder("Baue jetzt deinen Bot.");
        if (!string.IsNullOrWhiteSpace(wish))
        {
            task.Append(" Wunsch des Spielers: ").Append(wish.Trim()[..Math.Min(wish.Trim().Length, 300)]);
        }

        if (enemy is not null)
        {
            task.Append(" Der Gegner hat: ").Append(string.Join(", ", ArenaCatalog.PartKinds.Select(k => $"{k} {enemy[k]}")))
                .Append(". Kopier ihn nicht, bau etwas, das gegen ihn gewinnt.");
        }

        var messages = new List<ChatMessage> { new(ChatRole.System, Instructions(catalog, mode)), new(ChatRole.User, task.ToString()) };
        var attempts = 0;
        try
        {
            while (true)
            {
                attempts++;
                progress?.Report($"Versuch {attempts}: KI denkt nach");
                var answer = new StringBuilder();
                var lastReport = clock.Elapsed;
                await foreach (var chunk in stream(new ChatRequest(ki, messages, Think: false, MaxTokens: 1500, ResponseSchema: schema), timeout.Token)
                                   .ConfigureAwait(false))
                {
                    answer.Append(chunk.Text);
                    if (clock.Elapsed - lastReport > TimeSpan.FromSeconds(1))
                    {
                        lastReport = clock.Elapsed;
                        progress?.Report($"Versuch {attempts}: schreibt ({answer.Length} Zeichen)");
                    }
                }

                var text = answer.ToString();
                JsonObject? plan = null;
                try
                {
                    plan = JsonNode.Parse(ExtractJson(text)) as JsonObject;
                }
                catch (JsonException)
                {
                    // fällt unten in die Fehlermeldung
                }

                var check = catalog.Check(plan, mode);
                if (check.Ok)
                {
                    plan!.Remove("idee");
                    progress?.Report($"Fertig: {check.Points} Punkte, {check.Mass} kg");
                    return new ArenaBuildResult(plan, check, attempts, clock.Elapsed.TotalSeconds);
                }

                progress?.Report($"Versuch {attempts}: {check.Errors[0]}");
                // Ab dem dritten Versuch hilft der Code: Passt nur Budget oder Gewicht nicht (oder Kleinigkeiten), repariert er selbst.
                if (attempts >= 3 && catalog.Repair(plan, mode) is { } repaired)
                {
                    repaired.Plan.Remove("idee");
                    var fixedCheck = catalog.Check(repaired.Plan, mode);
                    progress?.Report($"Automatisch korrigiert: {string.Join(", ", repaired.Changes)}");
                    return new ArenaBuildResult(repaired.Plan, fixedCheck, attempts, clock.Elapsed.TotalSeconds, repaired.Changes);
                }

                messages.Add(new ChatMessage(ChatRole.Assistant, text));
                messages.Add(new ChatMessage(ChatRole.User,
                    "Der Bot ist nicht gültig:\n- " + string.Join("\n- ", check.Errors) + "\nKorrigiere das und schick den ganzen Bot nochmals."));
                // Nur die letzte Runde behalten, damit der Kontext klein bleibt.
                if (messages.Count > 6)
                {
                    messages.RemoveRange(2, 2);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Zeit um
            return new ArenaBuildResult(null, null, attempts, clock.Elapsed.TotalSeconds);
        }
    }

    /// <summary>Nimmt das JSON-Objekt aus der Antwort (falls die KI doch Text oder Codeblöcke drumherum schreibt).</summary>
    public static string ExtractJson(string text)
    {
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text;
    }
}
