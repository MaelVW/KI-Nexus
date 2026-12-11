using System.Globalization;
using System.Text;
using KiNexus.Core.Chats;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>Ergebnis eines Code-Laufs.</summary>
/// <param name="Images">Bilder (Diagramme), die der Code erzeugt hat (volle Pfade im Lauf-Ordner).</param>
/// <param name="Files">Andere neue Dateien im Lauf-Ordner (z.B. eine CSV).</param>
public sealed record CodeRunResult(bool Ok, string Output, string Error, IReadOnlyList<string> Images, IReadOnlyList<string> Files, double Seconds)
{
    public bool TimedOut { get; init; }
}

/// <summary>Führt Python-Code in einem eigenen Prozess aus (Bauplan Module N2).</summary>
public interface ICodeRunner
{
    /// <summary>Warum es nicht geht (z.B. Umgebung fehlt). Null = geht.</summary>
    string? Problem();

    Task<CodeRunResult> RunAsync(string code, string folder, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// Code ausführen (Bauplan Module N2): Die KI schreibt Python für Rechnungen, Tabellen und Diagramme.
/// Jeder Lauf fragt vorher (ausser Mael schaltet das aus), läuft in einem eigenen Prozess mit Zeit- und Speichergrenze,
/// in einem Ordner pro Chat (data\code\&lt;chat&gt;). Diagramme kommen als Bilder in den Chat.
/// </summary>
public sealed class CodeTool(ICodeRunner runner, AttachmentStore attachments, string codeRoot, Func<IReadOnlyList<string>> readableFolders,
    Func<CodeToolOptions> options, Func<int> maxSteps) : ITool
{
    public const long MaxInputBytes = 50L * 1024 * 1024;

    public string Name => "code";

    public string DisplayName => "Code ausführen";

    public string ShortDescription => "Führt Python aus (numpy, pandas, matplotlib, scipy, sympy): genaue Rechnungen, Tabellen und CSV/Excel auswerten, Diagramme zeichnen.";

    public string? Unavailable(KiProfile ki) => runner.Problem();

    public static string Instructions(string folder, IReadOnlyList<string> readable, int timeoutSeconds) => $"""
        Du schreibst und startest Python-Code für eine andere KI. Python 3.12 mit numpy, pandas, matplotlib, openpyxl, scipy, sympy.
        Werkzeuge: ausfuehren(code), datei_holen(pfad), dateien().
        - Der Code läuft im Ordner {folder}. Dateien dort kannst du mit dem Namen öffnen.
        - Dateien des Benutzers holst du zuerst mit datei_holen in diesen Ordner. Erlaubt sind: {(readable.Count == 0 ? "(keine)" : string.Join("; ", readable))}.
        - Gib Ergebnisse mit print() aus. Diagramme mit matplotlib zeichnen (plt.plot …), NICHT plt.show(); sie kommen von selbst in den Chat.
          Achsen und Titel auf Deutsch beschriften.
        - Kein Internet, keine anderen Programme, höchstens {timeoutSeconds} Sekunden pro Lauf.
        - Gibt es einen Fehler, lies ihn, verbessere den Code und starte nochmals.
        - Der Benutzer sieht den Code und muss ihn vielleicht erlauben. Sagt er nein, versuch es nicht nochmals.
        Antwort am Ende (ohne Werkzeug): kurz auf Deutsch das Ergebnis mit den wichtigen Zahlen. Den Code nur zeigen, wenn danach gefragt wurde.
        """;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        if (runner.Problem() is { } problem)
        {
            return ToolResult.Error(problem);
        }

        var folder = Path.Combine(codeRoot, invocation.ChatId.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var images = new List<string>();
        var settings = options();

        var tools = new List<SubTool>
        {
            new("ausfuehren", "Führt Python-Code aus und gibt Ausgabe, Fehler und erzeugte Dateien zurück.",
                ToolSchema.Object(("code", "Vollständiger Python-Code", true)),
                async (args, token) => new SubToolOutput(await ExecuteAsync(ToolSchema.GetText(args, "code"), folder, invocation.ChatId, settings, host, images, token)
                    .ConfigureAwait(false))),
            new("datei_holen", "Kopiert eine Datei des Benutzers in den Code-Ordner.",
                ToolSchema.Object(("pfad", "Voller Pfad oder Name im Arbeitsordner", true)),
                (args, _) => Task.FromResult(new SubToolOutput(Fetch(ToolSchema.GetText(args, "pfad"), folder)))),
            new("dateien", "Listet die Dateien im Code-Ordner.",
                new System.Text.Json.Nodes.JsonObject { ["type"] = "object", ["properties"] = new System.Text.Json.Nodes.JsonObject() },
                (_, _) => Task.FromResult(new SubToolOutput(List(folder)))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(folder, Readable(), settings.TimeoutSeconds), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: 12_000, MaxAnswerTokens: 4096), ct).ConfigureAwait(false);
        if (result.Text.Length == 0 && images.Count == 0)
        {
            return ToolResult.Error("Das Tool Code ausführen hat kein Ergebnis geliefert.");
        }

        return new ToolResult(result.Text.Length > 0 ? result.Text : "Diagramm erstellt.", images.Count > 0 ? images : null);
    }

    /// <summary>Ein Lauf: nachfragen (falls eingeschaltet), ausführen, Diagramme in den Chat übernehmen.</summary>
    public async Task<string> ExecuteAsync(string code, string folder, long chatId, CodeToolOptions settings, IToolHost host, List<string> images, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Kein Code angegeben.";
        }

        if (settings.AskBeforeRun)
        {
            var preview = code.Length > 1500 ? code[..1500] + "\n…" : code;
            if (!await host.ConfirmAsync("Code ausführen?", $"Die KI möchte diesen Python-Code ausführen (im Ordner {folder}, ohne Internet, höchstens {settings.TimeoutSeconds} s):\n\n{preview}",
                    "Ausführen", ConfirmRisk.Low).ConfigureAwait(false))
            {
                host.Report(new ToolStep("hinweis", "Ausführen abgelehnt"));
                return "Der Benutzer hat das Ausführen abgelehnt. Nichts ausgeführt.";
            }
        }

        host.Report(new ToolStep("hinweis", "Python läuft …", code));
        var run = await runner.RunAsync(code, folder, TimeSpan.FromSeconds(settings.TimeoutSeconds), ct).ConfigureAwait(false);
        foreach (var image in run.Images.Where(File.Exists))
        {
            images.Add(attachments.Store(chatId, image));
        }

        return Describe(run, settings.TimeoutSeconds);
    }

    public static string Describe(CodeRunResult run, int timeoutSeconds)
    {
        if (run.TimedOut)
        {
            return $"Abgebrochen: Der Code lief länger als {timeoutSeconds} Sekunden. Schneller rechnen oder weniger Daten nehmen.";
        }

        var text = new StringBuilder(run.Ok ? "Lief ohne Fehler" : "Fehler");
        text.Append(CultureInfo.InvariantCulture, $" ({run.Seconds:0.##} s).\n");
        if (run.Output.Length > 0)
        {
            text.Append("Ausgabe:\n").Append(run.Output).Append('\n');
        }

        if (run.Error.Length > 0)
        {
            text.Append("Fehlermeldung:\n").Append(run.Error).Append('\n');
        }

        if (run.Images.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"{run.Images.Count} Diagramm(e) erstellt, kommen in den Chat.\n");
        }

        if (run.Files.Count > 0)
        {
            text.Append("Neue Dateien: ").Append(string.Join(", ", run.Files.Select(Path.GetFileName))).Append('\n');
        }

        if (run.Ok && run.Output.Length == 0 && run.Images.Count == 0)
        {
            text.Append("Keine Ausgabe. Ergebnisse mit print() ausgeben.\n");
        }

        return text.ToString();
    }

