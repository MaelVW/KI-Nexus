using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using KiNexus.Core.Knowledge;
using KiNexus.Core.Processes;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.Knowledge;

/// <summary>Wo die Modelle fürs Wissen liegen und wie llama-server heisst.</summary>
/// <param name="ModelFolder">models\wissen: eine GGUF mit "embed" im Namen, optional eine mit "rerank".</param>
public sealed record EmbeddingOptions(string ServerExe, string ModelFolder, int EmbeddingPort, int RerankPort, string LogFolder)
{
    public string? EmbeddingModel => Find("embed");

    public string? RerankModel => Find("rerank");

    private string? Find(string part) => Directory.Exists(ModelFolder)
        ? Directory.EnumerateFiles(ModelFolder, "*.gguf").Where(f => Path.GetFileName(f).Contains(part, StringComparison.OrdinalIgnoreCase)).Order().FirstOrDefault()
        : null;
}

/// <summary>
/// Embedding und Reranker über zwei eigene llama-server (Bauplan Module N1), je etwa 0.7 GB.
/// Starten beim ersten Gebrauch und beenden sich nach ein paar Minuten ohne Arbeit, damit der Chat seinen Speicher behält.
/// Gemessen (RTX 5070 Laptop): 64 Stücke à 1200 Zeichen in 1.5 s.
/// </summary>
public sealed class LlamaEmbeddingService : IEmbeddingService, IDisposable
{
    /// <summary>Anleitung für Suchfragen (Qwen3-Embedding). Dokumente bekommen keine.</summary>
    public const string QueryInstruction = "Instruct: Given a search query, retrieve relevant passages that answer the query\nQuery:";

