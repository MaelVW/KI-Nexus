using System.Globalization;
using System.Text;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>
/// Rechner: genaue Rechnungen und Datumsrechnungen. Sprachmodelle verrechnen sich oft bei Zahlen und Tagen,
/// das Tool rechnet exakt. Läuft ganz lokal.
/// </summary>
public sealed class CalculatorTool(Func<DateTime> now) : ITool
{
    public static readonly CultureInfo Swiss = CultureInfo.GetCultureInfo("de-CH");

    public string Name => "rechner";

    public string DisplayName => "Rechner";

    public string ShortDescription => "Rechnet genau: Formeln, Prozent, Zinsen, Einheiten-Umrechnungen und Datum (Tage zwischen zwei Daten, Wochentag, Datum plus Tage).";

    public string? Unavailable(KiProfile ki) => null;

    public string Instructions() => string.Create(CultureInfo.InvariantCulture, $"""
        Du rechnest für eine andere KI. Heute ist {now().ToString("dddd, d. MMMM yyyy", Swiss)}.
        Werkzeuge:
        - rechnen(ausdruck): z.B. "1250 * 1.077^5" oder "round(17.5 / 3, 2)". Erlaubt: + - * / % ^ ( ),
          sqrt abs round floor ceil sin cos tan ln log log2 exp min max, pi, e. Dezimalpunkt, keine Einheiten im Ausdruck.
        - tage_zwischen(von, bis): Daten als JJJJ-MM-TT.
        - datum_plus(datum, tage): Datum als JJJJ-MM-TT, Tage auch negativ.
        Rechne jede Zahl mit einem Werkzeug, nie im Kopf. Prozent: 15 % von 80 = 0.15 * 80.
        Antwort am Ende (ohne Werkzeug): kurz auf Deutsch, das Ergebnis und der Rechenweg in einer Zeile.
        """);

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var tools = new List<SubTool>
        {
            new("rechnen", "Rechnet einen Ausdruck genau aus.", ToolSchema.Object(("ausdruck", "Formel, z.B. 3 * (4 + 5)^2", true)),
                (args, _) => Task.FromResult(new SubToolOutput(Calculate(ToolSchema.GetText(args, "ausdruck"))))),
            new("tage_zwischen", "Tage zwischen zwei Daten.", ToolSchema.Object(("von", "JJJJ-MM-TT", true), ("bis", "JJJJ-MM-TT", true)),
                (args, _) => Task.FromResult(new SubToolOutput(DaysBetween(ToolSchema.GetText(args, "von"), ToolSchema.GetText(args, "bis"))))),
            new("datum_plus", "Datum plus (oder minus) Tage.", ToolSchema.Object(("datum", "JJJJ-MM-TT", true), ("tage", "Anzahl Tage", true)),
                (args, _) => Task.FromResult(new SubToolOutput(AddDays(ToolSchema.GetText(args, "datum"), ToolSchema.GetText(args, "tage"))))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 10, MaxAnswerTokens: 800), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Der Rechner hat kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    public static string Calculate(string expression)
    {
        try
        {
            return $"{expression.Trim()} = {MathExpression.Format(MathExpression.Evaluate(expression))}";
        }
        catch (FormatException ex)
        {
            return $"Fehler in „{expression}“: {ex.Message}";
        }
    }

    public static string DaysBetween(string from, string to) =>
        TryDate(from, out var a) && TryDate(to, out var b)
            ? $"Von {Long(a)} bis {Long(b)}: {(b - a).TotalDays:0} Tage ({Math.Abs((b - a).TotalDays) / 7:0.#} Wochen)."
            : "Daten bitte als JJJJ-MM-TT, z.B. 2026-12-24.";

    public static string AddDays(string date, string days) =>
        TryDate(date, out var d) && int.TryParse(days.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? $"{Long(d)} {(n >= 0 ? "plus" : "minus")} {Math.Abs(n)} Tage = {Long(d.AddDays(n))}."
            : "Datum als JJJJ-MM-TT und Tage als ganze Zahl.";

    private static bool TryDate(string text, out DateTime date) =>
        DateTime.TryParseExact(text.Trim(), ["yyyy-MM-dd", "d.M.yyyy", "dd.MM.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static string Long(DateTime date) => date.ToString("dddd, d. MMMM yyyy", Swiss);
}

/// <summary>
/// Gedächtnis: Notizen, die über alle Chats bleiben (z.B. Vorlieben, Namen, Projekte). Eine Markdown-Datei
/// (data\gedaechtnis.md), die man auch von Hand lesen und ändern kann. Löschen fragt nach.
/// </summary>
public sealed class MemoryTool(string file, Func<DateTime> now) : ITool
{
    public const int MaxEntries = 500;
    public const int MaxEntryChars = 500;

    public string Name => "gedaechtnis";

    public string DisplayName => "Gedächtnis";

    public string ShortDescription => "Merkt sich Dinge über alle Chats hinweg (Vorlieben, Namen, Projekte, Abmachungen) und findet sie wieder. "
        + "Nutzen, wenn der Benutzer „merk dir …“ sagt oder nach früher Gesagtem fragt.";

    public string? Unavailable(KiProfile ki) => null;

    public string File => file;

    public const string Instructions = """
        Du verwaltest das Gedächtnis einer anderen KI: kurze Notizen, die über alle Chats bleiben.
        Werkzeuge: merken(notiz), suchen(begriff), alle_lesen(), vergessen(nummer).
        - merken: eine Notiz pro Tatsache, kurz und eigenständig verständlich (z.B. "Mael mag Katzen."). Vorher suchen, damit nichts doppelt ist.
        - Stimmt eine alte Notiz nicht mehr: alte vergessen, neue merken.
        - suchen findet Notizen mit dem Begriff; mit leerem Begriff oder alle_lesen siehst du alles.
        Antwort am Ende (ohne Werkzeug): kurz auf Deutsch, was gemerkt, gefunden oder vergessen wurde.
        """;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var tools = new List<SubTool>
        {
            new("merken", "Speichert eine Notiz.", ToolSchema.Object(("notiz", "Eine Tatsache, ein Satz", true)),
                async (args, token) => new SubToolOutput(await RememberAsync(ToolSchema.GetText(args, "notiz"), token).ConfigureAwait(false))),
            new("suchen", "Sucht Notizen (alle Wörter müssen vorkommen).", ToolSchema.Object(("begriff", "Suchwörter", false)),
                async (args, token) => new SubToolOutput(Format(await SearchAsync(ToolSchema.GetText(args, "begriff"), token).ConfigureAwait(false)))),
            new("alle_lesen", "Liest alle Notizen.", new System.Text.Json.Nodes.JsonObject { ["type"] = "object", ["properties"] = new System.Text.Json.Nodes.JsonObject() },
                async (_, token) => new SubToolOutput(Format(await SearchAsync("", token).ConfigureAwait(false)))),
            new("vergessen", "Löscht eine Notiz (Nummer aus suchen oder alle_lesen).", ToolSchema.Object(("nummer", "Nummer der Notiz", true)),
                async (args, token) => new SubToolOutput(await ForgetAsync(ToolSchema.GetNumber(args, "nummer") ?? 0, host, token).ConfigureAwait(false))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions, invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 8, MaxToolResultChars: 20_000, MaxAnswerTokens: 1000), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Das Gedächtnis hat kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    /// <summary>Alle Notizen, Nummer ab 1, älteste zuerst.</summary>
    public async Task<IReadOnlyList<string>> ReadAllAsync(CancellationToken ct) => System.IO.File.Exists(file)
        ? [.. (await System.IO.File.ReadAllLinesAsync(file, ct).ConfigureAwait(false)).Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l[2..].Trim())]
        : [];

    public async Task<string> RememberAsync(string note, CancellationToken ct)
    {
        var text = note.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (text.Length == 0)
        {
            return "Die Notiz ist leer.";
        }

        if (text.Length > MaxEntryChars)
        {
            return $"Die Notiz ist zu lang (höchstens {MaxEntryChars} Zeichen). Kürzer fassen.";
        }

        var all = await ReadAllAsync(ct).ConfigureAwait(false);
        if (all.Any(e => Strip(e).Equals(text, StringComparison.OrdinalIgnoreCase)))
        {
            return "Das steht schon im Gedächtnis.";
        }

        if (all.Count >= MaxEntries)
        {
            return $"Das Gedächtnis ist voll ({MaxEntries} Notizen). Zuerst Altes vergessen.";
        }

        await WriteAsync([.. all, $"[{now():yyyy-MM-dd}] {text}"], ct).ConfigureAwait(false);
        return $"Gemerkt (Nummer {all.Count + 1}): {text}";
    }

    public async Task<IReadOnlyList<(int Number, string Entry)>> SearchAsync(string query, CancellationToken ct)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. (await ReadAllAsync(ct).ConfigureAwait(false))
            .Select((entry, i) => (Number: i + 1, Entry: entry))
            .Where(e => words.All(w => e.Entry.Contains(w, StringComparison.OrdinalIgnoreCase)))];
    }

    public async Task<string> ForgetAsync(int number, IToolHost host, CancellationToken ct)
    {
        var all = (await ReadAllAsync(ct).ConfigureAwait(false)).ToList();
        if (number < 1 || number > all.Count)
        {
            return $"Eine Notiz Nummer {number} gibt es nicht (es gibt {all.Count}).";
        }

        var entry = all[number - 1];
        if (!await host.ConfirmAsync("Aus dem Gedächtnis löschen?", $"Die KI möchte diese Notiz vergessen:\n\n{entry}", "Vergessen", ConfirmRisk.Low).ConfigureAwait(false))
        {
            return "Der Benutzer will das nicht vergessen. Nichts gelöscht.";
        }

        all.RemoveAt(number - 1);
        await WriteAsync(all, ct).ConfigureAwait(false);
        return $"Vergessen: {entry}";
    }

    private static string Format(IReadOnlyList<(int Number, string Entry)> entries) => entries.Count == 0
        ? "Keine passenden Notizen."
        : string.Join("\n", entries.Select(e => $"{e.Number}. {e.Entry}"));

    /// <summary>Ohne Datum am Anfang, für den Vergleich.</summary>
    private static string Strip(string entry) => entry.StartsWith('[') && entry.IndexOf("] ", StringComparison.Ordinal) is var end and > 0 ? entry[(end + 2)..] : entry;

    private async Task WriteAsync(IReadOnlyList<string> entries, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var text = new StringBuilder("# Gedächtnis der KI\n\nNotizen aus dem Tool Gedächtnis. Eine Zeile pro Notiz, beginnend mit \"- \". Von Hand ändern geht.\n\n");
        foreach (var entry in entries)
        {
            text.Append("- ").Append(entry).Append('\n');
        }

        await System.IO.File.WriteAllTextAsync(file, text.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);
    }
}
