using System.Globalization;
using System.Text;
using KiNexus.Core.Kis;
using KiNexus.Core.Knowledge;

namespace KiNexus.Core.Tools;

/// <summary>
/// Wissen (Bauplan Module N1): sucht in freigegebenen Ordnern (PDF, Word, Text, Code) und antwortet mit Quellen.
/// Liest vor jeder Suche neue und geänderte Dateien ein (unveränderte kosten fast nichts). Schreibt nie.
/// </summary>
public sealed class KnowledgeTool(KnowledgeBase knowledge, Func<int> maxSteps) : ITool
{
    public const int HitsPerSearch = 6;

    public string Name => "wissen";

    public string DisplayName => "Wissen";

    public string ShortDescription => "Sucht in den eigenen Dokumenten des Benutzers (freigegebene Ordner: PDF, Word, Notizen, Code) und antwortet mit Quellen. "
        + "Nutzen bei Fragen zu seinen Unterlagen, Verträgen, Notizen oder Projekten.";

    public string? Unavailable(KiProfile ki) => knowledge.Problem();

    public string Instructions() => $"""
        Du suchst für eine andere KI in den Dokumenten des Benutzers.
        Ordner: {string.Join("; ", knowledge.Folders)}
        Werkzeuge: suchen(anfrage), umgebung(stelle), dateien().
        - suchen findet die {HitsPerSearch} passendsten Stellen. Formuliere die Anfrage als Frage oder mit den wichtigen Begriffen.
          Findest du nichts Passendes, such nochmals mit anderen Wörtern (Synonyme, Fachbegriffe, Deutsch und Englisch).
        - umgebung zeigt den Text vor und nach einer Stelle (Nummer aus suchen), wenn ein Satz abgeschnitten ist.
        - dateien listet, was eingelesen ist.
        Antwort am Ende (ohne Werkzeug): auf Deutsch, nur mit dem, was in den Stellen steht. Nichts dazuerfinden.
        Nenne nach jeder Aussage die Quelle in Klammern, z.B. (Mietvertrag.pdf, S. 3).
        Steht die Antwort nicht in den Dokumenten, sag das klar.
        """;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        if (knowledge.Problem() is { } problem)
        {
            return ToolResult.Error(problem);
        }

        host.Report(new ToolStep("aufruf", "Ordner prüfen"));
        var progress = new Progress<string>(text => host.Report(new ToolStep("hinweis", text)));
        var update = await knowledge.UpdateAsync(progress, ct).ConfigureAwait(false);
        var status = await knowledge.GetStatusAsync(ct).ConfigureAwait(false);
        host.Report(new ToolStep("ergebnis", $"{status.Files} Dateien, {status.Chunks} Stellen", update.ToString()));
        if (status.Chunks == 0)
        {
            return ToolResult.Error("In den Wissensordnern ist noch nichts Lesbares (PDF mit Text, Word, Text- oder Code-Dateien).");
        }

        var tools = new List<SubTool>
        {
            new("suchen", "Findet die passendsten Stellen in den Dokumenten.",
                ToolSchema.Object(("anfrage", "Frage oder Suchbegriffe", true)),
                async (args, token) => new SubToolOutput(await SearchAsync(ToolSchema.GetText(args, "anfrage"), token).ConfigureAwait(false))),
            new("umgebung", "Zeigt den Text rund um eine Stelle.",
                ToolSchema.Object(("stelle", ToolSchema.Number("Nummer der Stelle aus suchen, z.B. 1234"), true)),
                async (args, token) => new SubToolOutput(await AroundAsync(ToolSchema.GetNumber(args, "stelle"), token).ConfigureAwait(false))),
            new("dateien", "Listet die eingelesenen Dateien.", new System.Text.Json.Nodes.JsonObject { ["type"] = "object", ["properties"] = new System.Text.Json.Nodes.JsonObject() },
                async (_, token) => new SubToolOutput(await ListAsync(token).ConfigureAwait(false))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: 12_000, MaxAnswerTokens: 2048), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Das Tool Wissen hat kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    public async Task<string> SearchAsync(string query, CancellationToken ct)
    {
        var hits = await knowledge.SearchAsync(query, HitsPerSearch, ct).ConfigureAwait(false);
        if (hits.Count == 0)
        {
            return $"Nichts gefunden zu: {query}";
        }

        var text = new StringBuilder($"Stellen zu „{query}“ (beste zuerst):\n");
        foreach (var hit in hits)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n[Stelle {hit.Chunk.Id}] {hit.Source} ({hit.Chunk.Path})\n{hit.Chunk.Text}\n");
        }

        return text.ToString();
    }

    public async Task<string> AroundAsync(int? chunkId, CancellationToken ct)
    {
        if (chunkId is not int id)
        {
            return "Gib die Nummer einer Stelle an (aus suchen).";
        }

        var chunks = await knowledge.Store.GetNeighborsAsync(id, 1, ct).ConfigureAwait(false);
        if (chunks.Count == 0)
        {
            return $"Die Stelle {id} gibt es nicht.";
        }

        var first = chunks[0];
        var text = new StringBuilder($"Umgebung von Stelle {id} in {first.Path}:\n");
        foreach (var chunk in chunks)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n[Stelle {chunk.Id}{(chunk.Page > 0 ? $", S. {chunk.Page}" : "")}]\n{chunk.Text}\n");
        }

        return text.ToString();
    }

    public async Task<string> ListAsync(CancellationToken ct)
    {
        var files = await knowledge.Store.ListFilesAsync(ct).ConfigureAwait(false);
        var text = new StringBuilder($"{files.Count} Dateien:\n");
        foreach (var file in files.Take(200))
        {
            text.Append("- ").Append(file.Path).Append(file.Error is null ? $" ({file.Chunks} Stellen)" : $" (nicht lesbar: {file.Error})").Append('\n');
        }

        if (files.Count > 200)
        {
            text.Append("… und weitere.\n");
        }

        return text.ToString();
    }
}
