using System.Text.Json;
using System.Diagnostics;
using KiNexus.Core.Knowledge;
using KiNexus.Core.Paths;
using KiNexus.Core.Processes;
using KiNexus.Core.Tests;
using KiNexus.Engines.Knowledge;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiNexus.Engines.Tests;

/// <summary>Bauplan Module N1: Antworten von llama-server (Embeddings, Rerank) und fehlende Modelle.</summary>
public sealed class KnowledgeEngineTests
{
    [Fact]
    public void ParseEmbeddings_UsesIndexOrder()
    {
        using var json = JsonDocument.Parse("""{"data":[{"index":1,"embedding":[0.5,1]},{"index":0,"embedding":[2,3]}]}""");

        var vectors = LlamaEmbeddingService.ParseEmbeddings(json.RootElement, 2);

        Assert.Equal([2f, 3f], vectors[0]);
        Assert.Equal([0.5f, 1f], vectors[1]);
        using var missing = JsonDocument.Parse("""{"data":[{"index":0,"embedding":[1]}]}""");
        Assert.Throws<InvalidDataException>(() => LlamaEmbeddingService.ParseEmbeddings(missing.RootElement, 2));
    }

    [Fact]
    public void ParseRerank_MapsScoresBackToDocuments()
    {
        using var json = JsonDocument.Parse("""{"results":[{"index":2,"relevance_score":0.9},{"index":0,"relevance_score":0.1}]}""");

        var scores = LlamaEmbeddingService.ParseRerank(json.RootElement, 3);

        Assert.Equal(0.1, scores[0]);
        Assert.Equal(double.MinValue, scores[1]);
        Assert.Equal(0.9, scores[2]);
    }

    [Fact]
    public void Options_FindModelsByName_AndProblemSaysWhatIsMissing()
    {
        using var temp = new TempDirectory();
        var exe = temp.Combine("llama-server.exe");
        File.WriteAllText(exe, "");
        var folder = temp.Combine("wissen");
        var options = new EmbeddingOptions(exe, folder, 1, 2, temp.Path);
        using var supervisor = new ProcessSupervisor(NullLogger<ProcessSupervisor>.Instance);
        using var service = new LlamaEmbeddingService(() => options, supervisor, NullLogger<LlamaEmbeddingService>.Instance);

        Assert.Contains("setup-wissen.ps1", service.Problem(), StringComparison.Ordinal);

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Qwen3-Embedding-0.6B-Q8_0.gguf"), "");
        File.WriteAllText(Path.Combine(folder, "qwen3-reranker-0.6b-q8_0.gguf"), "");

        Assert.Null(service.Problem());
        Assert.Equal("Qwen3-Embedding-0.6B-Q8_0", service.ModelName);
        Assert.EndsWith("qwen3-reranker-0.6b-q8_0.gguf", options.RerankModel, StringComparison.Ordinal);
    }

    /// <summary>
    /// Echter Lauf mit Qwen3-Embedding und -Reranker über llama.cpp. Nur mit KINEXUS_WISSEN_TEST=1 (braucht models\wissen).
    /// </summary>
    [Fact]
    public async Task RealRun_IndexesAndFindsGermanText()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KINEXUS_WISSEN_TEST") == "1", "Nur mit KINEXUS_WISSEN_TEST=1.");
        var ct = TestContext.Current.CancellationToken;
        var paths = AppPaths.Detect(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(AppPaths.RootEnvironmentVariable));
        using var temp = new TempDirectory();
        var docs = temp.Combine("docs");
        Directory.CreateDirectory(docs);
        File.WriteAllText(Path.Combine(docs, "mietvertrag.txt"), "Mietvertrag. Die Kündigungsfrist beträgt drei Monate auf Ende eines Quartals. Die Miete ist im Voraus zu bezahlen.");
        File.WriteAllText(Path.Combine(docs, "ferien.md"), "Ferienplanung: Im Juli fahren wir an den Gardasee, Unterkunft ist ein Campingplatz bei Riva.");
        File.WriteAllText(Path.Combine(docs, "rezept.txt"), "Zopf backen: 500 g Mehl, 60 g Butter, 3 dl Milch, Hefe, Salz. 1 Stunde gehen lassen.");
        var options = new EmbeddingOptions(Path.Combine(paths.Root, "engines", "llama.cpp", "llama-server.exe"), Path.Combine(paths.Root, "models", "wissen"),
            8194, 8195, temp.Path);
        using var supervisor = new ProcessSupervisor(NullLogger<ProcessSupervisor>.Instance);
        using var service = new LlamaEmbeddingService(() => options, supervisor, NullLogger<LlamaEmbeddingService>.Instance);
        var knowledge = new KnowledgeBase(new KnowledgeStore(temp.Combine("wissen.db")), service, () => [docs]);

