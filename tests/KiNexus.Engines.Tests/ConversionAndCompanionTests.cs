using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KiNexus.Core.Models;
using KiNexus.Core.Tests;
using KiNexus.Engines.HuggingFace;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiNexus.Engines.Tests;

/// <summary>Bauplan K3 (safetensors umwandeln, Suchfilter) und K4 (Zusatzdateien automatisch).</summary>
public sealed class ConversionAndCompanionTests
{
    [Theory]
    [InlineData(HfSearchFilter.Gguf, "filter=gguf")]
    [InlineData(HfSearchFilter.ChatAnyFormat, "pipeline_tag=text-generation")]
    [InlineData(HfSearchFilter.Vision, "pipeline_tag=image-text-to-text")]
    [InlineData(HfSearchFilter.Image, "pipeline_tag=text-to-image")]
    public void SearchPath_UsesFilter(HfSearchFilter filter, string expected)
    {
        Assert.Contains(expected, HuggingFaceProtocol.SearchPath("qwen", 10, filter), StringComparison.Ordinal);
    }

    [Fact]
    public void SearchPath_ChatAnyFormat_HasNoGgufFilter()
    {
        Assert.DoesNotContain("filter=gguf", HuggingFaceProtocol.SearchPath("qwen", 10, HfSearchFilter.ChatAnyFormat), StringComparison.Ordinal);
    }

    [Fact]
    public void Group_WithoutGguf_OffersConversionFiles()
    {
        HfFile[] files =
        [
            new("config.json", 700, null),
            new("tokenizer.json", 9000, null),
            new("tokenizer_config.json", 400, null),
            new("model-00001-of-00002.safetensors", 4_000_000_000, "a"),
            new("model-00002-of-00002.safetensors", 3_000_000_000, "b"),
            new("model.safetensors.index.json", 30000, null),
            new("README.md", 5000, null),
            new("original/consolidated.safetensors", 7_000_000_000, "c"),
            new("chat_template.jinja", 3000, null),
        ];

        var repo = HuggingFaceProtocol.Group("Org/Model-7B", files);

        Assert.Empty(repo.Options);
        Assert.True(repo.CanConvert);
        Assert.Equal(7_000_000_000, repo.SafetensorsBytes);
        Assert.DoesNotContain(repo.ConversionFiles!, f => f.Path.StartsWith("original/", StringComparison.Ordinal));
        Assert.DoesNotContain(repo.ConversionFiles!, f => f.Path == "README.md");
        Assert.Contains(repo.ConversionFiles!, f => f.Path == "chat_template.jinja");
    }

    [Fact]
    public void Group_WithGguf_DoesNotConvert()
    {
        var repo = HuggingFaceProtocol.Group("Org/Model-GGUF", [new("Model-Q4_K_M.gguf", 100, "x"), new("config.json", 1, null), new("model.safetensors", 1, "y")]);

        Assert.False(repo.CanConvert);
    }

    [Fact]
    public void ParseConfig_ReadsArchitectureDtypeAndVision()
    {
        using var doc = JsonDocument.Parse("""{ "architectures": ["Gemma3ForConditionalGeneration"], "torch_dtype": "float32", "vision_config": { "hidden_size": 1 } }""");

        var config = HuggingFaceProtocol.ParseConfig(doc.RootElement);

        Assert.Equal("Gemma3ForConditionalGeneration", Assert.Single(config.Architectures));
        Assert.Equal(4, config.BytesPerWeight);
        Assert.True(config.HasVision);
    }

    [Fact]
    public void EstimateBytes_ScalesWithBitsPerWeight()
    {
        const long source = 8_000_000_000; // 4B Parameter in bf16

        var q4 = ConversionQuants.EstimateBytes(source, "Q4_K_M");
        var q8 = ConversionQuants.EstimateBytes(source, "Q8_0");

        Assert.InRange(q4, 2_300_000_000, 2_600_000_000);
        Assert.InRange(q8, 4_000_000_000, 4_400_000_000);
    }

