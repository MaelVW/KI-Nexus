using KiNexus.Core.Video;
using KiNexus.Engines.Video;

namespace KiNexus.Engines.Tests;

/// <summary>Musik (Bauplan Musik und Stimmen, M-1): Workflow für ACE-Step 1.5 und Pfade für ComfyUI.</summary>
public class MusicTests
{
    [Fact]
    public void BuildMusic_FillsTemplate()
    {
        var request = new MusicRequest("pop, piano", "[verse]\nHallo", 45, 110, "G major", "3", "de", 77);

        var workflow = ComfyWorkflowBuilder.BuildMusic(request, MusicModelSet.AceStep15Turbo, "musik/test");

        var prompt = workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Prompt")]!["inputs"]!;
        Assert.Equal("pop, piano", prompt["tags"]!.GetValue<string>());
        Assert.Equal("[verse]\nHallo", prompt["lyrics"]!.GetValue<string>());
        Assert.Equal(45.0, prompt["duration"]!.GetValue<double>());
        Assert.Equal(110, prompt["bpm"]!.GetValue<int>());
        Assert.Equal("G major", prompt["keyscale"]!.GetValue<string>());
        Assert.Equal("3", prompt["timesignature"]!.GetValue<string>());
        Assert.Equal("de", prompt["language"]!.GetValue<string>());
        Assert.Equal(77, prompt["seed"]!.GetValue<long>());
        Assert.Equal(45.0, workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Latent")]!["inputs"]!["seconds"]!.GetValue<double>());
        Assert.Equal(77, workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Denoise")]!["inputs"]!["seed"]!.GetValue<long>());
        Assert.Equal("qwen_1.7b_ace15.safetensors", workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_TextEncoder")]!["inputs"]!["clip_name2"]!.GetValue<string>());
        Assert.Equal("musik/test", workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Save")]!["inputs"]!["filename_prefix"]!.GetValue<string>());
    }

    [Fact]
    public void BuildMusic_WithoutLyrics_IsInstrumental()
    {
        var workflow = ComfyWorkflowBuilder.BuildMusic(new MusicRequest("lofi"), MusicModelSet.AceStep15Turbo, "x");

        Assert.Equal(MusicRequest.InstrumentalLyrics, workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Prompt")]!["inputs"]!["lyrics"]!.GetValue<string>());
    }

    [Fact]
    public void BuildMusic_RejectsInvalidRequest() =>
        Assert.Throws<ArgumentException>(() => ComfyWorkflowBuilder.BuildMusic(new MusicRequest(""), MusicModelSet.AceStep15Turbo, "x"));

    [Fact]
    public void MusicPhases_HaveTexts()
    {
        Assert.Equal(VideoPhase.DecodingAudio, ComfyProtocol.PhaseFor("KN_DecodeAudio"));
        Assert.Contains("planen", ComfyProtocol.DescribeMusic(VideoPhase.ReadingPrompt), StringComparison.Ordinal);
    }

    [Fact]
    public void PathsYaml_AddsMusicFolder()
    {
        var yaml = ComfyCommand.PathsYaml(@"C:\Projekt\models\video", musicModelsDirectory: @"C:\Projekt\models\music").ReplaceLineEndings("\n");

        Assert.Contains("kinexus_musik:\n  base_path: \"C:/Projekt/models/music\"", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("kinexus_musik", ComfyCommand.PathsYaml(@"C:\Projekt\models\video"), StringComparison.Ordinal);
    }
}

/// <summary>Hugging Face: Stimmen und Musik für den Mixer, LoRA im Musik-Workflow.</summary>
public class HfExtrasTests
{
    private static KiNexus.Engines.HuggingFace.HfFile File(string path, long size = 1000, string? sha = null) => new(path, size, sha);

    [Fact]
    public void PiperVoices_NeedOnnxAndJson_GermanFirst()
    {
        var options = KiNexus.Engines.HuggingFace.HfExtras.PiperVoices(
        [
            File("en/en_US-amy-low.onnx"), File("en/en_US-amy-low.onnx.json"),
            File("de/de_DE-eva-medium.onnx"), File("de/de_DE-eva-medium.onnx.json"),
            File("fr/fr_FR-ohne-json.onnx"),
        ]);

        Assert.Equal(["de_DE-eva-medium", "en_US-amy-low"], options.Select(o => o.Label));
        Assert.Equal(["voice/piper/de_DE-eva-medium.onnx", "voice/piper/de_DE-eva-medium.onnx.json"], options[0].Files.Select(f => f.Target));
    }

    [Fact]
    public void Music_SplitsModelsAndLoras_SkipsEncoders()
    {
        const long gb = 1024L * 1024 * 1024;
        var options = KiNexus.Engines.HuggingFace.HfExtras.Music("Someone/ACE-Step-Rock-LoRA",
        [
            File("acestep_v1.5_rock.safetensors", 5 * gb),
            File("adapter_model.safetensors", 80_000_000),
            File("split_files/text_encoders/qwen_0.6b_ace15.safetensors", gb),
            File("vae/ace_1.5_vae.safetensors", 300_000_000),
            File("model.gguf", 3 * gb),
        ]);

        Assert.Equal(2, options.Count);
        Assert.Equal(KiNexus.Engines.HuggingFace.HfExtraKind.MusicModel, options[0].Kind);
        Assert.Equal("music/diffusion_models/acestep_v1.5_rock.safetensors", options[0].Files[0].Target);
        Assert.Equal(KiNexus.Engines.HuggingFace.HfExtraKind.MusicLora, options[1].Kind);
        Assert.Equal("music/loras/ace-step-rock-lora_adapter_model.safetensors", options[1].Files[0].Target);
    }

    [Fact]
    public void SearchPaths_ForVoiceAndMusic()
    {
        Assert.Contains("library=piper", KiNexus.Engines.HuggingFace.HuggingFaceProtocol.SearchPath("de", 10, KiNexus.Engines.HuggingFace.HfSearchFilter.Voice), StringComparison.Ordinal);
        Assert.Contains("pipeline_tag=text-to-audio", KiNexus.Engines.HuggingFace.HuggingFaceProtocol.SearchPath("ace", 10, KiNexus.Engines.HuggingFace.HfSearchFilter.Music), StringComparison.Ordinal);
    }

    [Fact]
    public void BuildMusic_WithLora_AddsLoaderBeforeShift()
    {
        var models = MusicModelSet.AceStep15Turbo with { Lora = "stil.safetensors", LoraStrength = 0.7 };

        var workflow = ComfyWorkflowBuilder.BuildMusic(new MusicRequest("rock"), models, "x");

        var lora = workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Lora")]!["inputs"]!;
        Assert.Equal("stil.safetensors", lora["lora_name"]!.GetValue<string>());
        Assert.Equal(0.7, lora["strength_model"]!.GetValue<double>());
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Model"), lora["model"]![0]!.GetValue<string>());
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Lora"), workflow[ComfyWorkflowBuilder.NodeId(workflow, "KN_Shift")]!["inputs"]!["model"]![0]!.GetValue<string>());
        Assert.Throws<InvalidOperationException>(() => ComfyWorkflowBuilder.NodeId(ComfyWorkflowBuilder.BuildMusic(new MusicRequest("rock"), MusicModelSet.AceStep15Turbo, "x"), "KN_Lora"));
    }
}
