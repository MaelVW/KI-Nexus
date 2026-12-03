using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Knowledge;
using KiNexus.Core.Tools;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace KiNexus.Core.Tests;

/// <summary>Embeddings nur für Tests: Wörter werden in 64 Fächer gehasht. Gleiche Wörter = ähnliche Vektoren.</summary>
internal sealed class FakeEmbeddings : IEmbeddingService
{
    public string ModelName { get; set; } = "fake-embed";
    public string? ProblemText { get; set; }
    public bool WithReranker { get; set; }
    public int EmbeddedTexts { get; private set; }

    public string? Problem() => ProblemText;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct)
    {
        EmbeddedTexts += isQuery ? 0 : texts.Count;
        IReadOnlyList<float[]> vectors = [.. texts.Select(Vector)];
        return Task.FromResult(vectors);
    }

    /// <summary>Reranker: zählt, wie viele Wörter der Frage im Stück vorkommen.</summary>
    public Task<IReadOnlyList<double>?> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken ct)
    {
        if (!WithReranker)
        {
            return Task.FromResult<IReadOnlyList<double>?>(null);
        }

        var words = Words(query).ToHashSet();
        IReadOnlyList<double> scores = [.. documents.Select(d => (double)Words(d).Count(words.Contains))];
        return Task.FromResult<IReadOnlyList<double>?>(scores);
    }

    private static float[] Vector(string text)
    {
        var vector = new float[64];
        foreach (var word in Words(text))
        {
            vector[(int)((uint)StringComparer.Ordinal.GetHashCode(word) % 64)] += 1;
        }

        vector[0] += 0.01f;
        return vector;
    }

    private static IEnumerable<string> Words(string text) =>
        text.ToLowerInvariant().Split([' ', '\n', '.', ',', '?', '!', ':'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2);
}

