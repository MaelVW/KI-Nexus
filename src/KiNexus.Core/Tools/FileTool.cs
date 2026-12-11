using System.Globalization;
using System.Text;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>
/// T2 Dateien: Textdateien lesen, auflisten, schreiben und anhängen.
/// Nur im Arbeitsordner (data\arbeitsordner) und in Ordnern, die Mael in den Einstellungen freigibt (Entscheid W1).
/// Schreiben fragt jedes Mal nach. Eine bestehende Datei wird vorher als .bak gesichert.
/// </summary>
public sealed class FileTool(string workspace, Func<IReadOnlyList<string>> allowedFolders, Func<int> maxSteps) : ITool
{
    public const long MaxFileBytes = 1024 * 1024;
    public const int MaxListEntries = 200;

    /// <summary>Beim Schreiben steckt die ganze Datei in der Antwort der KI. Mit 4096 war bei etwa 12 KB Schluss.</summary>
    public const int MaxAnswerTokens = 16_384;

    /// <summary>Erst einmal Textdateien (Wunsch von Mael: Text, später HTML, C# und Ähnliches; die sind schon dabei).</summary>
    public static readonly IReadOnlySet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".csv", ".tsv", ".log", ".ini", ".cfg", ".toml", ".yaml", ".yml", ".xml",
        ".html", ".htm", ".css", ".js", ".ts", ".cs", ".csproj", ".xaml", ".py", ".ps1", ".bat", ".sql", ".java", ".cpp", ".h", ".rs", ".go",
    };

    public string Name => "dateien";

    public string DisplayName => "Dateien";

    public string ShortDescription => "Liest, listet und schreibt Textdateien (txt, md, html, cs, py …) im Arbeitsordner und in freigegebenen Ordnern.";

    public string? Unavailable(KiProfile ki) => null;

    /// <summary>Alle Ordner, in denen das Tool arbeiten darf (voller Pfad, Arbeitsordner zuerst).</summary>
    public IReadOnlyList<string> Roots =>
        [Path.GetFullPath(workspace), .. allowedFolders().Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(f.Trim()))];

    public string Instructions() => $"""
        Du arbeitest mit Dateien für eine andere KI.
        Erlaubte Ordner (nur dort): {string.Join("; ", Roots)}
        Relative Pfade gelten im ersten Ordner (Arbeitsordner).
        Nur Textdateien: {string.Join(" ", TextExtensions.Order())}.
        Werkzeuge: liste(ordner), lesen(pfad), ersetzen(pfad, alt, neu), schreiben(pfad, inhalt), anhaengen(pfad, inhalt).
        - Bestehende Datei ändern: zuerst lesen, dann ersetzen (alt = genaue Stelle aus der Datei, kommt genau einmal vor).
          Für mehrere Stellen ersetzen mehrmals aufrufen. So bleibt der Rest der Datei sicher gleich.
        - schreiben nur für neue Dateien oder wenn sich fast alles ändert. Dann immer den vollständigen Inhalt, nie "…" oder "Rest wie vorher".
        - Prüf nach dem Ändern selbst, ob der Code stimmt (Syntax, Klammern, ob alles zusammenpasst). Bei Bedarf nochmals lesen.
        - Der Benutzer bestätigt jedes Schreiben. Sagt er nein, versuch es nicht nochmals.
        Antwort am Ende (ohne Werkzeug): kurz auf Deutsch, was du gelesen oder geschrieben hast (mit vollem Pfad),
        und beim Lesen den Inhalt oder das, wonach gefragt wurde.
        """;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        Directory.CreateDirectory(workspace);
        var tools = new List<SubTool>
        {
            new("liste", "Listet Dateien und Unterordner eines Ordners.",
                ToolSchema.Object(("ordner", "Ordner; leer = Arbeitsordner", false)),
                (args, _) => Task.FromResult(new SubToolOutput(List(ToolSchema.GetText(args, "ordner"))))),
            new("lesen", "Liest eine Textdatei.",
                ToolSchema.Object(("pfad", "Datei", true)),
                async (args, token) => new SubToolOutput(await ReadAsync(ToolSchema.GetText(args, "pfad"), token).ConfigureAwait(false))),
            new("schreiben", "Schreibt eine Textdatei (ersetzt den ganzen Inhalt, legt sie an, wenn sie fehlt).",
                ToolSchema.Object(("pfad", "Datei", true), ("inhalt", "Vollständiger neuer Inhalt", true)),
                async (args, token) => new SubToolOutput(await WriteAsync(ToolSchema.GetText(args, "pfad"), ToolSchema.GetText(args, "inhalt"), append: false, host, token)
                    .ConfigureAwait(false))),
            new("ersetzen", "Ersetzt eine Textstelle in einer Datei (alt muss genau einmal vorkommen).",
                ToolSchema.Object(("pfad", "Datei", true), ("alt", "Genauer Text aus der Datei", true), ("neu", "Neuer Text an seiner Stelle", true)),
                async (args, token) => new SubToolOutput(await ReplaceAsync(ToolSchema.GetText(args, "pfad"), ToolSchema.GetText(args, "alt"), ToolSchema.GetText(args, "neu"),
                    host, token).ConfigureAwait(false))),
            new("anhaengen", "Hängt Text ans Ende einer Textdatei an.",
                ToolSchema.Object(("pfad", "Datei", true), ("inhalt", "Text zum Anhängen", true)),
                async (args, token) => new SubToolOutput(await WriteAsync(ToolSchema.GetText(args, "pfad"), ToolSchema.GetText(args, "inhalt"), append: true, host, token)
                    .ConfigureAwait(false))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: 60_000, MaxAnswerTokens: MaxAnswerTokens), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Das Tool Dateien hat kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    /// <summary>
    /// Macht aus einem Pfad der KI einen vollen Pfad und prüft, ob er in einem erlaubten Ordner liegt.
    /// Wirft mit einer verständlichen Meldung, wenn nicht.
    /// </summary>
    public string Resolve(string path, bool mustBeTextFile)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Roots[0];
        }

        var trimmed = path.Trim().Trim('"');
        var full = Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(Roots[0], trimmed));
        var root = Roots.FirstOrDefault(r => IsInside(full, r));
        if (root is null)
        {
            throw new InvalidOperationException($"{full} liegt nicht in einem erlaubten Ordner. Erlaubt: {string.Join("; ", Roots)} "
                + "(weitere Ordner gibt Mael in den Einstellungen frei).");
        }

        if (mustBeTextFile && !TextExtensions.Contains(Path.GetExtension(full)))
        {
            throw new InvalidOperationException($"Nur Textdateien ({string.Join(" ", TextExtensions.Order())}). {Path.GetFileName(full)} geht nicht.");
        }

        return full;
    }

    internal static bool IsInside(string path, string root)
    {
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.Equals(root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    public string List(string folder)
    {
        var full = Resolve(folder, mustBeTextFile: false);
        if (!Directory.Exists(full))
        {
            return $"Den Ordner {full} gibt es nicht.";
        }

        var text = new StringBuilder($"Ordner {full}:\n");
        var entries = Directory.EnumerateDirectories(full).Select(d => $"[Ordner] {Path.GetFileName(d)}")
            .Concat(Directory.EnumerateFiles(full).Select(f => string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(f)} ({new FileInfo(f).Length:N0} Bytes)")))
            .Take(MaxListEntries + 1)
            .ToList();
        foreach (var entry in entries.Take(MaxListEntries))
        {
            text.Append("- ").Append(entry).Append('\n');
        }

        if (entries.Count > MaxListEntries)
        {
            text.Append($"… und weitere (nur die ersten {MaxListEntries}).\n");
        }

        return entries.Count == 0 ? $"Der Ordner {full} ist leer." : text.ToString();
    }

    public async Task<string> ReadAsync(string path, CancellationToken ct)
    {
        var full = Resolve(path, mustBeTextFile: true);
        if (!File.Exists(full))
        {
            return $"Die Datei {full} gibt es nicht.";
        }

        if (new FileInfo(full).Length > MaxFileBytes)
        {
            return $"{full} ist grösser als 1 MB. So grosse Dateien liest das Tool nicht.";
        }

        return $"Inhalt von {full}:\n{await File.ReadAllTextAsync(full, ct).ConfigureAwait(false)}";
    }

    public async Task<string> WriteAsync(string path, string content, bool append, IToolHost host, CancellationToken ct)
    {
        var full = Resolve(path, mustBeTextFile: true);
        var exists = File.Exists(full);
        var old = exists ? await ReadTextAsync(full, ct).ConfigureAwait(false) : null;
        if (old is null && exists)
        {
            return $"{full} ist grösser als 1 MB. So grosse Dateien ändert das Tool nicht.";
        }

        var updated = append ? (old ?? "") + content : content;
        return await CommitAsync(full, old, updated, append ? "anhängen an" : exists ? "ändern" : "neu anlegen", host, ct).ConfigureAwait(false);
    }

    public async Task<string> ReplaceAsync(string path, string oldText, string newText, IToolHost host, CancellationToken ct)
    {
        var full = Resolve(path, mustBeTextFile: true);
        if (!File.Exists(full))
        {
            return $"Die Datei {full} gibt es nicht. Neue Dateien mit schreiben anlegen.";
        }

        if (oldText.Length == 0)
        {
            return "alt ist leer. Gib die genaue Stelle aus der Datei an.";
        }

        var current = await ReadTextAsync(full, ct).ConfigureAwait(false);
        if (current is null)
        {
            return $"{full} ist grösser als 1 MB. So grosse Dateien ändert das Tool nicht.";
        }

        // Die KI schreibt oft \n, die Datei hat \r\n: dann im Stil der Datei suchen.
        if (!current.Contains(oldText, StringComparison.Ordinal) && current.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = oldText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
            newText = newText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        var count = Count(current, oldText);
        if (count != 1)
        {
            return count == 0
                ? $"Die Stelle kommt in {full} nicht vor. Lies die Datei nochmals und nimm den Text genau so (Leerzeichen, Einrückung)."
                : $"Die Stelle kommt in {full} {count}-mal vor. Nimm mehr Text rundherum dazu, damit sie eindeutig ist.";
        }

        var index = current.IndexOf(oldText, StringComparison.Ordinal);
        var updated = string.Concat(current.AsSpan(0, index), newText, current.AsSpan(index + oldText.Length));
        return await CommitAsync(full, current, updated, "ändern", host, ct).ConfigureAwait(false);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static async Task<string?> ReadTextAsync(string full, CancellationToken ct) =>
        new FileInfo(full).Length > MaxFileBytes ? null : await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);

    /// <summary>
    /// Fragt (mit Diff statt nur dem Anfang der Datei), sichert die alte Fassung als .bak, schreibt
    /// und meldet der Tool-Karte einen Schritt "änderung" mit dem Diff.
    /// </summary>
    private async Task<string> CommitAsync(string full, string? old, string updated, string action, IToolHost host, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(updated) > MaxFileBytes)
        {
            return "Der Inhalt ist grösser als 1 MB. So grosse Dateien schreibt das Tool nicht.";
        }

        var diff = LineDiff.Compute(old ?? "", updated);
        if (old is not null && !diff.Changed && old == updated)
        {
            return $"Nichts geändert: {full} hat schon genau diesen Inhalt.";
        }

        var name = Path.GetFileName(full);
        var insideWorkspace = IsInside(full, Roots[0]);
        var risk = insideWorkspace || old is null ? ConfirmRisk.Low : ConfirmRisk.High;
        var allowed = await host.ConfirmAsync("Datei schreiben?",
            $"Die KI möchte {full} {action} ({diff.Counts} Zeilen){(old is null ? "" : ", alte Fassung als .bak")}.\n\n{diff.Text}",
            "Schreiben", risk).ConfigureAwait(false);
        if (!allowed)
        {
            host.Report(new ToolStep("hinweis", $"Abgelehnt: {full}"));
            return "Der Benutzer hat das Schreiben abgelehnt. Nichts geschrieben.";
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (old is not null)
        {
            File.Copy(full, full + ".bak", overwrite: true);
        }

        await File.WriteAllTextAsync(full, updated, new UTF8Encoding(false), ct).ConfigureAwait(false);
        host.Report(new ToolStep("änderung", $"{name}  {diff.Counts}{(old is null ? "  (neu)" : "")}", diff.Text));
        return $"Geschrieben: {full} ({diff.Counts} Zeilen){(old is null ? "" : ", alte Fassung als .bak gesichert")}.";
    }
}
