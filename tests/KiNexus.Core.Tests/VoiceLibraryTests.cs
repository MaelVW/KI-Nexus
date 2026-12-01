using KiNexus.Core.Chats;
using KiNexus.Core.Kis;
using KiNexus.Core.Tools;
using KiNexus.Core.Voice;

namespace KiNexus.Core.Tests;

/// <summary>Bauplan Musik und Stimmen: eigene Stimmen, Stimmen-Verweise, Tool Sprechen.</summary>
public sealed class VoiceLibraryTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private VoiceLibrary Library() => new(_temp.Combine("stimmen"));

    private string Sample(string name = "aufnahme.wav")
    {
        var file = _temp.Combine(name);
        File.WriteAllBytes(file, [1, 2, 3]);
        return file;
    }

    [Fact]
    public void Create_NeedsConsentNameAndAudio()
    {
        var library = Library();

        Assert.Throws<InvalidOperationException>(() => library.Create("Mael", Sample(), consent: false));
        Assert.Throws<InvalidOperationException>(() => library.Create(" ", Sample(), consent: true));
        Assert.Throws<InvalidOperationException>(() => library.Create("Mael", Sample("bild.png"), consent: true));
        Assert.Throws<FileNotFoundException>(() => library.Create("Mael", _temp.Combine("fehlt.wav"), consent: true));
        Assert.Empty(library.List());
    }

    [Fact]
    public void Create_CopiesReference_AndListsVoices()
    {
        var library = Library();

        var first = library.Create("Mäel Stimme", Sample("probe.mp3"), consent: true);
        var second = library.Create("Mäel Stimme", Sample(), consent: true);

        Assert.Equal("maeel-stimme", first.Id);
        Assert.Equal("maeel-stimme-2", second.Id);
        Assert.Equal("referenz.mp3", first.ReferenceFile);
        Assert.True(File.Exists(library.ReferencePath(first)));
        Assert.True(first.Consent);
        Assert.Equal(2, library.List().Count);

        first.Exaggeration = 0.8;
        library.Save(first);
        Assert.Equal(0.8, library.Load(first.Id)!.Exaggeration);

        library.Delete(first.Id);
        Assert.Equal([second.Id], library.List().Select(v => v.Id));
    }

    [Fact]
    public void List_SkipsOutputsAndBrokenFiles()
    {
        var library = Library();
        library.Create("Gut", Sample(), consent: true);
        Directory.CreateDirectory(Path.Combine(library.Directory, "kaputt"));
        File.WriteAllText(Path.Combine(library.Directory, "kaputt", VoiceLibrary.FileName), "{ nicht json");
        var output = library.NewOutputFile("Gut");

        Assert.Equal(["Gut"], library.List().Select(v => v.Name));
        Assert.StartsWith(library.OutputDirectory, output, StringComparison.Ordinal);
        Assert.EndsWith("_gut.wav", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Ramona!", "ramona")]
    [InlineData("  Über Öl  ", "ueber-oel")]
    [InlineData("###", "stimme")]
    public void Slug(string name, string expected) => Assert.Equal(expected, VoiceLibrary.Slug(name));

    [Fact]
    public void VoiceRefs_TellEnginesApart()
    {
        Assert.True(VoiceRefs.IsClone("stimme:mael"));
        Assert.Equal("mael", VoiceRefs.CloneId("stimme:mael"));
        Assert.Equal("stimme:x", VoiceRefs.ForClone("x"));
        Assert.True(VoiceRefs.IsChatterbox("chatterbox"));
        Assert.True(VoiceRefs.IsChatterbox("stimme:mael"));
        Assert.False(VoiceRefs.IsChatterbox("de_DE-ramona-low"));
        Assert.False(VoiceRefs.IsChatterbox(null));
    }

    [Fact]
    public void AttachmentStore_StoresAudio()
    {
        var store = new AttachmentStore(_temp.Combine("attachments"));

        var stored = store.StoreAudio(3, Sample("ton.wav"));

        Assert.True(AttachmentStore.IsAudio(stored));
        Assert.False(AttachmentStore.IsVideo(stored));
        Assert.True(File.Exists(stored));
    }

    [Fact]
    public void VideoTool_LastImage_SkipsAudio()
    {
        var image = Sample("bild.png");
        var audio = Sample("ton.wav");
        var invocation = new ToolInvocation(1, new KiProfile(), "x", []) { ChatMedia = [image, audio] };

        Assert.Equal(image, VideoToolShared.StartImage("letztes_bild", invocation));
    }

    // ------------------------------------------------------------------ Tool Sprechen

    private sealed class FakeSpeech : ISpeechFiles
    {
        public List<(string Voice, string Text)> Spoken { get; } = [];

        public IReadOnlyList<SpeechVoice> Voices() =>
            [new("stimme:mael", "Mael (eigene Stimme)"), new("chatterbox", "Chatterbox (eingebaut)"), new("de_DE-ramona-low", "Ramona (weiblich, jung)")];

        public string? Problem(string voice) => null;

        public bool NeedsGpu(string voice) => VoiceRefs.IsChatterbox(voice);

        public Task<string> SpeakAsync(string voice, string text, string output, CancellationToken ct)
        {
            Spoken.Add((voice, text));
            File.WriteAllBytes(output, [1]);
            return Task.FromResult(output);
        }
    }

    [Fact]
    public void SpeakTool_ChooseVoice_ByRefNameKiOrDefault()
    {
        var tool = new SpeakTool(new FakeSpeech(), new AttachmentStore(_temp.Combine("a")), null!, () => "de_DE-ramona-low");
        var ki = new KiProfile();
        var withVoice = new KiProfile { Voice = new KiVoiceOptions { Voice = "stimme:mael" } };

        Assert.Equal("chatterbox", tool.ChooseVoice("chatterbox", ki));
        Assert.Equal("de_DE-ramona-low", tool.ChooseVoice("Ramona (weiblich, jung)", ki));
        Assert.Equal("stimme:mael", tool.ChooseVoice("", withVoice));
        Assert.Equal("de_DE-ramona-low", tool.ChooseVoice("gibtsnicht", ki));
        Assert.Contains("stimme:mael: Mael (eigene Stimme)", tool.Instructions(ki), StringComparison.Ordinal);
        Assert.Contains("Stimme der KI (Ramona", tool.Instructions(ki), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpeakTool_Piper_PutsAudioIntoTheChat()
    {
        var speech = new FakeSpeech();
        var tool = new SpeakTool(speech, new AttachmentStore(_temp.Combine("a")), null!, () => "de_DE-ramona-low");
        var host = new ScriptedHost();
        host.Answers.Enqueue([Inference.ChatChunk.FromToolCalls([new Inference.ToolCall("1", "sprechen", """{"text":"Hallo Mael","stimme":""}""")])]);

        var result = await tool.RunAsync(new ToolInvocation(9, new KiProfile(), "Sag hallo", []), host, TestContext.Current.CancellationToken);

        Assert.False(result.Failed);
        Assert.True(result.EndsTurn);
        Assert.True(AttachmentStore.IsAudio(Assert.Single(result.Images!)));
        Assert.Equal(("de_DE-ramona-low", "Hallo Mael"), Assert.Single(speech.Spoken));
    }

    public void Dispose() => _temp.Dispose();
}