public sealed class KnowledgeTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeEmbeddings _embeddings = new();
    private readonly List<string> _folders = [];
    private readonly KnowledgeBase _knowledge;

    public KnowledgeTests()
    {
        _knowledge = new KnowledgeBase(new KnowledgeStore(_temp.Combine("wissen.db")), _embeddings, () => _folders);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private string Docs(params (string Name, string Text)[] files)
    {
        var folder = _temp.Combine("docs");
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        if (!_folders.Contains(folder))
        {
            _folders.Add(folder);
        }

        return folder;
    }

    [Fact]
    public void Chunk_SplitsLongTextWithOverlapAndKeepsPages()
    {
        var paragraph = string.Join(" ", Enumerable.Range(1, 40).Select(i => $"Satz Nummer {i} handelt von etwas Wichtigem."));
        var chunks = KnowledgeText.Chunk([new TextPage(3, paragraph + "\n\n" + paragraph), new TextPage(4, "Kurze Seite mit etwas Text darauf.")], 500, 100);

        Assert.True(chunks.Count >= 4);
        Assert.All(chunks.Where(c => c.Page == 3), c => Assert.True(c.Text.Length <= 650, c.Text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("Kurze Seite mit etwas Text darauf.", chunks[^1].Text);
        Assert.Equal(4, chunks[^1].Page);
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.Order));
        // Überlappung: Der Anfang des zweiten Stücks steht am Ende des ersten.
        Assert.Contains(chunks[1].Text[..20], chunks[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_SkipsEmptyAndTinyText()
    {
        Assert.Empty(KnowledgeText.Chunk([new TextPage(0, "  \n\n  "), new TextPage(1, "kurz")]));
        Assert.Single(KnowledgeText.Chunk([new TextPage(0, "Ein einzelner Absatz, lang genug für ein Stück.")]));
    }

    [Fact]
    public void Chunk_SplitsVeryLongWordsHard()
    {
        var chunks = KnowledgeText.Chunk([new TextPage(0, new string('x', 3000))], 1000, 0);
        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, c => Assert.Equal(1000, c.Text.Length));
    }

    [Fact]
    public void HtmlToText_RemovesScriptsAndTags()
    {
        var text = KnowledgeText.HtmlToText("<html><script>var x = 1;</script><h1>Titel</h1><p>Erster &amp; zweiter</p><p>Absatz</p></html>");
        Assert.DoesNotContain("var x", text, StringComparison.Ordinal);
        Assert.Contains("Titel", text, StringComparison.Ordinal);
        Assert.Contains("Erster & zweiter", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_ReadsDocxParagraphs()
    {
        var path = _temp.Combine("brief.docx");
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var document = new XDocument(new XElement(w + "document", new XElement(w + "body",
            new XElement(w + "p", new XElement(w + "r", new XElement(w + "t", "Sehr geehrte")), new XElement(w + "r", new XElement(w + "t", " Damen"))),
            new XElement(w + "p", new XElement(w + "r", new XElement(w + "t", "Die Frist endet am 31. März."))))));
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var stream = zip.CreateEntry("word/document.xml").Open();
            document.Save(stream);
        }

        var pages = await KnowledgeText.ReadAsync(path, Ct);

        Assert.Contains("Sehr geehrte Damen", pages[0].Text, StringComparison.Ordinal);
        Assert.Contains("Die Frist endet am 31. März.", pages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_ReadsPdfPagesWithNumbers()
    {
        var path = _temp.Combine("vertrag.pdf");
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText("Erste Seite Einleitung", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        builder.AddPage(PageSize.A4).AddText("Kuendigungsfrist drei Monate", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        await File.WriteAllBytesAsync(path, builder.Build(), Ct);

        var pages = await KnowledgeText.ReadAsync(path, Ct);

        Assert.Equal([1, 2], pages.Select(p => p.Page));
        Assert.Contains("Kuendigungsfrist", pages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_ReadsScannedPdfWithOcr()
    {
        var folder = Docs(("notiz.txt", "Nichts Wichtiges."));
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.A4);
        builder.AddPage(PageSize.A4);
        await File.WriteAllBytesAsync(Path.Combine(folder, "scan.pdf"), builder.Build(), Ct);
        var ocr = new FakeOcr([new TextPage(2, "Die Garantie für die Waschmaschine läuft bis 2028.")]);
        var knowledge = new KnowledgeBase(new KnowledgeStore(_temp.Combine("ocr.db")), _embeddings, () => [folder], ocr);

        var update = await knowledge.UpdateAsync(null, Ct);
        var hits = await knowledge.SearchAsync("Garantie Waschmaschine", 3, Ct);

        Assert.Equal(0, update.Failed);
        Assert.Equal("scan.pdf, S. 2", hits[0].Source);

        // Ohne Texterkennung bleibt der Scan ein Fehler mit klarem Grund.
        var without = await _knowledge.UpdateAsync(null, Ct);
        Assert.Contains(without.Errors, e => e.Contains("Scan", StringComparison.Ordinal));
    }

    internal sealed class FakeOcr(IReadOnlyList<TextPage> pages) : KiNexus.Core.Ocr.IOcrService
    {
        public string? Problem() => null;

        public Task<string> RecognizeImageAsync(string path, CancellationToken ct) => Task.FromResult(pages.Count > 0 ? pages[0].Text : "");

        public Task<IReadOnlyList<TextPage>> RecognizePdfAsync(string path, IProgress<string>? progress, CancellationToken ct) => Task.FromResult(pages);
    }

    [Fact]
    public void FtsQuery_QuotesWordsAndDropsOperators()
    {
        Assert.Equal("\"Miete\" OR \"Kündigung\" OR \"NOT\"", KnowledgeStore.FtsQuery("Miete* \"Kündigung\" NOT a miete"));
        Assert.Equal("", KnowledgeStore.FtsQuery("? - a"));
    }

    [Fact]
    public void Fuse_RanksItemsInBothListsFirst()
    {
        var fused = KnowledgeBase.Fuse([1, 2, 3], [3, 4]);
        Assert.Equal(3, fused[0].Id);
        Assert.Equal(4, fused.Count);
    }

    [Fact]
    public async Task Update_IndexesOnlyNewAndChangedFiles()
    {
        var folder = Docs(
            ("miete.txt", "Die Miete beträgt 1500 Franken pro Monat und ist am Monatsanfang fällig."),
            ("unter/notiz.md", "Notiz: Der Zahnarzttermin ist am Dienstag um zehn Uhr."),
            ("bild.png", "kein Text"),
            ("bin/build.txt", "Build-Ausgabe, soll nicht eingelesen werden."));

        var first = await _knowledge.UpdateAsync(null, Ct);
        Assert.Equal(2, first.Added);
        Assert.Equal(0, first.Failed);

        var second = await _knowledge.UpdateAsync(null, Ct);
        Assert.False(second.Changed);
        Assert.Equal(2, second.Unchanged);

        var before = _embeddings.EmbeddedTexts;
        await File.WriteAllTextAsync(Path.Combine(folder, "miete.txt"), "Die Miete beträgt neu 1600 Franken pro Monat, fällig am Monatsanfang.", Ct);
        File.SetLastWriteTimeUtc(Path.Combine(folder, "miete.txt"), DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(folder, "unter", "notiz.md"));
        var third = await _knowledge.UpdateAsync(null, Ct);

        Assert.Equal(1, third.Updated);
        Assert.Equal(1, third.Removed);
        Assert.Equal(1, _embeddings.EmbeddedTexts - before);
        var status = await _knowledge.GetStatusAsync(Ct);
        Assert.Equal(1, status.Files);
    }

    [Fact]
    public async Task Update_ReindexesEverythingWhenModelChanges()
    {
        Docs(("a.txt", "Ein Text über Katzen und ihre Gewohnheiten im Haus."));
        await _knowledge.UpdateAsync(null, Ct);

        _embeddings.ModelName = "anderes-modell";
        var update = await _knowledge.UpdateAsync(null, Ct);

        Assert.Equal(1, update.Added);
        Assert.All(await _knowledge.Store.ListFilesAsync(Ct), f => Assert.Equal("anderes-modell", f.Model));
    }

    [Fact]
    public async Task Update_RemembersUnreadableFiles()
    {
        var folder = Docs(("ok.txt", "Ein lesbarer Text mit genug Inhalt für ein Stück."));
        await File.WriteAllTextAsync(Path.Combine(folder, "kaputt.pdf"), "kein echtes pdf", Ct);

        var update = await _knowledge.UpdateAsync(null, Ct);

        Assert.Equal(1, update.Failed);
        Assert.Contains(update.Errors, e => e.StartsWith("kaputt.pdf", StringComparison.Ordinal));
        Assert.Equal(1, (await _knowledge.GetStatusAsync(Ct)).Failed);
        // Ein zweiter Lauf versucht es nicht nochmals, solange die Datei gleich bleibt.
        Assert.False((await _knowledge.UpdateAsync(null, Ct)).Changed);
    }

    [Fact]
    public async Task Search_FindsTheRightFileAndUsesReranker()
    {
        Docs(
            ("miete.txt", "Die Miete beträgt 1500 Franken pro Monat und ist am Monatsanfang fällig."),
            ("zahnarzt.txt", "Der Zahnarzttermin ist am Dienstag um zehn Uhr in Bern."),
            ("rezept.txt", "Für den Zopf braucht man Mehl, Butter, Milch und Hefe."));
        await _knowledge.UpdateAsync(null, Ct);

        var hits = await _knowledge.SearchAsync("Wann ist der Zahnarzttermin?", 2, Ct);
        Assert.Equal("zahnarzt.txt", Path.GetFileName(hits[0].Chunk.Path));

        _embeddings.WithReranker = true;
        hits = await _knowledge.SearchAsync("Wie hoch ist die Miete pro Monat?", 3, Ct);
        Assert.Equal("miete.txt", hits[0].Source);
        Assert.True(hits[0].Score > hits[^1].Score);
    }

    [Fact]
    public async Task Tool_IsUnavailableWithoutFoldersOrModel()
    {
        var tool = new KnowledgeTool(_knowledge, () => 4);
        Assert.Contains("Wissensordner", tool.Unavailable(new KiProfile()), StringComparison.Ordinal);

        Docs(("a.txt", "Ein Text mit genug Inhalt für ein Stück im Index."));
        Assert.Null(tool.Unavailable(new KiProfile()));

        _embeddings.ProblemText = "Modell fehlt";
        Assert.Equal("Modell fehlt", tool.Unavailable(new KiProfile()));
        var result = await tool.RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), new ScriptedHost(), Ct);
        Assert.True(result.Failed);
    }

    [Fact]
    public async Task Tool_SearchesInSubChatAndAnswersWithSources()
    {
        Docs(("zahnarzt.txt", "Der Zahnarzttermin ist am Dienstag um zehn Uhr in Bern."),
             ("rezept.txt", "Für den Zopf braucht man Mehl, Butter, Milch und Hefe."));
        var host = new ScriptedHost();
        host.Answers.Enqueue([ChatChunk.FromToolCalls([new ToolCall("c1", "suchen", """{"anfrage":"Zahnarzttermin"}""")])]);
        host.Answers.Enqueue([ChatChunk.FromText("Am Dienstag um zehn Uhr (zahnarzt.txt).")]);
        var tool = new KnowledgeTool(_knowledge, () => 4);

        var result = await tool.RunAsync(new ToolInvocation(1, new KiProfile { Id = "t" }, "Wann ist mein Zahnarzttermin?", []), host, Ct);

        Assert.False(result.Failed);
        Assert.Equal("Am Dienstag um zehn Uhr (zahnarzt.txt).", result.Text);
        var toolMessage = host.Requests[1].Messages.Last(m => m.Role == ChatRole.Tool);
        Assert.Contains("[Stelle ", toolMessage.Content, StringComparison.Ordinal);
        Assert.Contains("zahnarzt.txt", toolMessage.Content, StringComparison.Ordinal);
        Assert.Contains(host.Steps, s => s.Title.Contains("2 Dateien", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tool_AroundShowsNeighbours()
    {
        var text = new StringBuilder();
        for (var i = 1; i <= 30; i++)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"Absatz {i}: ").Append(string.Join(' ', Enumerable.Repeat($"wort{i}", 40))).Append("\n\n");
        }

        Docs(("lang.txt", text.ToString()));
        await _knowledge.UpdateAsync(null, Ct);
        var tool = new KnowledgeTool(_knowledge, () => 4);
        var middle = (await _knowledge.Store.ListFilesAsync(Ct))[0].Chunks / 2;
        var hits = await _knowledge.SearchAsync($"wort{middle}", 1, Ct);

        var around = await tool.AroundAsync((int)hits[0].Chunk.Id, Ct);

        Assert.Equal(3, around.Split("[Stelle ").Length - 1);
        Assert.Contains("lang.txt", around, StringComparison.Ordinal);
        Assert.Contains("gibt es nicht", await tool.AroundAsync(999_999, Ct), StringComparison.Ordinal);
    }
}
