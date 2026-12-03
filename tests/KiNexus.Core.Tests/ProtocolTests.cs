using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Protocols;

namespace KiNexus.Core.Tests;

public sealed class ProtocolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "kinexus-protokoll-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static TranscriptWord W(double start, string text) => new(start, start + 0.4, text);

    [Fact]
    public void Merge_GivesEachWordTheSpeakerTalkingAtItsMiddle()
    {
        var words = new[] { W(0, "Hallo"), W(0.5, "zusammen."), W(2, "Hoi"), W(2.5, "Anna."), W(4, "Los"), W(4.5, "geht's.") };
        var turns = new[] { new SpeakerTurn(0, 1.5, 3), new SpeakerTurn(1.8, 3.2, 1), new SpeakerTurn(3.5, 5.5, 3) };

        var sections = ProtocolTranscript.Merge(words, turns);

        Assert.Equal(["Sprecher 1", "Sprecher 2", "Sprecher 1"], sections.Select(s => s.Speaker));
        Assert.Equal("Hallo zusammen.", sections[0].Text);
        Assert.Equal("Hoi Anna.", sections[1].Text);
        Assert.Equal(2, sections[1].Start);
    }

    [Fact]
    public void Merge_WithoutTurns_IsOneSpeaker_AndSplitsAfterLongPause()
    {
        var sections = ProtocolTranscript.Merge([W(0, "Eins"), W(1, "zwei"), W(60, "drei")], []);

        Assert.Equal(2, sections.Count);
        Assert.All(sections, s => Assert.Equal("Sprecher 1", s.Speaker));
    }

    [Fact]
    public void Merge_WordOutsideAllTurns_TakesNearestTurn()
    {
        var sections = ProtocolTranscript.Merge([W(0, "a"), W(10, "b")], [new SpeakerTurn(0, 1, 0), new SpeakerTurn(11, 12, 1)]);

        Assert.Equal(["Sprecher 1", "Sprecher 2"], sections.Select(s => s.Speaker));
    }

    [Theory]
    [InlineData(5, "0:05")]
    [InlineData(125.4, "2:05")]
    [InlineData(3725, "1:02:05")]
    public void Time_IsShort(double seconds, string expected) => Assert.Equal(expected, ProtocolTranscript.Time(seconds));

    [Fact]
    public void Split_KeepsSectionsTogether_AndCutsOversizedOnes()
    {
        var sections = new[]
        {
            new TranscriptSection("Sprecher 1", 0, 1, new string('a', 50)),
            new TranscriptSection("Sprecher 2", 1, 2, new string('b', 50)),
            new TranscriptSection("Sprecher 1", 2, 3, new string('c', 250)),
        };

        var parts = ProtocolMaker.Split(sections, 100);

        Assert.All(parts, p => Assert.True(p.Length <= 100));
        Assert.Contains(parts, p => p.Contains("aaaa", StringComparison.Ordinal) && !p.Contains("bbbb", StringComparison.Ordinal));
        Assert.Equal(100, parts.Sum(p => p.Count(c => c is 'a' or 'b')));
        Assert.True(parts.Count >= 4);
    }

    [Fact]
    public async Task Create_SummarizesInParts_MergesAndStores()
    {
        var audio = Path.Combine(_root, "sitzung.mp3");
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(audio, [1, 2, 3], TestContext.Current.CancellationToken);
        var words = Enumerable.Range(0, 1500).Select(i => W(i, "wort" + i)).ToList();
        var transcriber = new FakeTranscriber(new TranscriptResult(1500, words, [new SpeakerTurn(0, 750, 0), new SpeakerTurn(750, 1501, 1)], null));
        var store = new ProtocolStore(Path.Combine(_root, "protokolle"));
        var ki = new KiProfile { Id = "test", Parameters = new KiParameters { ContextLength = 2048 } };
        var asked = new List<ChatRequest>();

        var entry = await new ProtocolMaker(transcriber, store).CreateAsync(audio, "Team Sitzung", ki, -1, (request, _) =>
        {
            asked.Add(request);
            return Task.FromResult("<think>x</think>## Überblick\nTest mit Sprecher 1.");
        }, null, TestContext.Current.CancellationToken);

        Assert.True(asked.Count >= 3); // mindestens zwei Teile und das Zusammenführen
        Assert.Contains("Teil-Protokolle", asked[^1].Messages[0].Content, StringComparison.Ordinal);
        Assert.Equal("## Überblick\nTest mit Sprecher 1.", entry.Summary);
        Assert.EndsWith("-team-sitzung", entry.Name, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(entry.Folder, "aufnahme.mp3")));
        Assert.Contains("Sprecher 2", await File.ReadAllTextAsync(entry.TranscriptPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var renamed = store.RenameSpeakers(entry, new Dictionary<string, string> { ["Sprecher 1"] = "Anna" });
        var loaded = Assert.Single(store.List());
        Assert.Equal(["Anna", "Sprecher 2"], loaded.Speakers);
        Assert.Contains("Test mit Anna.", loaded.Summary, StringComparison.Ordinal);
        Assert.Equal(renamed.Name, store.Find("team")?.Name);
        Assert.Contains("Anna", await File.ReadAllTextAsync(loaded.ProtocolPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_WithoutSpeech_Fails()
    {
        var maker = new ProtocolMaker(new FakeTranscriber(new TranscriptResult(3, [], [], null)), new ProtocolStore(_root));
        await Assert.ThrowsAsync<InvalidOperationException>(() => maker.CreateAsync("x.wav", null, new KiProfile { Id = "t" }, -1,
            (_, _) => Task.FromResult(""), null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Teamsitzung: Q4 / Budget!", "teamsitzung-q4-budget")]
    [InlineData("???", "protokoll")]
    public void Slug_IsSafeFolderName(string title, string expected) => Assert.Equal(expected, ProtocolStore.Slug(title));

    private sealed class FakeTranscriber(TranscriptResult result) : IProtocolTranscriber
    {
        public string? Problem() => null;

        public Task<TranscriptResult> TranscribeAsync(string audioPath, int speakers, IProgress<string>? progress, CancellationToken ct) =>
            Task.FromResult(result);
    }
}
