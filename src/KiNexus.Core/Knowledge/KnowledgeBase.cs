namespace KiNexus.Core.Knowledge;

/// <summary>Rechnet Vektoren für Text und bewertet Treffer neu (Embedding- und Reranker-Modell, lokal).</summary>
public interface IEmbeddingService
{
    /// <summary>Name des Embedding-Modells. Ändert er sich, wird alles neu eingelesen.</summary>
    string ModelName { get; }

    /// <summary>Warum es gerade nicht geht (z.B. Modell fehlt). Null = geht.</summary>
    string? Problem();

    /// <summary>Vektoren für Texte. <paramref name="isQuery"/> = Suchfrage (bekommt eine Anleitung), sonst Dokument-Stücke.</summary>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct);

    /// <summary>Bewertet, wie gut jedes Stück die Frage beantwortet (höher = besser). Null = kein Reranker da.</summary>
    Task<IReadOnlyList<double>?> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken ct);
}

/// <summary>Stand des Index für Einstellungen und Tool.</summary>
public sealed record KnowledgeStatus(int Files, int Chunks, int Failed, IReadOnlyList<string> Folders);

/// <summary>Ergebnis eines Einlesens.</summary>
public sealed record KnowledgeUpdate(int Added, int Updated, int Removed, int Unchanged, int Failed, int Chunks, IReadOnlyList<string> Errors)
{
    public bool Changed => Added + Updated + Removed > 0;

    public override string ToString() =>
        $"{Added} neu, {Updated} geändert, {Removed} entfernt, {Unchanged} unverändert{(Failed > 0 ? $", {Failed} nicht lesbar" : "")}";
}

/// <summary>Ein Treffer mit Quelle.</summary>
public sealed record KnowledgeHit(KnowledgeChunk Chunk, double Score)
{
    public string Source => Chunk.Page > 0 ? $"{Path.GetFileName(Chunk.Path)}, S. {Chunk.Page}" : Path.GetFileName(Chunk.Path);
}

/// <summary>
/// Wissen (Bauplan Module N1): liest freigegebene Ordner ein und findet passende Stellen.
/// Suche: Vektorsuche und Wortsuche, zusammengeführt (Reciprocal Rank Fusion), dann neu bewertet vom Reranker.
/// </summary>
public sealed class KnowledgeBase(KnowledgeStore store, IEmbeddingService embeddings, Func<IReadOnlyList<string>> folders, KiNexus.Core.Ocr.IOcrService? ocr = null)
{
    public const int MaxFiles = 5000;
    public const int EmbedBatch = 32;
    public const int Candidates = 30;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _initialized;

    public KnowledgeStore Store => store;

    /// <summary>Die freigegebenen Ordner (voller Pfad, nur vorhandene).</summary>
    public IReadOnlyList<string> Folders => Clean(folders());

    private static IReadOnlyList<string> Clean(IEnumerable<string> list) =>
        [.. list.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.GetFullPath(f.Trim())).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Warum die Modelle nicht gehen (ohne Blick auf die Ordner). Null = gehen.</summary>
    public string? ModelProblem() => embeddings.Problem();

    public string? Problem() =>
        Folders.Count == 0 ? "Keine Wissensordner freigegeben (Einstellungen → Tools → Wissen)." : embeddings.Problem();

