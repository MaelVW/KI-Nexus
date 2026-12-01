using KiNexus.Core.Chats;
using KiNexus.Core.Kis;
using KiNexus.Core.Tools;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tests;

/// <summary>Tools Video, Szenen, Rechner, Gedächtnis.</summary>
public sealed class MoreToolTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------ Rechner

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("2^3^2", 512)]
    [InlineData("-2^2", -4)]
    [InlineData("10 % 4", 2)]
    [InlineData("1'250 * 1.077", 1346.25)]
    [InlineData("3 × 4 ÷ 2", 6)]
    [InlineData("sqrt(16) + abs(-2)", 6)]
    [InlineData("round(17.5 / 3, 2)", 5.83)]
    [InlineData("round(2.5)", 3)]
    [InlineData("max(1, 7, 3) - min(4, 2)", 5)]
    [InlineData("log(1000) + ln(e)", 4)]
    [InlineData("2e3 + .5", 2000.5)]
    [InlineData("2**10", 1024)]
    public void MathExpression_Evaluates(string expression, double expected) =>
        Assert.Equal(expected, MathExpression.Evaluate(expression), 9);

    [Theory]
    [InlineData("")]
    [InlineData("1 / 0")]
    [InlineData("sqrt(-1)")]
    [InlineData("2 +")]
    [InlineData("(1 + 2")]
    [InlineData("foo(1)")]
    [InlineData("1 + a")]
    [InlineData("System.IO.File.Delete(1)")]
    public void MathExpression_RejectsBadInput(string expression) =>
        Assert.Throws<FormatException>(() => MathExpression.Evaluate(expression));

    [Theory]
    [InlineData(0.1 + 0.2, "0.3")]
    [InlineData(1346.25, "1346.25")]
    [InlineData(1.0 / 3, "0.333333333333")]
    [InlineData(-42, "-42")]
    [InlineData(1e20, "1E+20")]
    public void MathExpression_Format(double value, string expected) => Assert.Equal(expected, MathExpression.Format(value));

    [Fact]
    public void Calculator_DatesAndErrors()
    {
        Assert.Contains("23 Tage", CalculatorTool.DaysBetween("2026-12-01", "2026-12-24"), StringComparison.Ordinal);
        Assert.Contains("Donnerstag, 24. Dezember 2026", CalculatorTool.AddDays("2026-12-01", "23"), StringComparison.Ordinal);
        Assert.Contains("JJJJ-MM-TT", CalculatorTool.DaysBetween("morgen", "2026-12-24"), StringComparison.Ordinal);
        Assert.Equal("6 * 7 = 42", CalculatorTool.Calculate("6 * 7"));
        Assert.StartsWith("Fehler", CalculatorTool.Calculate("6 *"), StringComparison.Ordinal);
        Assert.Contains("Dienstag, 1. Dezember 2026", new CalculatorTool(() => new DateTime(2026, 12, 1)).Instructions(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ Gedächtnis

    private MemoryTool Memory() => new(_temp.Combine("gedaechtnis.md"), () => new DateTime(2026, 12, 1));

    [Fact]
    public async Task Memory_RemembersSearchesAndSkipsDuplicates()
    {
        var memory = Memory();

        Assert.StartsWith("Gemerkt (Nummer 1)", await memory.RememberAsync("Mael mag Katzen.", Ct), StringComparison.Ordinal);
        await memory.RememberAsync("Lieblingsfarbe: Violett", Ct);
        Assert.Equal("Das steht schon im Gedächtnis.", await memory.RememberAsync("mael mag katzen.", Ct));
        Assert.Equal("Die Notiz ist leer.", await memory.RememberAsync("  ", Ct));

        var found = Assert.Single(await memory.SearchAsync("katzen", Ct));
        Assert.Equal(1, found.Number);
        Assert.Equal("[2026-12-01] Mael mag Katzen.", found.Entry);
        Assert.Equal(2, (await memory.SearchAsync("", Ct)).Count);
        Assert.Contains("- [2026-12-01] Lieblingsfarbe: Violett", await File.ReadAllTextAsync(memory.File, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Memory_ForgetAsksFirst()
    {
        var memory = Memory();
        await memory.RememberAsync("Eins", Ct);
        await memory.RememberAsync("Zwei", Ct);

        Assert.Contains("Nichts gelöscht", await memory.ForgetAsync(1, new ScriptedHost(confirm: false), Ct), StringComparison.Ordinal);
        Assert.Equal(2, (await memory.ReadAllAsync(Ct)).Count);
        Assert.Contains("gibt es nicht", await memory.ForgetAsync(5, new ScriptedHost(), Ct), StringComparison.Ordinal);

        Assert.Contains("Vergessen", await memory.ForgetAsync(1, new ScriptedHost(), Ct), StringComparison.Ordinal);
        Assert.Equal(["[2026-12-01] Zwei"], await memory.ReadAllAsync(Ct));
    }

    [Fact]
    public async Task Memory_ReadsHandEditedFile()
    {
        var memory = Memory();
        await File.WriteAllTextAsync(memory.File, "# Titel\n\nText\n- von Hand\n- zweite\n", Ct);

        Assert.Equal(["von Hand", "zweite"], await memory.ReadAllAsync(Ct));
    }

    // ------------------------------------------------------------------ Video und Szenen

    [Fact]
    public void AttachmentStore_StoreVideo_KeepsThumbnailAndLastFrame()
    {
        var store = new AttachmentStore(_temp.Combine("attachments"));
        var video = _temp.Combine("roh.mp4");
        var thumb = _temp.Combine("roh.png");
        var last = _temp.Combine("roh_last.png");
        File.WriteAllBytes(video, [1]);
        File.WriteAllBytes(thumb, [2]);
        File.WriteAllBytes(last, [3]);

        var stored = store.StoreVideo(7, video, thumb, last);

        Assert.True(AttachmentStore.IsVideo(stored));
        Assert.Equal([2], File.ReadAllBytes(AttachmentStore.ThumbnailFor(stored)));
        Assert.Equal([3], File.ReadAllBytes(AttachmentStore.LastFrameFor(stored)));
        Assert.False(AttachmentStore.IsVideo(thumb));
    }

    [Fact]
    public void VideoTool_StartImage_PicksTheRightFile()
    {
        var attached = _temp.Combine("foto.png");
        var image = _temp.Combine("bild.png");
        var video = _temp.Combine("clip.mp4");
        foreach (var file in new[] { attached, image, video, AttachmentStore.LastFrameFor(video) })
        {
            File.WriteAllBytes(file, [1]);
        }

        var invocation = new ToolInvocation(1, new KiProfile(), "x", []) { UserImages = [attached], ChatMedia = [image, video] };

        Assert.Equal(attached, VideoToolShared.StartImage("angehaengtes_bild", invocation));
        Assert.Equal(image, VideoToolShared.StartImage("letztes_bild", invocation));
        Assert.Equal(AttachmentStore.LastFrameFor(video), VideoToolShared.StartImage("letztes_video", invocation));
        Assert.Null(VideoToolShared.StartImage("keine", invocation));
        Assert.Contains("letztes_video", VideoToolShared.StartImageHelp(invocation), StringComparison.Ordinal);
        Assert.Contains("kein Startbild", VideoToolShared.StartImageHelp(new ToolInvocation(1, new KiProfile(), "x", [])), StringComparison.Ordinal);
    }

    [Fact]
    public void VideoTool_Instructions_ListModelsAndLastVideo()
    {
        var models = new[] { new VideoModelChoice("LTX-2.3 distilled (Q4_K_M)", "x.gguf", true, true, "Offiziell.", VideoModelVariant.Distilled) };
        var last = new ToolRun
        {
            Data = new Dictionary<string, string> { [VideoToolShared.Keys.Prompt] = "a fox runs", [VideoToolShared.Keys.Seed] = "9" },
        };

        var text = VideoTool.Instructions(models, last, new ToolInvocation(1, new KiProfile(), "x", []));
        var scenes = SceneTool.Instructions(models, new ToolInvocation(1, new KiProfile(), "x", []));

        Assert.Contains("LTX-2.3 distilled (Q4_K_M): Offiziell. Beachtet den Negativ-Prompt nicht", text, StringComparison.Ordinal);
        Assert.Contains("a fox runs", text, StringComparison.Ordinal);
        Assert.Contains("Seed 9", text, StringComparison.Ordinal);
        Assert.Contains($"2 bis {SceneTool.MaxScenes} Szenen", scenes, StringComparison.Ordinal);
    }

    [Fact]
    public void VideoTool_LastVideo_SkipsMissingFiles()
    {
        var video = _temp.Combine("v.mp4");
        File.WriteAllBytes(video, [1]);
        ToolRun Run(string path) => new() { Data = new Dictionary<string, string> { [VideoToolShared.Keys.Video] = path } };

        Assert.Equal(video, VideoToolShared.LastVideo([Run(video), Run(_temp.Combine("weg.mp4"))])!.Data[VideoToolShared.Keys.Video]);
        Assert.Null(VideoToolShared.LastVideo([]));
    }

    public void Dispose() => _temp.Dispose();
}
