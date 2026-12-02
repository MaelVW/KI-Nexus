using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace KiNexus.Core.Knowledge;

/// <summary>Eine eingelesene Datei im Index.</summary>
public sealed record KnowledgeFile(long Id, string Path, long Size, long ModifiedTicks, string Model, int Chunks, string? Error);

/// <summary>Ein Stück aus dem Index, mit seiner Datei.</summary>
public sealed record KnowledgeChunk(long Id, long FileId, string Path, int Order, int Page, string Text);

/// <summary>
/// Der Index des Tools „Wissen“ in data/wissen.db (SQLite): Dateien, Stücke mit Vektor und eine Wortsuche (FTS5).
/// Vektoren sind normalisiert (Länge 1), damit das Skalarprodukt die Kosinus-Ähnlichkeit ist.
/// </summary>
public sealed class KnowledgeStore(string databasePath)
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;
        CREATE TABLE IF NOT EXISTS files (
            id       INTEGER PRIMARY KEY AUTOINCREMENT,
            path     TEXT NOT NULL UNIQUE COLLATE NOCASE,
            size     INTEGER NOT NULL,
            modified INTEGER NOT NULL,
            model    TEXT NOT NULL,
            chunks   INTEGER NOT NULL,
            error    TEXT
        );
        CREATE TABLE IF NOT EXISTS chunks (
            id      INTEGER PRIMARY KEY AUTOINCREMENT,
            file_id INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
            ord     INTEGER NOT NULL,
            page    INTEGER NOT NULL,
            text    TEXT NOT NULL,
            vector  BLOB NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_chunks_file ON chunks(file_id, ord);
        CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(text, content='chunks', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS chunks_ai AFTER INSERT ON chunks BEGIN
            INSERT INTO chunks_fts(rowid, text) VALUES (new.id, new.text);
        END;
        CREATE TRIGGER IF NOT EXISTS chunks_ad AFTER DELETE ON chunks BEGIN
            INSERT INTO chunks_fts(chunks_fts, rowid, text) VALUES ('delete', old.id, old.text);
        END;
        """;

    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        ForeignKeys = true,
        Pooling = true,
    }.ToString();

    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private List<(long Id, float[] Vector)>? _vectors;

    public string DatabasePath => databasePath;

    public async Task InitializeAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Schema;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KnowledgeFile>> ListFilesAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, path, size, modified, model, chunks, error FROM files ORDER BY path";
        var files = new List<KnowledgeFile>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            files.Add(new KnowledgeFile(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetString(4),
                reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return files;
    }

    /// <summary>Ersetzt eine Datei mit ihren Stücken (oder merkt sich nur den Fehler).</summary>
    public async Task SaveFileAsync(string path, long size, long modifiedTicks, string model, IReadOnlyList<TextChunk> chunks,
        IReadOnlyList<float[]> vectors, string? error, CancellationToken ct)
    {
        if (chunks.Count != vectors.Count)
        {
            throw new ArgumentException("Gleich viele Stücke und Vektoren nötig.", nameof(vectors));
        }

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await DeleteFileAsync(connection, transaction, path, ct).ConfigureAwait(false);

        long fileId;
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO files(path, size, modified, model, chunks, error) VALUES ($p, $s, $m, $model, $c, $e); SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("$p", path);
            insert.Parameters.AddWithValue("$s", size);
            insert.Parameters.AddWithValue("$m", modifiedTicks);
            insert.Parameters.AddWithValue("$model", model);
            insert.Parameters.AddWithValue("$c", chunks.Count);
            insert.Parameters.AddWithValue("$e", (object?)error ?? DBNull.Value);
            fileId = (long)(await insert.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }

        await using (var chunkInsert = connection.CreateCommand())
        {
            chunkInsert.Transaction = transaction;
            chunkInsert.CommandText = "INSERT INTO chunks(file_id, ord, page, text, vector) VALUES ($f, $o, $p, $t, $v)";
            var pFile = chunkInsert.Parameters.Add("$f", SqliteType.Integer);
            var pOrder = chunkInsert.Parameters.Add("$o", SqliteType.Integer);
            var pPage = chunkInsert.Parameters.Add("$p", SqliteType.Integer);
            var pText = chunkInsert.Parameters.Add("$t", SqliteType.Text);
            var pVector = chunkInsert.Parameters.Add("$v", SqliteType.Blob);
            for (var i = 0; i < chunks.Count; i++)
            {
                pFile.Value = fileId;
                pOrder.Value = chunks[i].Order;
                pPage.Value = chunks[i].Page;
                pText.Value = chunks[i].Text;
                pVector.Value = ToBytes(Normalize(vectors[i]));
                await chunkInsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        _vectors = null;
    }

    public async Task RemoveFileAsync(string path, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await DeleteFileAsync(connection, transaction, path, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        _vectors = null;
    }

    /// <summary>Löscht alles (z.B. nach einem Wechsel des Embedding-Modells).</summary>
    public async Task ClearAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM chunks; DELETE FROM files; INSERT INTO chunks_fts(chunks_fts) VALUES ('rebuild');";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        _vectors = null;
    }

    /// <summary>Die ähnlichsten Stücke zum Vektor (Kosinus), beste zuerst.</summary>
    public async Task<IReadOnlyList<(long Id, double Score)>> VectorSearchAsync(float[] query, int top, CancellationToken ct)
    {
        var vectors = await LoadVectorsAsync(ct).ConfigureAwait(false);
        var normalized = Normalize(query);
        return vectors
            .Select(v => (v.Id, Score: (double)Dot(normalized, v.Vector)))
            .OrderByDescending(v => v.Score)
            .Take(top)
            .ToList();
    }

    /// <summary>Wortsuche (FTS5, bm25), beste zuerst. Jedes Wort zählt einzeln (ODER).</summary>
    public async Task<IReadOnlyList<long>> WordSearchAsync(string query, int top, CancellationToken ct)
    {
        var match = FtsQuery(query);
        if (match.Length == 0)
        {
            return [];
        }

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT rowid FROM chunks_fts WHERE chunks_fts MATCH $q ORDER BY bm25(chunks_fts) LIMIT $n";
        command.Parameters.AddWithValue("$q", match);
        command.Parameters.AddWithValue("$n", top);
        var ids = new List<long>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    public async Task<IReadOnlyList<KnowledgeChunk>> GetChunksAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var names = ids.Select((id, i) =>
        {
            command.Parameters.AddWithValue("$i" + i.ToString(CultureInfo.InvariantCulture), id);
            return "$i" + i.ToString(CultureInfo.InvariantCulture);
        }).ToList();
        command.CommandText = $"SELECT c.id, c.file_id, f.path, c.ord, c.page, c.text FROM chunks c JOIN files f ON f.id = c.file_id WHERE c.id IN ({string.Join(',', names)})";
        var found = new Dictionary<long, KnowledgeChunk>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var chunk = new KnowledgeChunk(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetString(5));
            found[chunk.Id] = chunk;
        }

        return [.. ids.Where(found.ContainsKey).Select(id => found[id])];
    }

    /// <summary>Ein Stück mit seinen Nachbarn in derselben Datei (für mehr Zusammenhang).</summary>
    public async Task<IReadOnlyList<KnowledgeChunk>> GetNeighborsAsync(long chunkId, int around, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id, c.file_id, f.path, c.ord, c.page, c.text
            FROM chunks c JOIN files f ON f.id = c.file_id
            JOIN chunks x ON x.id = $id AND x.file_id = c.file_id
            WHERE c.ord BETWEEN x.ord - $n AND x.ord + $n
            ORDER BY c.ord
            """;
        command.Parameters.AddWithValue("$id", chunkId);
        command.Parameters.AddWithValue("$n", around);
        var chunks = new List<KnowledgeChunk>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            chunks.Add(new KnowledgeChunk(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetString(5)));
        }

        return chunks;
    }

    /// <summary>Macht aus einer Frage eine sichere FTS5-Abfrage: Wörter ab 2 Zeichen in Anführungszeichen, mit ODER verbunden.</summary>
    public static string FtsQuery(string query)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in query + " ")
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
                continue;
            }

            if (word.Length >= 2 && !words.Contains(word.ToString(), StringComparer.OrdinalIgnoreCase))
            {
                words.Add(word.ToString());
            }

            word.Clear();
        }

        return string.Join(" OR ", words.Take(32).Select(w => $"\"{w}\""));
    }

    public static float[] Normalize(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(v => (double)v * v));
        return length <= 0 ? vector : [.. vector.Select(v => (float)(v / length))];
    }

    private static float Dot(float[] a, float[] b)
    {
        var length = Math.Min(a.Length, b.Length);
        var sum = 0f;
        for (var i = 0; i < length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }

    private static byte[] ToBytes(float[] vector) => MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();

    private static float[] FromBytes(byte[] bytes) => MemoryMarshal.Cast<byte, float>(bytes).ToArray();

    private async Task<List<(long Id, float[] Vector)>> LoadVectorsAsync(CancellationToken ct)
    {
        if (_vectors is { } cached)
        {
            return cached;
        }

        await _cacheLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_vectors is { } again)
            {
                return again;
            }

            await using var connection = await OpenAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, vector FROM chunks";
            var vectors = new List<(long, float[])>();
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                vectors.Add((reader.GetInt64(0), FromBytes((byte[])reader.GetValue(1))));
            }

            _vectors = vectors;
            return vectors;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    private static async Task DeleteFileAsync(SqliteConnection connection, SqliteTransaction transaction, string path, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Stücke zuerst einzeln löschen, damit der Trigger die Wortsuche nachführt.
        command.CommandText = "DELETE FROM chunks WHERE file_id IN (SELECT id FROM files WHERE path = $p); DELETE FROM files WHERE path = $p;";
        command.Parameters.AddWithValue("$p", path);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }
}
