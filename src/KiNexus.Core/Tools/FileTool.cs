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
        Werkzeuge: liste(ordner), lesen(pfad), schreiben(pfad, inhalt), anhaengen(pfad, inhalt).
        - schreiben ersetzt die ganze Datei. Schreib immer den vollständigen Inhalt, nie "…" oder "Rest wie vorher".
        - Vor dem Ändern einer bestehenden Datei zuerst lesen.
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
            new("anhaengen", "Hängt Text ans Ende einer Textdatei an.",
                ToolSchema.Object(("pfad", "Datei", true), ("inhalt", "Text zum Anhängen", true)),
                async (args, token) => new SubToolOutput(await WriteAsync(ToolSchema.GetText(args, "pfad"), ToolSchema.GetText(args, "inhalt"), append: true, host, token)
                    .ConfigureAwait(false))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: 60_000, MaxAnswerTokens: 4096), ct).ConfigureAwait(false);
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
        if (Encoding.UTF8.GetByteCount(content) > MaxFileBytes)
        {
            return "Der Inhalt ist grösser als 1 MB. So grosse Dateien schreibt das Tool nicht.";
        }

        var exists = File.Exists(full);
        var preview = content.Length > 600 ? content[..600] + "\n…" : content;
        var action = append ? "anhängen an" : exists ? "überschreiben (Sicherung als .bak)" : "neu anlegen";
        var allowed = await host.ConfirmAsync("Datei schreiben?",
            $"Die KI möchte {full} {action}.\n\n{preview}", append ? "Anhängen" : "Schreiben").ConfigureAwait(false);
        if (!allowed)
        {
            host.Report(new ToolStep("hinweis", $"Abgelehnt: {full}"));
            return "Der Benutzer hat das Schreiben abgelehnt. Nichts geschrieben.";
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (append)
        {
            await File.AppendAllTextAsync(full, content, ct).ConfigureAwait(false);
            return $"Angehängt an {full} ({content.Length} Zeichen).";
        }

        if (exists)
        {
            File.Copy(full, full + ".bak", overwrite: true);
        }

        await File.WriteAllTextAsync(full, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
        return $"Geschrieben: {full} ({content.Length} Zeichen){(exists ? ", alte Fassung als .bak gesichert" : "")}.";
    }
}
