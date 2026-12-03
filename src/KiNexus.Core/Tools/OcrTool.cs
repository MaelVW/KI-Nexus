using System.Text;
using System.Text.Json.Nodes;
using KiNexus.Core.Kis;
using KiNexus.Core.Ocr;

namespace KiNexus.Core.Tools;

/// <summary>
/// Texterkennung (Bauplan N5): liest Text aus dem angehängten oder letzten Bild im Chat, oder aus Bildern und gescannten PDFs
/// im Arbeitsordner und in freigegebenen Ordnern. Bei Belegen gibt die KI auf Wunsch Felder (Datum, Betrag, Firma) als Tabelle.
/// </summary>
public sealed class OcrTool(IOcrService ocr, Func<IReadOnlyList<string>> roots, Func<int> maxSteps) : ITool
{
    public const int MaxChars = 12_000;

    public string Name => "texterkennung";

    public string DisplayName => "Texterkennung";

    public string ShortDescription => "Liest Text aus Bildern, Fotos, Belegen und gescannten PDFs (lokal, Windows-Texterkennung). "
        + "Nutzen, wenn der Benutzer wissen will, was auf einem Bild oder Scan steht.";

    public string? Unavailable(KiProfile ki) => ocr.Problem();

    public string Instructions() => $"""
        Du liest Text aus Bildern und Scans für eine andere KI.
        Werkzeuge: bild_lesen(quelle), datei_lesen(pfad).
        - bild_lesen liest das angehängte Bild oder das letzte Bild im Chat.
        - datei_lesen liest ein Bild oder PDF aus diesen Ordnern: {string.Join("; ", roots())}
        Die Erkennung kann einzelne Zeichen falsch lesen; offensichtliche Fehler darfst du korrigieren, aber nichts dazuerfinden.
        Antwort am Ende (ohne Werkzeug): auf Deutsch. Ist es ein Beleg und will der Benutzer Felder, gib eine Markdown-Tabelle
        mit Datum, Firma, Betrag, Währung und MwSt (fehlt etwas: „–“). Sonst den erkannten Text, sauber in Absätzen.
        """;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        if (ocr.Problem() is { } problem)
        {
            return ToolResult.Error(problem);
        }

        var attached = invocation.UserImages.FirstOrDefault(File.Exists);
        var last = ImageEditTool.LastChatImage(invocation);
        var tools = new List<SubTool>
        {
            new("bild_lesen", "Liest Text aus dem angehängten oder letzten Bild im Chat.",
                ToolSchema.Object(("quelle", ToolSchema.Choice("Welches Bild", "angehaengtes_bild", "letztes_bild"), false)),
                async (args, token) =>
                {
                    var image = ToolSchema.GetText(args, "quelle") == "letztes_bild" ? last ?? attached : attached ?? last;
                    return new SubToolOutput(image is null
                        ? "Im Chat ist kein Bild. Frag den Benutzer, ob er eins anhängt."
                        : Limit(await ocr.RecognizeImageAsync(image, token).ConfigureAwait(false)));
                }),
            new("datei_lesen", "Liest Text aus einem Bild oder PDF in den erlaubten Ordnern.",
                ToolSchema.Object(("pfad", ToolSchema.Text("Pfad der Datei"), true)),
                async (args, token) => new SubToolOutput(await ReadFileAsync(ToolSchema.GetText(args, "pfad"), host, token).ConfigureAwait(false))),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: MaxChars, MaxAnswerTokens: 2048), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Das Tool Texterkennung hat kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    public async Task<string> ReadFileAsync(string file, IToolHost host, CancellationToken ct)
    {
        var allowed = roots();
        var path = string.IsNullOrWhiteSpace(file) ? "" : Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(allowed.FirstOrDefault() ?? "", file.Trim()));
        if (!File.Exists(path) || !allowed.Any(root => FileTool.IsInside(path, root)))
        {
            return $"Die Datei „{file}“ gibt es nicht in den erlaubten Ordnern.";
        }

        if (OcrFiles.IsImage(path))
        {
            var text = await ocr.RecognizeImageAsync(path, ct).ConfigureAwait(false);
            return text.Length == 0 ? "Kein Text erkannt." : Limit(text);
        }

        if (!OcrFiles.IsPdf(path))
        {
            return "Nur Bilder (png, jpg, bmp, gif, tif) und PDFs.";
        }

        var pages = await ocr.RecognizePdfAsync(path, new Progress<string>(text => host.Report(new ToolStep("hinweis", text))), ct).ConfigureAwait(false);
        var all = new StringBuilder();
        foreach (var page in pages)
        {
            all.Append($"[Seite {page.Page}]\n").Append(page.Text).Append("\n\n");
        }

        return all.Length == 0 ? "Kein Text erkannt." : Limit(all.ToString());
    }

    private static string Limit(string text) => text.Length <= MaxChars ? text : text[..MaxChars] + "\n[… gekürzt]";
}
