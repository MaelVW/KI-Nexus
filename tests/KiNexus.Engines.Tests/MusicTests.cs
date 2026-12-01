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
