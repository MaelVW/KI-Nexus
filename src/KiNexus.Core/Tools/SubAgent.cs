using System.Text;
using System.Text.Json;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>Grenzen für einen Unter-Chat.</summary>
/// <param name="MaxSteps">So viele Werkzeug-Aufrufe höchstens.</param>
/// <param name="MaxToolResultChars">Längere Ergebnisse (z.B. eine Webseite) werden gekürzt.</param>
/// <param name="ContextShare">Ab diesem Anteil am Kontext der KI muss der Unter-Chat zusammenfassen.</param>
/// <param name="KeepFullResults">Nur die letzten so vielen Werkzeug-Ergebnisse bleiben ganz, ältere werden zu einer Zeile (Browser: alte Seiten vergessen). 0 = alle behalten.</param>
public sealed record SubAgentLimits(int MaxSteps = 8, int MaxToolResultChars = 12_000, double ContextShare = 0.5, int MaxAnswerTokens = 1500, int KeepFullResults = 0);

/// <summary>Ergebnis eines Unter-Chats.</summary>
public sealed record SubAgentResult(string Text, IReadOnlyList<string> Images, int Tokens, bool Finished, IReadOnlyDictionary<string, string>? Data);

/// <summary>
/// Der Unter-Chat eines Tools (Bauplan W1): eigener Systemprompt mit der vollen Anleitung, eigene Werkzeuge,
/// mehrere Schritte. Nur das Ergebnis geht in den Hauptchat zurück.
/// Ablauf: Modell → Werkzeug → Ergebnis → Modell … bis es ohne Werkzeug antwortet, ein Werkzeug „fertig“ meldet
/// oder eine Grenze erreicht ist (dann muss es zusammenfassen).
/// </summary>
public static class SubAgent
{
    public static async Task<SubAgentResult> RunAsync(KiProfile ki, string instructions, string task, IReadOnlyList<SubTool> tools,
        IToolHost host, SubAgentLimits limits, CancellationToken ct)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, instructions),
            new(ChatRole.User, task),
        };
        var definitions = tools.Select(t => t.Definition).ToList();
        var maxContext = (int)(ki.Parameters.ContextLength * limits.ContextShare);
        var tokens = 0;

        for (var step = 0; ; step++)
        {
            // Grenze erreicht: ohne Werkzeuge noch einmal fragen, damit eine Zusammenfassung kommt.
            var mustFinish = step >= limits.MaxSteps || tokens >= maxContext;
            if (mustFinish)
            {
                messages.Add(new ChatMessage(ChatRole.User,
                    "Genug Schritte. Schreib jetzt das Ergebnis mit dem, was du hast. Keine weiteren Werkzeuge."));
                host.Report(new ToolStep("hinweis", "Grenze erreicht, fasse zusammen"));
            }

            var request = new ChatRequest(ki, messages, Think: false, MaxTokens: limits.MaxAnswerTokens, Tools: mustFinish ? null : definitions);
            var (text, calls, contextTokens) = await AskAsync(host, request, ct).ConfigureAwait(false);
            tokens = Math.Max(tokens, contextTokens);

            if (calls.Count == 0 || mustFinish)
            {
                return new SubAgentResult(text.Trim(), [], tokens, Finished: true, Data: null);
            }

            messages.Add(new ChatMessage(ChatRole.Assistant, text) { ToolCalls = calls });
            foreach (var call in calls)
            {
                var output = await ExecuteAsync(call, tools, host, ct).ConfigureAwait(false);
                if (output.Finish)
                {
                    return new SubAgentResult(output.Text, output.Images ?? [], tokens, Finished: true, output.Data);
                }

                var result = output.Text.Length > limits.MaxToolResultChars
                    ? output.Text[..limits.MaxToolResultChars] + "\n[… gekürzt]"
                    : output.Text;
                messages.Add(new ChatMessage(ChatRole.Tool, result) { ToolCallId = call.Id });
                if (limits.KeepFullResults > 0)
                {
                    ShortenOldResults(messages, limits.KeepFullResults);
                }

                if (output.SeeImages.Count > 0)
                {
                    // Bilder gehen nur in Benutzer-Nachrichten ans Modell. Ältere Bildschirmfotos fallen weg (sparen Kontext).
                    foreach (var old in messages.Where(m => m.Role == ChatRole.User && m.ImagePaths is { Count: > 0 }).ToList())
                    {
                        messages[messages.IndexOf(old)] = new ChatMessage(ChatRole.User, "[älteres Bildschirmfoto entfernt]");
                    }

                    messages.Add(new ChatMessage(ChatRole.User, "Bildschirmfoto zum letzten Werkzeug:", output.SeeImages));
                }
            }
        }
    }

    /// <summary>Ältere Werkzeug-Ergebnisse auf die erste Zeile kürzen (z.B. „Adresse: …“), damit der Unter-Chat lange arbeiten kann.</summary>
    internal static void ShortenOldResults(List<ChatMessage> messages, int keep)
    {
        var results = messages.Select((m, i) => (Message: m, Index: i)).Where(x => x.Message.Role == ChatRole.Tool).ToList();
        foreach (var (message, index) in results.Take(Math.Max(0, results.Count - keep)))
        {
            if (message.Content.Length > 200)
            {
                var first = message.Content.Split('\n', 2)[0];
                messages[index] = new ChatMessage(ChatRole.Tool, (first.Length > 160 ? first[..160] : first) + " [älteres Ergebnis gekürzt]")
                {
                    ToolCallId = message.ToolCallId,
                };
            }
        }
    }

    private static async Task<(string Text, IReadOnlyList<ToolCall> Calls, int ContextTokens)> AskAsync(IToolHost host, ChatRequest request, CancellationToken ct)
    {
        var text = new StringBuilder();
        IReadOnlyList<ToolCall> calls = [];
        var contextTokens = 0;
        await foreach (var chunk in host.StreamAsync(request, ct).ConfigureAwait(false))
        {
            text.Append(chunk.Text);
            calls = chunk.ToolCalls ?? calls;
            if (chunk.Stats is { } stats)
            {
                contextTokens = stats.ContextTokens > 0 ? stats.ContextTokens : stats.PromptTokens + stats.CompletionTokens;
            }
        }

        return (text.ToString(), calls, contextTokens);
    }

    private static async Task<SubToolOutput> ExecuteAsync(ToolCall call, IReadOnlyList<SubTool> tools, IToolHost host, CancellationToken ct)
    {
        var tool = tools.FirstOrDefault(t => t.Name == call.Name);
        if (tool is null)
        {
            host.Report(new ToolStep("fehler", $"Unbekanntes Werkzeug {call.Name}"));
            return new SubToolOutput($"Das Werkzeug \"{call.Name}\" gibt es nicht. Verfügbar: {string.Join(", ", tools.Select(t => t.Name))}.");
        }

        JsonElement args;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
            args = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            host.Report(new ToolStep("fehler", $"{call.Name}: Argumente unlesbar", call.ArgumentsJson));
            return new SubToolOutput("Die Argumente waren kein gültiges JSON. Versuch es nochmals.");
        }

        host.Report(new ToolStep("aufruf", $"{call.Name}({Short(args)})"));
        try
        {
            var output = await tool.Execute(args, ct).ConfigureAwait(false);
            host.Report(new ToolStep("ergebnis", Preview(output.Text)));
            return output;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Report(new ToolStep("fehler", ex.Message));
            return new SubToolOutput($"Fehler: {ex.Message}");
        }
    }

    /// <summary>Die Argumente kurz für die Karte, z.B. anfrage: "godot 4.6".</summary>
    private static string Short(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            return "";
        }

        var parts = args.EnumerateObject().Select(p => $"{p.Name}: {Preview(p.Value.ToString(), 60)}");
        return string.Join(", ", parts);
    }

    internal static string Preview(string text, int max = 160)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= max ? line : line[..max] + " …";
    }
}
