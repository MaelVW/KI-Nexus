using System.Text;
using KiNexus.Core.Inference;

namespace KiNexus.Core.Chats;

/// <summary>
/// Komprimieren (Bauplan C2): Die aktuelle KI fasst ältere Nachrichten zusammen. Die Zusammenfassung steht danach im
/// Systemprompt, die zusammengefassten Nachrichten gehen nicht mehr ans Modell. Im Chat bleiben sie sichtbar.
/// </summary>
public static class Compaction
{
    /// <summary>Die letzten 4 Nachrichten (2 Fragen mit Antwort) bleiben wörtlich.</summary>
    public const int DefaultKeepMessages = 4;

    public const int MaxSummaryTokens = 1200;

    /// <summary>Höchstens so viel vom Kontext darf der Text zum Zusammenfassen brauchen (der Rest ist für Anleitung und Antwort).</summary>
    public const double MaxInputShare = 0.6;

    private const string Instructions = """
        Du fasst ein Gespräch zusammen, damit es mit weniger Platz weitergehen kann.
        Schreib auf Deutsch, sachlich, in Stichpunkten:
        - worum es geht und was das Ziel ist,
        - Entscheide, Fakten, Namen, Zahlen, Pfade und Code-Stellen, die noch wichtig sind,
        - was erledigt ist und was noch offen ist,
        - Vorlieben und Wünsche des Benutzers.
        Nichts erfinden, nichts weglassen, was später fehlen würde. Keine Einleitung, nur die Zusammenfassung.
        """;

    /// <summary>Welche Nachrichten zusammengefasst werden: alles nach der letzten Zusammenfassung ausser den letzten.</summary>
    public static IReadOnlyList<MessageRecord> Select(IReadOnlyList<MessageRecord> messages, long summaryUntil, int keepMessages)
    {
        var open = messages.Where(m => m.Id > summaryUntil).ToList();
        var count = open.Count - Math.Max(0, keepMessages);

        // Nicht mitten zwischen Frage und Antwort schneiden: Die erste behaltene Nachricht soll eine Frage sein.
        while (count > 0 && count < open.Count && open[count].Role != ChatRole.User)
        {
            count--;
        }

        return count <= 0 ? [] : open.Take(count).ToList();
    }

    /// <summary>Anfrage an die KI. Zu lange Texte werden von vorne gekürzt, damit die Anfrage in den Kontext passt.</summary>
    public static IReadOnlyList<ChatMessage> BuildRequest(string previousSummary, IReadOnlyList<MessageRecord> messages, int contextLength)
    {
        var maxChars = (int)(contextLength * MaxInputShare * ContextBudget.DefaultCharsPerToken);
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(previousSummary))
        {
            text.Append("Bisherige Zusammenfassung:\n").Append(previousSummary.Trim()).Append("\n\nNeue Nachrichten:\n");
        }

        foreach (var message in messages)
        {
            var who = message.Role == ChatRole.User ? "Benutzer" : "KI";
            text.Append(who).Append(": ").Append(message.Content.Trim());
            if (message.AttachmentPaths.Count > 0)
            {
                text.Append($" [{message.AttachmentPaths.Count} Bild(er)]");
            }

            foreach (var run in message.ToolRuns)
            {
                text.Append($"\n[Tool {run.DisplayName}: {Short(run.Result, 600)}]");
            }

            text.Append("\n\n");
        }

        var body = text.ToString();
        if (body.Length > maxChars)
        {
            body = "[… Anfang gekürzt]\n" + body[^maxChars..];
        }

        return
        [
            new ChatMessage(ChatRole.System, Instructions),
            new ChatMessage(ChatRole.User, body + "Fasse das zusammen."),
        ];
    }

    /// <summary>So steht die Zusammenfassung im Systemprompt.</summary>
    public static string SummaryBlock(string summary) =>
        "Zusammenfassung des bisherigen Gesprächs (ältere Nachrichten, komprimiert):\n" + summary.Trim();

    /// <summary>Entfernt Denk-Blöcke und Leerraum.</summary>
    public static string Clean(string text)
    {
        var cleaned = text;
        var end = cleaned.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (end >= 0)
        {
            cleaned = cleaned[(end + "</think>".Length)..];
        }

        return cleaned.Trim();
    }

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + " …";
}