    public async Task<KnowledgeStatus> GetStatusAsync(CancellationToken ct)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var files = await store.ListFilesAsync(ct).ConfigureAwait(false);
        return new KnowledgeStatus(files.Count(f => f.Error is null), files.Sum(f => f.Chunks), files.Count(f => f.Error is not null), Folders);
    }

    /// <summary>Alle unterstützten Dateien in den Ordnern (ohne Werkzeug- und Build-Ordner).</summary>
    public IReadOnlyList<FileInfo> ScanFiles(IReadOnlyList<string>? folderList = null)
    {
        var found = new List<FileInfo>();
        foreach (var folder in (folderList is null ? Folders : Clean(folderList)).Where(Directory.Exists))
        {
            var pending = new Stack<string>([folder]);
            while (pending.Count > 0 && found.Count < MaxFiles)
            {
                var current = pending.Pop();
                try
                {
                    foreach (var directory in Directory.EnumerateDirectories(current))
                    {
                        var name = Path.GetFileName(directory);
                        if (!KnowledgeText.SkippedFolders.Contains(name) && !name.StartsWith('.'))
                        {
                            pending.Push(directory);
                        }
                    }

                    found.AddRange(Directory.EnumerateFiles(current)
                        .Where(KnowledgeText.IsSupported)
                        .Select(f => new FileInfo(f))
                        .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden) && !f.Name.StartsWith("~$", StringComparison.Ordinal)));
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    // Ordner ohne Zugriff überspringen.
                }
            }
        }

        return [.. found.DistinctBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).Take(MaxFiles)];
    }

    /// <summary>Liest neue und geänderte Dateien ein und entfernt verschwundene. Unveränderte bleiben (schnell).</summary>
    /// <param name="folderList">Andere Ordner als in den Einstellungen (z.B. noch nicht gespeichert). Null = die gespeicherten.</param>
    public async Task<KnowledgeUpdate> UpdateAsync(IProgress<string>? progress, CancellationToken ct, IReadOnlyList<string>? folderList = null)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            var known = (await store.ListFilesAsync(ct).ConfigureAwait(false)).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            if (known.Values.Any(f => f.Model != embeddings.ModelName))
            {
                progress?.Report("Anderes Embedding-Modell: alles wird neu eingelesen …");
                await store.ClearAsync(ct).ConfigureAwait(false);
                known.Clear();
            }

            var files = ScanFiles(folderList);
            var current = files.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removed = 0;
            foreach (var gone in known.Keys.Where(p => !current.Contains(p)).ToList())
            {
                await store.RemoveFileAsync(gone, ct).ConfigureAwait(false);
                removed++;
            }

            int added = 0, updated = 0, unchanged = 0, failed = 0, chunks = 0;
            var errors = new List<string>();
            var todo = files.Where(f => !known.TryGetValue(f.FullName, out var k) || k.Size != f.Length || k.ModifiedTicks != f.LastWriteTimeUtc.Ticks).ToList();
            unchanged = files.Count - todo.Count;
            for (var i = 0; i < todo.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var file = todo[i];
                progress?.Report($"Lese {i + 1}/{todo.Count}: {file.Name}");
                var isNew = !known.ContainsKey(file.FullName);
                try
                {
                    var count = await IndexFileAsync(file, ct).ConfigureAwait(false);
                    chunks += count;
                    _ = isNew ? added++ : updated++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failed++;
                    errors.Add($"{file.Name}: {e.Message}");
                    await store.SaveFileAsync(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, embeddings.ModelName, [], [], e.Message, ct)
                        .ConfigureAwait(false);
                }
            }

            return new KnowledgeUpdate(added, updated, removed, unchanged, failed, chunks, errors);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<int> IndexFileAsync(FileInfo file, CancellationToken ct)
    {
        if (file.Length > KnowledgeText.MaxBytes(file.FullName))
        {
            throw new InvalidOperationException($"zu gross ({file.Length / 1024 / 1024} MB)");
        }

        var pages = await KnowledgeText.ReadAsync(file.FullName, ct).ConfigureAwait(false);
        var chunks = KnowledgeText.Chunk(pages);
        if (chunks.Count == 0 && file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            // Ein Scan ohne Textebene: Seiten als Bild mit der Texterkennung lesen (Bauplan N5).
            if (ocr is null || ocr.Problem() is not null)
            {
                throw new InvalidOperationException("kein Text im PDF (wohl ein Scan; die Texterkennung ist nicht verfügbar)");
            }

            chunks = KnowledgeText.Chunk(await ocr.RecognizePdfAsync(file.FullName, null, ct).ConfigureAwait(false));
            if (chunks.Count == 0)
            {
                throw new InvalidOperationException("kein Text im PDF, auch nicht mit Texterkennung");
            }
        }

        var vectors = new List<float[]>(chunks.Count);
        foreach (var batch in chunks.Chunk(EmbedBatch))
        {
            // Der Dateiname hilft bei der Suche („Mietvertrag“ steht oft nur im Namen).
            vectors.AddRange(await embeddings.EmbedAsync([.. batch.Select(c => $"{file.Name}\n{c.Text}")], isQuery: false, ct).ConfigureAwait(false));
        }

        await store.SaveFileAsync(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, embeddings.ModelName, chunks, vectors, null, ct).ConfigureAwait(false);
        return chunks.Count;
    }

    /// <summary>Findet die besten Stellen zur Frage.</summary>
    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(string query, int top, CancellationToken ct)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var queryVector = (await embeddings.EmbedAsync([query], isQuery: true, ct).ConfigureAwait(false))[0];
        var byVector = await store.VectorSearchAsync(queryVector, Candidates, ct).ConfigureAwait(false);
        var byWords = await store.WordSearchAsync(query, Candidates, ct).ConfigureAwait(false);
        var fused = Fuse([.. byVector.Select(v => v.Id)], byWords).Take(Candidates).ToList();
        var chunks = await store.GetChunksAsync([.. fused.Select(f => f.Id)], ct).ConfigureAwait(false);
        if (chunks.Count == 0)
        {
            return [];
        }

        var rerank = await embeddings.RerankAsync(query, [.. chunks.Select(c => c.Text)], ct).ConfigureAwait(false);
        var fusedScore = fused.ToDictionary(f => f.Id, f => f.Score);
        return [.. chunks
            .Select((c, i) => new KnowledgeHit(c, rerank is not null && i < rerank.Count ? rerank[i] : fusedScore[c.Id]))
            .OrderByDescending(h => h.Score)
            .Take(top)];
    }

    /// <summary>Reciprocal Rank Fusion: Platz in beiden Listen zählt, nicht die (unvergleichbaren) Werte.</summary>
    public static IReadOnlyList<(long Id, double Score)> Fuse(IReadOnlyList<long> first, IReadOnlyList<long> second, int k = 60)
    {
        var scores = new Dictionary<long, double>();
        foreach (var list in new[] { first, second })
        {
            for (var rank = 0; rank < list.Count; rank++)
            {
                scores[list[rank]] = scores.GetValueOrDefault(list[rank]) + 1.0 / (k + rank + 1);
            }
        }

        return [.. scores.OrderByDescending(s => s.Value).Select(s => (s.Key, s.Value))];
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (!_initialized)
        {
            await store.InitializeAsync(ct).ConfigureAwait(false);
            _initialized = true;
        }
    }
}
