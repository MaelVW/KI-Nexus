using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using KiNexus.Core.Tools;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace KiNexus.Core.Knowledge;

/// <summary>Text einer Seite (PDF) oder der ganzen Datei (Seite 0).</summary>
public sealed record TextPage(int Page, string Text);

/// <summary>Ein Stück Text für den Index. Page 0 = Datei ohne Seiten.</summary>
public sealed record TextChunk(int Order, int Page, string Text);

/// <summary>
/// Liest Text aus Dateien für das Tool „Wissen“ (Bauplan Module N1): Textdateien und Code, PDF mit Textebene, Word (docx), HTML.
/// Gescannte PDFs ohne Textebene liefern keinen Text (Texterkennung kommt mit N5).
/// </summary>
public static partial class KnowledgeText
{
    public const long MaxTextBytes = 5L * 1024 * 1024;
    public const long MaxDocumentBytes = 100L * 1024 * 1024;

    public static readonly IReadOnlySet<string> DocumentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdf", ".docx" };

    public static readonly IReadOnlySet<string> HtmlExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".html", ".htm" };

    /// <summary>Ordner, die nie eingelesen werden (Werkzeuge, Abhängigkeiten, Build).</summary>
    public static readonly IReadOnlySet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".vs", ".idea", "node_modules", "bin", "obj", ".venv", "venv", "__pycache__", ".cache",
    };

    public static bool IsSupported(string path)
    {
        var extension = Path.GetExtension(path);
        return DocumentExtensions.Contains(extension) || FileTool.TextExtensions.Contains(extension);
    }

    public static long MaxBytes(string path) => DocumentExtensions.Contains(Path.GetExtension(path)) ? MaxDocumentBytes : MaxTextBytes;

    /// <summary>Liest den Text. Wirft bei kaputten Dateien (der Index merkt sich dann den Fehler).</summary>
    public static async Task<IReadOnlyList<TextPage>> ReadAsync(string path, CancellationToken ct)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return await Task.Run(() => ReadPdf(path, ct), ct).ConfigureAwait(false);
        }

        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            return [new TextPage(0, await Task.Run(() => ReadDocx(path), ct).ConfigureAwait(false))];
        }

        var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return [new TextPage(0, HtmlExtensions.Contains(extension) ? HtmlToText(text) : text)];
    }

    private static List<TextPage> ReadPdf(string path, CancellationToken ct)
    {
        using var document = PdfDocument.Open(path);
        var pages = new List<TextPage>();
        foreach (var page in document.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            var text = ContentOrderTextExtractor.GetText(page);
            if (!string.IsNullOrWhiteSpace(text))
            {
                pages.Add(new TextPage(page.Number, text));
            }
        }

        return pages;
    }

    /// <summary>Word: Absätze aus word/document.xml (ohne Kopf- und Fusszeilen).</summary>
    public static string ReadDocx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("Keine Word-Datei (word/document.xml fehlt).");
        using var stream = entry.Open();
        return DocxToText(XDocument.Load(stream));
    }

    public static string DocxToText(XDocument document)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var text = new StringBuilder();
        foreach (var paragraph in document.Descendants(w + "p"))
        {
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == w + "t")
                {
                    text.Append(node.Value);
                }
                else if (node.Name == w + "tab")
                {
                    text.Append('\t');
                }
                else if (node.Name == w + "br" || node.Name == w + "cr")
                {
                    text.Append('\n');
                }
            }

            text.Append("\n\n");
        }

        return text.ToString();
    }

    public static string HtmlToText(string html)
    {
        var text = ScriptOrStyle().Replace(html, " ");
        text = BlockTag().Replace(text, "\n");
        text = AnyTag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = SpacesInLine().Replace(text, " ");
        return ManyNewlines().Replace(text, "\n\n").Trim();
    }

    /// <summary>
    /// Teilt Text in Stücke von etwa <paramref name="targetChars"/> Zeichen, an Absätzen und Sätzen,
    /// mit etwas Überlappung, damit ein Gedanke an der Grenze in beiden Stücken steht.
    /// </summary>
    public static IReadOnlyList<TextChunk> Chunk(IReadOnlyList<TextPage> pages, int targetChars = 1200, int overlapChars = 200)
    {
        var chunks = new List<TextChunk>();
        foreach (var page in pages)
        {
            var current = new StringBuilder();
            // So viel von „current“ ist nur Überlappung aus dem vorherigen Stück (allein kein eigenes Stück).
            var overlapLength = 0;
            foreach (var piece in Pieces(page.Text, targetChars))
            {
                if (current.Length > overlapLength && current.Length + piece.Length + 2 > targetChars)
                {
                    Add(chunks, page.Page, current.ToString());
                    var tail = Tail(current.ToString(), overlapChars);
                    current.Clear().Append(tail);
                    overlapLength = tail.Length;
                }

                if (current.Length > 0)
                {
                    current.Append("\n\n");
                }

                current.Append(piece);
            }

            if (current.Length > overlapLength)
            {
                Add(chunks, page.Page, current.ToString());
            }
        }

        return chunks;
    }

    private static void Add(List<TextChunk> chunks, int page, string text)
    {
        var trimmed = text.Trim();
        // Fast leer: weglassen.
        if (trimmed.Length >= 20)
        {
            chunks.Add(new TextChunk(chunks.Count, page, trimmed));
        }
    }

    /// <summary>Absätze; zu lange Absätze an Satzenden und notfalls hart geteilt.</summary>
    private static IEnumerable<string> Pieces(string text, int targetChars)
    {
        foreach (var paragraph in ParagraphBreak().Split(text.Replace("\r\n", "\n", StringComparison.Ordinal)))
        {
            var clean = SpacesInLine().Replace(paragraph, " ").Trim();
            if (clean.Length == 0)
            {
                continue;
            }

            if (clean.Length <= targetChars)
            {
                yield return clean;
                continue;
            }

            var sentence = new StringBuilder();
            foreach (var part in SentenceEnd().Split(clean))
            {
                if (sentence.Length > 0 && sentence.Length + part.Length + 1 > targetChars)
                {
                    yield return sentence.ToString();
                    sentence.Clear();
                }

                for (var start = 0; start < part.Length; start += targetChars)
                {
                    var slice = part.Substring(start, Math.Min(targetChars, part.Length - start));
                    if (slice.Length == targetChars)
                    {
                        if (sentence.Length > 0)
                        {
                            yield return sentence.ToString();
                            sentence.Clear();
                        }

                        yield return slice;
                    }
                    else
                    {
                        sentence.Append(sentence.Length > 0 ? " " : "").Append(slice);
                    }
                }
            }

            if (sentence.Length > 0)
            {
                yield return sentence.ToString();
            }
        }
    }

    /// <summary>Das Ende eines Stücks (ab einem Wortanfang) als Überlappung fürs nächste.</summary>
    private static string Tail(string text, int chars)
    {
        if (chars <= 0 || text.Length <= chars)
        {
            return chars <= 0 ? "" : text;
        }

        var start = text.Length - chars;
        var space = text.IndexOf(' ', start);
        return space < 0 ? text[start..] : text[(space + 1)..];
    }

    [GeneratedRegex(@"<(script|style|noscript)[^>]*>.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptOrStyle();

    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/h[1-6]|/tr|/section|/article)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex SpacesInLine();

    [GeneratedRegex(@"\n\s*\n\s*")]
    private static partial Regex ManyNewlines();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex ParagraphBreak();

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceEnd();
}