    public static readonly TimeSpan IdleStop = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);

    private readonly Func<EmbeddingOptions> _options;
    private readonly ProcessSupervisor _supervisor;
    private readonly ILogger<LlamaEmbeddingService> _logger;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly Server _embedding = new("embedding");
    private readonly Server _rerank = new("rerank");
    private readonly Timer _idleTimer;

    public LlamaEmbeddingService(Func<EmbeddingOptions> options, ProcessSupervisor supervisor, ILogger<LlamaEmbeddingService> logger)
    {
        _options = options;
        _supervisor = supervisor;
        _logger = logger;
        _idleTimer = new Timer(_ => _ = StopIdleAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public string ModelName => Path.GetFileNameWithoutExtension(_options().EmbeddingModel) ?? "";

    public string? Problem()
    {
        var options = _options();
        if (!File.Exists(options.ServerExe))
        {
            return "llama.cpp fehlt (scripts\\setup-engines.ps1).";
        }

        return options.EmbeddingModel is null
            ? $"Das Embedding-Modell fehlt in {options.ModelFolder}. Einrichten: scripts\\setup-wissen.ps1 (ca. 1.3 GB)."
            : null;
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct)
    {
        if (texts.Count == 0)
        {
            return [];
        }

        var options = _options();
        var model = options.EmbeddingModel ?? throw new InvalidOperationException(Problem());
        var port = await EnsureRunningAsync(_embedding, model, options.EmbeddingPort, ["--embedding", "--pooling", "last"], ct).ConfigureAwait(false);
        var input = isQuery ? texts.Select(t => QueryInstruction + t).ToArray() : texts.ToArray();
        using var response = await _http.PostAsJsonAsync($"http://127.0.0.1:{port}/v1/embeddings", new { input }, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct)
            .ConfigureAwait(false);
        return ParseEmbeddings(json.RootElement, texts.Count);
    }

    public async Task<IReadOnlyList<double>?> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken ct)
    {
        var options = _options();
        if (options.RerankModel is not { } model || documents.Count == 0)
        {
            return null;
        }

        try
        {
            var port = await EnsureRunningAsync(_rerank, model, options.RerankPort, ["--reranking"], ct).ConfigureAwait(false);
            using var response = await _http.PostAsJsonAsync($"http://127.0.0.1:{port}/v1/rerank", new { query, documents }, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct)
                .ConfigureAwait(false);
            return ParseRerank(json.RootElement, documents.Count);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Ohne Reranker geht die Suche auch, nur etwas ungenauer.
            _logger.LogWarning(e, "Reranker ging nicht, Suche ohne Neubewertung.");
            return null;
        }
    }

    /// <summary>Antwort von /v1/embeddings (OpenAI-Format), in der Reihenfolge der Eingabe.</summary>
    public static IReadOnlyList<float[]> ParseEmbeddings(JsonElement root, int count)
    {
        var result = new float[count][];
        var position = 0;
        foreach (var item in root.GetProperty("data").EnumerateArray())
        {
            var index = item.TryGetProperty("index", out var i) ? i.GetInt32() : position;
            result[index] = [.. item.GetProperty("embedding").EnumerateArray().Select(v => v.GetSingle())];
            position++;
        }

        return result.Any(r => r is null) ? throw new InvalidDataException("llama-server hat nicht für jeden Text einen Vektor geliefert.") : result;
    }

    /// <summary>Antwort von /v1/rerank: Wert pro Dokument in der Reihenfolge der Eingabe.</summary>
    public static IReadOnlyList<double> ParseRerank(JsonElement root, int count)
    {
        var scores = new double[count];
        Array.Fill(scores, double.MinValue);
        foreach (var item in root.GetProperty("results").EnumerateArray())
        {
            var index = item.GetProperty("index").GetInt32();
            if (index >= 0 && index < count)
            {
                scores[index] = item.GetProperty("relevance_score").GetDouble();
            }
        }

        return scores;
    }

    public void Dispose()
    {
        _idleTimer.Dispose();
        _embedding.Process?.Kill(entireProcessTree: true);
        _rerank.Process?.Kill(entireProcessTree: true);
        _embedding.Process?.Dispose();
        _rerank.Process?.Dispose();
        _http.Dispose();
    }

    private async Task<int> EnsureRunningAsync(Server server, string model, int port, string[] extra, CancellationToken ct)
    {
        await server.Lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            server.LastUsed = DateTime.UtcNow;
            if (server.Process is { HasExited: false } && server.Model == model)
            {
                return port;
            }

            await StopAsync(server).ConfigureAwait(false);
            var options = _options();
            Directory.CreateDirectory(options.LogFolder);
            string[] arguments =
            [
                "-m", model,
                "--host", "127.0.0.1",
                "--port", port.ToString(CultureInfo.InvariantCulture),
                "-c", "8192", "-b", "8192", "-ub", "8192", "-np", "1",
                "--no-webui", "--offline",
                "--log-file", Path.Combine(options.LogFolder, $"wissen-{server.Name}.log"),
                .. extra,
            ];
            _logger.LogInformation("Starte llama-server für {Name}: {Args}", server.Name, string.Join(' ', arguments));
            server.Process = _supervisor.Start(options.ServerExe, arguments);
            server.Model = model;

            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < StartTimeout)
            {
                ct.ThrowIfCancellationRequested();
                if (server.Process.HasExited)
                {
                    throw new InvalidOperationException($"llama-server ({server.Name}) ist beim Start abgestürzt. Log: data\\logs\\wissen-{server.Name}.log");
                }

                if (await IsHealthyAsync(port, ct).ConfigureAwait(false))
                {
                    return port;
                }

                await Task.Delay(300, ct).ConfigureAwait(false);
            }

            throw new TimeoutException($"llama-server ({server.Name}) war nach {StartTimeout.TotalMinutes:0} Minuten nicht bereit.");
        }
        catch
        {
            await StopAsync(server).ConfigureAwait(false);
            throw;
        }
        finally
        {
            server.LastUsed = DateTime.UtcNow;
            server.Lock.Release();
        }
    }

    private async Task<bool> IsHealthyAsync(int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await _http.GetAsync($"http://127.0.0.1:{port}/health", timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new HttpRequestException($"llama-server: {(int)response.StatusCode} {body[..Math.Min(300, body.Length)]}");
        }
    }

    private async Task StopIdleAsync()
    {
        foreach (var server in new[] { _embedding, _rerank })
        {
            if (server.Process is { HasExited: false } && DateTime.UtcNow - server.LastUsed > IdleStop && await server.Lock.WaitAsync(0).ConfigureAwait(false))
            {
                try
                {
                    _logger.LogInformation("llama-server für {Name} ohne Arbeit, wird beendet.", server.Name);
                    await StopAsync(server).ConfigureAwait(false);
                }
                finally
                {
                    server.Lock.Release();
                }
            }
        }
    }

    private async Task StopAsync(Server server)
    {
        if (server.Process is { } process)
        {
            server.Process = null;
            server.Model = null;
            try
            {
                await _supervisor.StopAsync(process, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _logger.LogWarning(e, "llama-server für {Name} liess sich nicht beenden.", server.Name);
            }

            process.Dispose();
        }
    }

    private sealed class Server(string name)
    {
        public string Name { get; } = name;
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public Process? Process { get; set; }
        public string? Model { get; set; }
        public DateTime LastUsed { get; set; }
    }
}
