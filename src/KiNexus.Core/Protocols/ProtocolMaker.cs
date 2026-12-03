using System.Text;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Protocols;

/// <summary>
/// Protokoll (Bauplan N4): Aufnahme → Transkript mit Sprechern → Zusammenfassung durch die KI → Ablage in data\protokolle.
/// Lange Transkripte fasst die KI in Teilen zusammen und führt die Teile danach zusammen.
/// </summary>
public sealed class ProtocolMaker(IProtocolTranscriber transcriber, ProtocolStore store)
{
    /// <summary>Anteil des Kontexts, den ein Teil des Transkripts höchstens braucht (Rest: Anweisung und Antwort).</summary>
    public const double MaxInputShare = 0.5;

    public const int MaxSummaryTokens = 1500;

    public const string Template = """
        ## Überblick
        (2 bis 5 Sätze: worum es ging und was herauskam)

        ## Entscheidungen
        - …

        ## Aufgaben
        - [ ] Wer: Was (bis wann, falls genannt)

        ## Offene Fragen
        - …
        """;

    private const string PartInstructions = $"""
        Du schreibst ein Protokoll aus dem Transkript einer Besprechung (Spracherkennung, kann Fehler haben).
        Schreib auf Deutsch, sachlich, genau in dieser Form:

        {Template}

        Regeln: Nur was im Transkript steht, nichts erfinden. Namen der Sprecher wie im Transkript.
        Gibt es zu einem Punkt nichts, schreib „keine“. Keine Einleitung, nur das Protokoll.
        """;

    private const string MergeInstructions = $"""
        Du bekommst Teil-Protokolle einer langen Besprechung, der Reihe nach. Führe sie zu einem Protokoll zusammen.
        Doppeltes nur einmal, Aufgaben vollständig. Schreib auf Deutsch, genau in dieser Form:

        {Template}

        Nichts erfinden. Keine Einleitung, nur das Protokoll.
        """;

    public string? Problem() => transcriber.Problem();

    /// <param name="ask">Schickt eine Anfrage an die KI und gibt den Text der Antwort zurück.</param>
    public async Task<ProtocolEntry> CreateAsync(string audioPath, string? title, KiProfile ki, int speakers,
        Func<ChatRequest, CancellationToken, Task<string>> ask, IProgress<string>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var result = await transcriber.TranscribeAsync(audioPath, speakers, progress, ct).ConfigureAwait(false);
        if (result.Words.Count == 0)
        {
            throw new InvalidOperationException("In der Aufnahme wurde keine Sprache erkannt.");
        }

        var sections = ProtocolTranscript.Merge(result.Words, result.Turns);
        var parts = Split(sections, MaxChars(ki));
        var summaries = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            progress?.Report(parts.Count == 1 ? "Protokoll schreiben" : $"Protokoll schreiben, Teil {i + 1} von {parts.Count}");
            summaries.Add(await AskAsync(ask, new ChatRequest(ki, BuildPartRequest(parts[i], i, parts.Count), Think: false, MaxTokens: MaxSummaryTokens), ct)
                .ConfigureAwait(false));
        }

        var summary = summaries.Count == 1 ? summaries[0] : await AskAsync(ask,
            new ChatRequest(ki, BuildMergeRequest(summaries), Think: false, MaxTokens: MaxSummaryTokens), ct).ConfigureAwait(false);
        progress?.Report("Ablegen");
        return store.Save(audioPath, title, result.Duration, sections, summary, result.Note);
    }

    private static async Task<string> AskAsync(Func<ChatRequest, CancellationToken, Task<string>> ask, ChatRequest request, CancellationToken ct)
    {
        var text = Compaction.Clean(await ask(request, ct).ConfigureAwait(false));
        return text.Length > 0 ? text : throw new InvalidOperationException("Die KI hat kein Protokoll geschrieben.");
    }

    public static int MaxChars(KiProfile ki) =>
        Math.Max(4000, (int)(ki.Parameters.ContextLength * MaxInputShare * ContextBudget.DefaultCharsPerToken));

    /// <summary>Teilt das Transkript an Absatzgrenzen in Stücke bis maxChars (ein zu langer Absatz wird hart geteilt).</summary>
    public static IReadOnlyList<string> Split(IReadOnlyList<TranscriptSection> sections, int maxChars)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var section in sections)
        {
            var line = $"[{ProtocolTranscript.Time(section.Start)}] {section.Speaker}: {section.Text}\n";
            if (current.Length > 0 && current.Length + line.Length > maxChars)
            {
                parts.Add(current.ToString());
                current.Clear();
            }

            while (line.Length > maxChars)
            {
                parts.Add(line[..maxChars]);
                line = line[maxChars..];
            }

            current.Append(line);
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }

    public static IReadOnlyList<ChatMessage> BuildPartRequest(string transcript, int index, int count) =>
    [
        new ChatMessage(ChatRole.System, PartInstructions),
        new ChatMessage(ChatRole.User, (count > 1 ? $"Transkript, Teil {index + 1} von {count}:\n\n" : "Transkript:\n\n") + transcript + "\nSchreib das Protokoll."),
    ];

    public static IReadOnlyList<ChatMessage> BuildMergeRequest(IReadOnlyList<string> summaries)
    {
        var text = new StringBuilder();
        for (var i = 0; i < summaries.Count; i++)
        {
            text.Append($"Teil {i + 1}:\n").Append(summaries[i].Trim()).Append("\n\n");
        }

        return
        [
            new ChatMessage(ChatRole.System, MergeInstructions),
            new ChatMessage(ChatRole.User, text + "Führe die Teile zu einem Protokoll zusammen."),
        ];
    }
}
