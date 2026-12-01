using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Chats;

/// <summary>Ein Teil des Kontexts, z.B. "Systemprompt" mit 420 Token.</summary>
/// <param name="Key">Fest für die Farbe in der Oberfläche: system, summary, tools, history, images, reserve, free.</param>
public sealed record ContextPart(string Key, string Label, int Tokens, string Detail = "");

/// <summary>
/// Woraus der Kontext beim nächsten Senden besteht (Bauplan C1, wie /context in Claude Code).
/// Die Zahlen sind Schätzungen. Nach einer Antwort ist <see cref="LastMeasured"/> die echte Zahl der Engine.
/// </summary>
public sealed record ContextBreakdown(
    int ContextLength,
    IReadOnlyList<ContextPart> Parts,
    int MessagesInContext,
    int MessagesSummarized,
    int MessagesDropped,
    int? LastMeasured)
{
    public int Used => Parts.Where(p => p.Key is not ("free" or "reserve")).Sum(p => p.Tokens);

    public double UsedShare => ContextLength <= 0 ? 0 : Math.Clamp(Used / (double)ContextLength, 0, 1);

    /// <summary>Ab drei Vierteln lohnt sich Komprimieren.</summary>
    public bool ShouldCompact => UsedShare >= 0.75 || MessagesDropped > 0;
}

public static class ContextOverview
{
    /// <summary>So viele Token kosten die Tool-Beschreibungen (Name, Satz, Schema) ungefähr.</summary>
    public static int EstimateTools(IReadOnlyList<ToolDefinition> definitions, double charsPerToken = ContextBudget.DefaultCharsPerToken) =>
        definitions.Count == 0
            ? 0
            : definitions.Sum(d => 20 + (int)Math.Ceiling((d.Name.Length + d.Description.Length + d.Parameters.ToJsonString().Length) / Math.Max(1.0, charsPerToken)));

    public static ContextBreakdown Describe(ChatRecord chat, KiProfile ki, IReadOnlyList<MessageRecord> messages,
        IReadOnlyList<ToolDefinition> tools, double charsPerToken = ContextBudget.DefaultCharsPerToken)
    {
        var length = ki.Parameters.ContextLength;
        var reserve = ContextBudget.ReserveForAnswer(length, ki.Parameters.MaxTokens);
        var system = Tokens(ki.SystemPrompt, charsPerToken);
        var summary = chat.IsCompacted ? Tokens(Compaction.SummaryBlock(chat.Summary), charsPerToken) : 0;
        var toolTokens = EstimateTools(tools, charsPerToken);
        var budget = length - reserve - system - summary - toolTokens;

        // Wie ContextBudget.Fit: von hinten auffüllen, solange Platz ist.
        var open = messages.Where(m => m.Id > chat.SummaryUntil).ToList();
        var historyTokens = 0;
        var imageTokens = 0;
        var kept = 0;
        for (var i = open.Count - 1; i >= 0; i--)
        {
            var message = open[i].ToChatMessage();
            var images = (message.ImagePaths?.Count ?? 0) * ContextBudget.TokensPerImage;
            var cost = ContextBudget.Estimate(message, charsPerToken);
            if (historyTokens + imageTokens + cost > budget)
            {
                break;
            }

            historyTokens += cost - images;
            imageTokens += images;
            kept++;
        }

        var parts = new List<ContextPart>
        {
            new("system", "Systemprompt", system),
        };
        if (summary > 0)
        {
            parts.Add(new ContextPart("summary", "Zusammenfassung", summary, $"{messages.Count(m => m.Id <= chat.SummaryUntil)} Nachrichten komprimiert"));
        }

        if (toolTokens > 0)
        {
            parts.Add(new ContextPart("tools", "Tools", toolTokens, string.Join(", ", tools.Select(t => t.Name))));
        }

        parts.Add(new ContextPart("history", "Verlauf", historyTokens, $"{kept} Nachrichten"));
        if (imageTokens > 0)
        {
            parts.Add(new ContextPart("images", "Bilder", imageTokens));
        }

        var used = parts.Sum(p => p.Tokens);
        parts.Add(new ContextPart("reserve", "Platz für die Antwort", reserve));
        parts.Add(new ContextPart("free", "Frei", Math.Max(0, length - used - reserve)));

        var lastMeasured = messages.LastOrDefault(m => m.Role == ChatRole.Assistant && m.ContextTokens is > 0)?.ContextTokens;
        return new ContextBreakdown(length, parts, kept, messages.Count - open.Count, open.Count - kept, lastMeasured);
    }

    private static int Tokens(string text, double charsPerToken) =>
        string.IsNullOrWhiteSpace(text) ? 0 : ContextBudget.TokensPerMessage + (int)Math.Ceiling(text.Trim().Length / Math.Max(1.0, charsPerToken));
}