    [Fact]
    public void Converter_ReadsRegisteredArchitectures()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("conversion"));
        File.WriteAllText(temp.Combine("convert_hf_to_gguf.py"), "@ModelBase.register(\"LlamaForCausalLM\", \"MistralForCausalLM\")\nclass X: pass\n");
        File.WriteAllText(temp.Combine("conversion", "qwen.py"), "@ModelBase.register(\"Qwen3ForCausalLM\")\nclass Q: pass\n");

        var names = GgufConverter.ReadSupported(temp.Path);

        Assert.Contains("MistralForCausalLM", names);
        Assert.Contains("Qwen3ForCausalLM", names);
        Assert.Equal(3, names.Count);
    }

    [Fact]
    public void Compatibility_UnconvertibleArchitecture_IsBlocked()
    {
        var hardware = new KiNexus.Core.Hardware.HardwareInfo([], new KiNexus.Core.Hardware.CpuInfo("cpu", 8, true, false), 32L * 1024 * 1024 * 1024, null);

        var fit = CompatibilityCheck.Check(new ModelCandidate(null, 2_000_000_000, IsGguf: false, SourceArchitecture: "BrandNewForCausalLM", ConvertSupported: false),
            hardware, null, 8192);

        Assert.Equal("nicht umwandelbar", fit.Label);
        Assert.Contains("BrandNewForCausalLM", fit.Explanation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("unsloth/FLUX.2-klein-4B-GGUF", "flux-2-klein-4b-Q8_0.gguf", false, "qwen_3_4b.safetensors", "flux2-vae.safetensors")]
    [InlineData("unsloth/FLUX.2-klein-9B-GGUF", "flux-2-klein-9b-Q4_K_M.gguf", false, "qwen_3_8b_fp8mixed.safetensors", "flux2-vae.safetensors")]
    [InlineData("unsloth/Z-Image-Turbo-GGUF", "z-image-turbo-Q8_0.gguf", false, "qwen_3_4b.safetensors", "ae.safetensors")]
    [InlineData("unsloth/LTX-2.3-GGUF", "distilled-1.1/ltx-2.3-22b-distilled-1.1-Q4_K_M.gguf", true, "gemma-3-12b-it-qat-UD-Q4_K_XL.gguf", "ltx-2.3-22b-distilled_video_vae.safetensors")]
    [InlineData("unsloth/LTX-2.3-GGUF", "dev/ltx-2.3-22b-dev-Q4_K_M.gguf", true, "gemma-3-12b-it-qat-UD-Q4_K_XL.gguf", "ltx-2.3-22b-dev_video_vae.safetensors")]
    public void Catalog_KnowsCompanions(string repo, string file, bool ltx, string encoder, string vae)
    {
        var companions = CompanionCatalog.For(repo, file, isImageModel: !ltx, isLtxVideo: ltx);

        Assert.Contains(companions, c => c.File.FileName == encoder);
        Assert.Contains(companions, c => c.File.FileName == vae);
        Assert.All(companions, c => Assert.Equal(64, c.File.Sha256!.Length));
    }

    [Fact]
    public void Catalog_ChatModel_HasNoCompanions()
    {
        Assert.Empty(CompanionCatalog.For("unsloth/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf", false, false));
    }

    [Fact]
    public void Catalog_Missing_SkipsExistingFiles()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("image", "vae"));
        File.WriteAllText(temp.Combine("image", "vae", "flux2-vae.safetensors"), "x");

        var missing = CompanionCatalog.Missing(CompanionCatalog.For("a/flux-2-klein-4b", "f.gguf", true, false), temp.Path);

        Assert.Equal("qwen_3_4b.safetensors", Assert.Single(missing).File.FileName);
    }

    [Fact]
    public async Task Downloader_LoadsCompanion_IntoTargetFolder()
    {
        using var temp = new TempDirectory();
        var model = GgufBytes(temp);
        var encoder = Encoding.UTF8.GetBytes("text-encoder-bytes");
        var server = new Dictionary<string, byte[]> { ["Model-Q8_0.gguf"] = model, ["qwen_3_4b.safetensors"] = encoder };
        var (downloader, library) = Create(temp, server);
        var companion = new HfCompanion("other/repo", new HfFile("split_files/text_encoders/qwen_3_4b.safetensors", encoder.Length, Sha(encoder)), "image/text_encoders");

        var job = downloader.Start(new DownloadPlan("x/Model-GGUF", "Q8_0", [new HfFile("Model-Q8_0.gguf", model.Length, Sha(model))], null, "mit",
            Companions: [companion]));
        await job.Worker;

        Assert.Equal(DownloadState.Completed, job.State);
        Assert.Equal(encoder, File.ReadAllBytes(Path.Combine(library.Directory, "image", "text_encoders", "qwen_3_4b.safetensors")));
        Assert.Single(library.Scan());
    }

    [Fact]
    public async Task Downloader_Converts_AndKeepsOnlyResult()
    {
        using var temp = new TempDirectory();
        var config = Encoding.UTF8.GetBytes("""{ "architectures": ["Qwen3ForCausalLM"] }""");
        var weights = Encoding.UTF8.GetBytes("safetensors-weights");
        var server = new Dictionary<string, byte[]> { ["config.json"] = config, ["model.safetensors"] = weights };
        var converter = new FakeConverter(GgufBytes(temp));
        var (downloader, library) = Create(temp, server, converter);

        var job = downloader.Start(new DownloadPlan("Org/Tiny-1B", "Q4_K_M (umwandeln)",
            [new HfFile("config.json", config.Length, null), new HfFile("model.safetensors", weights.Length, Sha(weights))], null, "apache-2.0",
            new HfConversion("Q4_K_M", false)));
        await job.Worker;

        Assert.Equal(DownloadState.Completed, job.State);
        Assert.Equal("tiny-1b-q4_k_m", job.Id, ignoreCase: true);
        var local = Assert.Single(library.Scan());
        Assert.EndsWith("Tiny-1B-Q4_K_M.gguf", local.ModelPath, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(local.FolderPath, "model.safetensors")));
        Assert.Equal(["Wandle in GGUF um (1/2) …"], converter.Steps);
    }

    [Fact]
    public async Task Downloader_ConversionWithoutPython_FailsWithHint()
    {
        using var temp = new TempDirectory();
        var weights = Encoding.UTF8.GetBytes("w");
        var (downloader, _) = Create(temp, new Dictionary<string, byte[]> { ["model.safetensors"] = weights }, new FakeConverter([]) { Missing = "Python fehlt." });

        var job = downloader.Start(new DownloadPlan("Org/Tiny", "Q8_0", [new HfFile("model.safetensors", weights.Length, null)], null, null, new HfConversion("Q8_0", false)));
        await job.Worker;

        Assert.Equal(DownloadState.Failed, job.State);
        Assert.Equal("Python fehlt.", job.Error);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static (ModelDownloader, ModelLibrary) Create(TempDirectory temp, Dictionary<string, byte[]> files, IModelConverter? converter = null)
    {
        var library = new ModelLibrary(temp.Combine("models"), NullLogger<ModelLibrary>.Instance);
        var client = new HuggingFaceClient(() => null, new FakeHttp((request, _) =>
        {
            var name = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.Split('/').Last());
            return files.TryGetValue(name, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        return (new ModelDownloader(client, library, NullLogger<ModelDownloader>.Instance, converter) { MaxAttempts = 1 }, library);
    }

    private static byte[] GgufBytes(TempDirectory temp)
    {
        var path = temp.Combine("vorlage.bin");
        GgufTestFile.Write(path);
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        return bytes;
    }

    /// <summary>Wandelt nicht wirklich um: legt eine kleine GGUF-Datei hin und löscht die safetensors wie das Original.</summary>
    private sealed class FakeConverter(byte[] gguf) : IModelConverter
    {
        public string? Missing { get; init; }

        public List<string> Steps { get; } = [];

        public string? Problem() => Missing;

        public bool? Supports(string hfArchitecture) => true;

        public Task<ConversionResult> ConvertAsync(string directory, string baseName, string quant, bool withProjector, Action<string> status, CancellationToken ct)
        {
            status("Wandle in GGUF um (1/2) …");
            Steps.Add("Wandle in GGUF um (1/2) …");
            var file = $"{baseName}-{quant}.gguf";
            File.WriteAllBytes(Path.Combine(directory, file), gguf);
            foreach (var source in Directory.EnumerateFiles(directory, "*.safetensors"))
            {
                File.Delete(source);
            }

            return Task.FromResult(new ConversionResult(file, null));
        }
    }
}
