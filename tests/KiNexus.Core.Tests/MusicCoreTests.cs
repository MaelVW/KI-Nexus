using System.Text.Json;
using KiNexus.Core.Tools;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tests;

/// <summary>Musik: Auftrag, Bibliothek, Liedtext-Schreiber, Tool Musik.</summary>
public sealed class MusicCoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    [Theory]
    [InlineData("", 60, 120, "C major", "4", "Stil ist leer")]
    [InlineData("pop", 5, 120, "C major", "4", "Länge")]
    [InlineData("pop", 60, 300, "C major", "4", "Tempo")]
    [InlineData("pop", 60, 120, "H dur", "4", "Tonart")]
    [InlineData("pop", 60, 120, "C major", "5", "Takt")]
    public void Request_Problem(string tags, double seconds, int bpm, string key, string time, string expected) =>
        Assert.Contains(expected, new MusicRequest(tags, "", seconds, bpm, key, time).Problem(), StringComparison.Ordinal);

    [Fact]
    public void Request_Valid_AndInstrumental()
    {
        var request = new MusicRequest("pop", "  ");

        Assert.Null(request.Problem());
        Assert.True(request.IsInstrumental);
        Assert.Equal(MusicRequest.InstrumentalLyrics, request.EffectiveLyrics);
        Assert.False(new MusicRequest("pop", "[verse]\nla").IsInstrumental);
        Assert.Equal(34, MusicRequest.KeyScales.Count);
    }

    [Fact]
    public void ModelSet_ReportsMissingFiles()
    {
        var missing = MusicModelSet.AceStep15Turbo.MissingFiles(_temp.Path);

        Assert.Equal(4, missing.Count);
        Assert.Contains(missing, f => f.EndsWith(Path.Combine("text_encoders", "qwen_1.7b_ace15.safetensors"), StringComparison.Ordinal));
    }

    [Fact]
    public void Library_AddsListsAndDeletes()
    {
        var library = new MusicLibrary(_temp.Combine("musik"));
        var raw = _temp.Combine("roh.mp3");
        File.WriteAllBytes(raw, [1, 2, 3]);

        var entry = library.Add(new MusicDone(raw, 12.3), new MusicRequest("pop, piano", "[verse]\nHallo", 45, 100, "A minor", Seed: 9),
            MusicModelSet.AceStep15Turbo, "Sommer Lied!");

        Assert.False(File.Exists(raw));
        Assert.EndsWith("_sommer-lied.mp3", entry.AudioPath, StringComparison.Ordinal);
        var listed = Assert.Single(library.List());
        Assert.Equal("Sommer Lied!", listed.Title);
        Assert.Equal(9, listed.Seed);
        Assert.Equal(entry.AudioPath, listed.AudioPath);
        Assert.False(listed.IsInstrumental);

        File.WriteAllBytes(Path.Combine(library.Directory, "ohne-json.mp3"), [1]);
        Assert.Equal(2, library.List().Count);

        library.Delete(listed);
        Assert.Equal(["ohne-json"], library.List().Select(e => e.Title));
    }

    [Fact]
    public void LyricsWriter_ParsesAnswer()
    {
        const string answer = """
            <think>hm</think>
            TITLE: Roadtrip
            STYLE: german pop, guitar, female vocals
            BPM: 124
            KEY: g Major
            LYRICS:
            [verse]
            Wir fahren los
            [chorus]
            Sommer, Sonne
            """;

        var (title, tags, bpm, key, lyrics) = MusicLyricsWriter.Parse(answer);

        Assert.Equal("Roadtrip", title);
        Assert.Equal("german pop, guitar, female vocals", tags);
        Assert.Equal(124, bpm);
        Assert.Equal("G major", key);
        Assert.StartsWith("[verse]", lyrics, StringComparison.Ordinal);
        Assert.Contains("Sommer, Sonne", lyrics, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a minor", "A minor")]
    [InlineData("F# Major", "F# major")]
    [InlineData("Bb minor", "Bb minor")]
    [InlineData("H-Dur", "")]
    [InlineData("", "")]
    public void LyricsWriter_NormalizeKey(string key, string expected) => Assert.Equal(expected, MusicLyricsWriter.NormalizeKey(key));

    [Fact]
    public void MusicTool_RequestFrom_ClampsAndFallsBack()
    {
        using var document = JsonDocument.Parse("""{"stil":"rock","text":"","sekunden":999,"bpm":20,"tonart":"e minor","sprache":"EN"}""");

        var request = MusicTool.RequestFrom(document.RootElement, 5);

        Assert.Equal(MusicRequest.MaxSeconds, request.Seconds);
        Assert.Equal(MusicRequest.MinBpm, request.Bpm);
        Assert.Equal("E minor", request.KeyScale);
        Assert.Equal("en", request.Language);
        Assert.Equal(5, request.Seed);
        Assert.True(request.IsInstrumental);
        Assert.Null(request.Problem());
    }

    [Fact]
    public void MusicTool_Instructions_IncludeLastSong()
    {
        var last = new ToolRun
        {
            Data = new Dictionary<string, string> { [MusicTool.Keys.Title] = "Roadtrip", [MusicTool.Keys.Seed] = "42", [MusicTool.Keys.Audio] = "x.mp3" },
        };

        Assert.Contains("Titel: Roadtrip", MusicTool.Instructions(last), StringComparison.Ordinal);
        Assert.Contains("Seed 42", MusicTool.Instructions(last), StringComparison.Ordinal);
        Assert.DoesNotContain("Letztes Lied", MusicTool.Instructions(null), StringComparison.Ordinal);
    }

    public void Dispose() => _temp.Dispose();
}