    private IReadOnlyList<string> Readable() =>
        [.. readableFolders().Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(f.Trim()))];

    /// <summary>Kopiert eine Datei aus einem erlaubten Ordner in den Code-Ordner.</summary>
    public string Fetch(string path, string folder)
    {
        var readable = Readable();
        if (readable.Count == 0 || string.IsNullOrWhiteSpace(path))
        {
            return "Keine Datei oder keine freigegebenen Ordner.";
        }

        var trimmed = path.Trim().Trim('"');
        var full = Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(readable[0], trimmed));
        if (!readable.Any(r => FileTool.IsInside(full, r)))
        {
            return $"{full} liegt nicht in einem erlaubten Ordner ({string.Join("; ", readable)}).";
        }

        if (!File.Exists(full))
        {
            return $"Die Datei {full} gibt es nicht.";
        }

        if (new FileInfo(full).Length > MaxInputBytes)
        {
            return $"{Path.GetFileName(full)} ist grösser als 50 MB.";
        }

        var target = Path.Combine(folder, Path.GetFileName(full));
        File.Copy(full, target, overwrite: true);
        return $"Kopiert: {Path.GetFileName(full)} (im Code mit diesem Namen öffnen).";
    }

    public static string List(string folder)
    {
        var files = Directory.EnumerateFiles(folder).Select(f => new FileInfo(f)).OrderBy(f => f.Name).Take(100).ToList();
        return files.Count == 0
            ? "Der Code-Ordner ist leer."
            : string.Join('\n', files.Select(f => string.Create(CultureInfo.InvariantCulture, $"- {f.Name} ({f.Length:N0} Bytes)")));
    }
}

/// <summary>Einstellungen fürs Tool (aus Einstellungen → Tools).</summary>
public sealed record CodeToolOptions(int TimeoutSeconds, bool AskBeforeRun);
