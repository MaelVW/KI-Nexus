using System.Text;
using System.Text.Json.Nodes;
using KiNexus.Core.Kis;
using KiNexus.Core.Protocols;

namespace KiNexus.Core.Tools;

/// <summary>
/// Protokoll (Bauplan N4): macht aus einer Aufnahme (wav, mp3, m4a, mp4 …) im Arbeitsordner oder einem freigegebenen Ordner
/// ein Protokoll mit Sprechern, Entscheidungen und Aufgaben, oder liest gespeicherte Protokolle. Schreibt nur in data\protokolle.
/// </summary>
public sealed class ProtocolTool(ProtocolMaker maker, ProtocolStore store, Func<IReadOnlyList<string>> roots, Func<int> maxSteps) : ITool
{
    public const int MaxReadChars = 12_000;

    public static readonly IReadOnlySet<string> AudioExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".m4a", ".mp4", ".ogg", ".flac", ".webm", ".aac", ".mkv", ".mov" };

    public string Name => "protokoll";

    public string DisplayName => "Protokoll";

    public string ShortDescription => "Macht aus einer Aufnahme (Besprechung, Sprachnachricht, Video) ein Protokoll mit Sprechern, Entscheidungen und Aufgaben, "
        + "oder beantwortet Fragen zu gespeicherten Protokollen.";

    public string? Unavailable(KiProfile ki) => maker.Problem();

    public string Instructions() => $"""
        Du arbeitest mit Protokollen für eine andere KI.
        Werkzeuge: aufnahmen(), erstellen(datei, titel, sprecher), liste(), lesen(protokoll).
        - aufnahmen listet Audio- und Videodateien in diesen Ordnern: {string.Join("; ", roots())}
        - erstellen macht aus einer Aufnahme ein Protokoll (dauert etwa ein Zehntel der Aufnahmelänge). sprecher = Anzahl, wenn bekannt.
        - liste zeigt gespeicherte Protokolle, lesen gibt ein Protokoll mit Transkript zurück.
        Antwort am Ende (ohne Werkzeug): auf Deutsch, nur mit dem, was im Protokoll steht. Nenne den Ordner des Protokolls.
        """;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        if (maker.Problem() is { } problem)
        {
            return ToolResult.Error(problem);
        }

        var empty = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        var tools = new List<SubTool>
        {
            new("aufnahmen", "Listet Audio- und Videodateien in den erlaubten Ordnern.", empty,
                (_, _) => Task.FromResult(new SubToolOutput(ListRecordings()))),
            new("erstellen", "Macht aus einer Aufnahme ein Protokoll und speichert es.",
                ToolSchema.Object(("datei", ToolSchema.Text("Pfad der Aufnahme"), true), ("titel", ToolSchema.Text("Titel, z.B. Teamsitzung"), false),
                    ("sprecher", ToolSchema.Number("Anzahl Sprecher, falls bekannt"), false)),
                async (args, token) => new SubToolOutput(await CreateAsync(invocation.Ki, ToolSchema.GetText(args, "datei"), ToolSchema.GetText(args, "titel"),
                    ToolSchema.GetNumber(args, "sprecher"), host, token).ConfigureAwait(false))),
            new("liste", "Listet gespeicherte Protokolle.", empty, (_, _) => Task.FromResult(new SubToolOutput(ListProtocols()))),
            new("lesen", "Gibt ein gespeichertes Protokoll mit Transkript zurück.",
                ToolSchema.Object(("protokoll", "Ordnername oder Titel aus liste", true)),
                (args, _) => Task.FromResult(new SubToolOutput(Read(ToolSchema.GetText(args, "protokoll"))))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: MaxReadChars, MaxAnswerTokens: 2048), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Das Tool Protokoll hat kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    public async Task<string> CreateAsync(KiProfile ki, string file, string title, int? speakers, IToolHost host, CancellationToken ct)
    {
        if (Resolve(file) is not { } path)
        {
            return $"Die Aufnahme „{file}“ gibt es nicht in den erlaubten Ordnern. Mit aufnahmen() siehst du, welche es gibt.";
        }

        var progress = new Progress<string>(text => host.Report(new ToolStep("hinweis", text)));
        var entry = await maker.CreateAsync(path, title, ki, speakers is > 0 ? speakers.Value : -1, async (request, token) =>
        {
            var text = new StringBuilder();
            await foreach (var chunk in host.StreamAsync(request, token).ConfigureAwait(false))
            {
                text.Append(chunk.Text);
            }

            return text.ToString();
        }, progress, ct).ConfigureAwait(false);
        return $"Gespeichert in {entry.Folder}\n\n{ProtocolStore.ToMarkdown(entry)}";
    }

    /// <summary>Voller Pfad einer Aufnahme in den erlaubten Ordnern (relativ: im ersten Ordner), sonst null.</summary>
    public string? Resolve(string file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        var allowed = roots();
        var path = Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(allowed.FirstOrDefault() ?? "", file.Trim()));
        return File.Exists(path) && allowed.Any(root => FileTool.IsInside(path, root)) ? path : null;
    }

    public string ListRecordings()
    {
        var files = roots().Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Take(5000))
            .Where(f => AudioExtensions.Contains(Path.GetExtension(f)))
            .Take(100)
            .ToList();
        return files.Count == 0 ? "Keine Aufnahmen gefunden." : string.Join("\n", files);
    }

    public string ListProtocols()
    {
        var all = store.List();
        return all.Count == 0
            ? "Noch keine Protokolle."
            : string.Join("\n", all.Take(50).Select(e => $"{e.Name}: {e.Title} ({e.Created:dd.MM.yyyy}, {ProtocolTranscript.Time(e.Duration)}, {string.Join(", ", e.Speakers)})"));
    }

    public string Read(string nameOrTitle)
    {
        if (store.Find(nameOrTitle) is not { } entry)
        {
            return $"Kein Protokoll „{nameOrTitle}“. Mit liste() siehst du alle.";
        }

        var text = ProtocolStore.ToMarkdown(entry) + "\n# Transkript\n\n" + ProtocolTranscript.ToMarkdown(entry.Sections);
        return text.Length <= MaxReadChars ? text : text[..MaxReadChars] + "\n[… Transkript gekürzt, ganz in " + entry.TranscriptPath + "]";
    }
}