        var watch = Stopwatch.StartNew();
        var update = await knowledge.UpdateAsync(null, ct);
        var indexTime = watch.Elapsed;
        watch.Restart();
        var hits = await knowledge.SearchAsync("Wie lange muss ich im Voraus kündigen?", 3, ct);
        var holiday = await knowledge.SearchAsync("Wohin gehen wir in die Ferien?", 1, ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"Einlesen {indexTime.TotalSeconds:0.0} s (mit Start), Suchen {watch.Elapsed.TotalSeconds:0.0} s");
        foreach (var hit in hits)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{hit.Score:0.000} {hit.Source}");
        }

        Assert.Equal(3, update.Added);
        Assert.Equal("mietvertrag.txt", hits[0].Source);
        Assert.True(hits[0].Score > 0.5);
        Assert.Equal("ferien.md", holiday[0].Source);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}

/// <summary>Bauplan Module N2: Antwort des Python-Runners und ein echter Lauf.</summary>
public sealed class CodeRunnerTests
{
    [Fact]
    public void Parse_ReadsLastJsonLine()
    {
        var result = KiNexus.Engines.Tools.PythonCodeRunner.Parse(
            """
            Warnung vorher
            {"ok": true, "stdout": "42\n", "error": "", "images": ["C:\\a.png"], "files": [], "seconds": 0.3}

            """, "", 0, 1);

        Assert.True(result.Ok);
        Assert.Equal("42\n", result.Output);
        Assert.Equal([@"C:\a.png"], result.Images);
        Assert.Equal(0.3, result.Seconds);
    }

    [Fact]
    public void Parse_WithoutJson_ExplainsCrashOrMemory()
    {
        Assert.Contains("Speicher", KiNexus.Engines.Tools.PythonCodeRunner.Parse("", "MemoryError", 1, 1).Error, StringComparison.Ordinal);
        Assert.Contains("abgestürzt", KiNexus.Engines.Tools.PythonCodeRunner.Parse("", "", 3, 1).Error, StringComparison.Ordinal);
    }

    /// <summary>Echter Lauf mit python\code\.venv. Nur mit KINEXUS_CODE_TEST=1.</summary>
    [Fact]
    public async Task RealRun_RunsCodeBlocksNetworkAndStopsAfterTimeout()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KINEXUS_CODE_TEST") == "1", "Nur mit KINEXUS_CODE_TEST=1.");
        var ct = TestContext.Current.CancellationToken;
        var paths = AppPaths.Detect(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(AppPaths.RootEnvironmentVariable));
        using var temp = new TempDirectory();
        using var supervisor = new ProcessSupervisor(NullLogger<ProcessSupervisor>.Instance);
        var runner = new KiNexus.Engines.Tools.PythonCodeRunner(Path.Combine(paths.Root, "python", "code"), supervisor,
            NullLogger<KiNexus.Engines.Tools.PythonCodeRunner>.Instance);

        var plot = await runner.RunAsync("import numpy as np, matplotlib.pyplot as plt\nx = np.arange(21)\nprint(round(10000 * 1.03 ** 20, 2))\nplt.plot(x, 10000 * 1.03 ** x)",
            temp.Path, TimeSpan.FromSeconds(60), ct);
        var network = await runner.RunAsync("import urllib.request\nurllib.request.urlopen('http://example.com')", temp.Path, TimeSpan.FromSeconds(60), ct);
        var watch = Stopwatch.StartNew();
        var loop = await runner.RunAsync("while True:\n    pass", temp.Path, TimeSpan.FromSeconds(5), ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"Diagramm {plot.Seconds:0.00} s, Schleife abgebrochen nach {watch.Elapsed.TotalSeconds:0.0} s");

        Assert.True(plot.Ok, plot.Error);
        Assert.Equal("18061.11", plot.Output.Trim());
        Assert.True(File.Exists(Assert.Single(plot.Images)));
        Assert.False(network.Ok);
        Assert.Contains("gesperrt", network.Error, StringComparison.Ordinal);
        Assert.True(loop.TimedOut);
        var memory = await runner.RunAsync("x = bytearray(3 * 1024 ** 3)\nprint(len(x))", temp.Path, TimeSpan.FromSeconds(60), ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"Speicher: ok={memory.Ok} {memory.Error[..Math.Min(120, memory.Error.Length)]}");
        Assert.False(memory.Ok);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
    }
}
