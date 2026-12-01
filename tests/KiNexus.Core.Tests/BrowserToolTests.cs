using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Tools;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tests;

/// <summary>Ein Browser nur für Tests: feste Seite, merkt sich Klicks und Tippen.</summary>
internal sealed class FakeBrowser : IBrowserSession
{
    public BrowserPage Page { get; set; } = new("https://example.org/", "Beispiel", "Hallo Welt",
    [
        new BrowserElement(1, "link", "Mehr erfahren"),
        new BrowserElement(2, "input:text", "Name"),
        new BrowserElement(3, "input:password", "Passwort", Sensitive: true),
        new BrowserElement(4, "button", "Jetzt verbindlich buchen"),
        new BrowserElement(5, "button", "Weiter"),
    ]);

    public List<string> Actions { get; } = [];

    public Task<BrowserPage> OpenAsync(string url, CancellationToken ct)
    {
        Actions.Add("open " + url);
        return Task.FromResult(Page);
    }

    public Task<BrowserPage> ReadAsync(CancellationToken ct) => Task.FromResult(Page);

    public Task<string> ClickAsync(int element, CancellationToken ct)
    {
        Actions.Add($"click {element}");
        return Task.FromResult("Geklickt.");
    }

    public Task<string> ClickAtAsync(int x, int y, CancellationToken ct)
    {
        Actions.Add($"clickAt {x},{y}");
        return Task.FromResult("Geklickt.");
    }

    public Task<string> TypeAsync(int element, string text, bool submit, CancellationToken ct)
    {
        Actions.Add($"type {element} {text}");
        return Task.FromResult("Getippt.");
    }

    public Task<string> KeyAsync(string key, CancellationToken ct) => Task.FromResult("ok");

    public Task<string> ScrollAsync(bool down, CancellationToken ct) => Task.FromResult("ok");

    public Task<(string Path, int Width, int Height)> ScreenshotAsync(CancellationToken ct) => Task.FromResult(("foto.png", 800, 600));

    public Task HandOverAsync(string reason, CancellationToken ct)
    {
        Actions.Add("handover " + reason);
        return Task.CompletedTask;
    }

    public void ShowStatus(string text)
    {
    }

    public void Begin(string task) => Actions.Add("begin");

    public string? CurrentPage { get; set; }
}

public sealed class BrowserToolTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChatChunk Call(string name, string args) => ChatChunk.FromToolCalls([new ToolCall("c", name, args)]);

    private static BrowserTool Tool(FakeBrowser browser, bool canSee = false) =>
        new(browser, _ => Task.FromResult(canSee), () => 8, () => new DateTime(2026, 12, 1));

    [Fact]
    public async Task Committing_Click_AsksFirst_AndStopsOnNo()
    {
        var browser = new FakeBrowser();
        var host = new ScriptedHost(confirm: false);
        host.Answers.Enqueue([Call("klicken", """{"nummer":4}""")]);
        host.Answers.Enqueue([ChatChunk.FromText("Nicht gebucht.")]);

        var result = await Tool(browser).RunAsync(new ToolInvocation(1, new KiProfile(), "Buche", []), host, Ct);

        Assert.Single(host.Questions);
        Assert.Contains("Jetzt verbindlich buchen", host.Questions[0], StringComparison.Ordinal);
        Assert.DoesNotContain("click 4", browser.Actions);
        Assert.Equal("Nicht gebucht.", result.Text);
    }

    [Fact]
    public async Task NormalClick_NoQuestion()
    {
        var browser = new FakeBrowser();
        var host = new ScriptedHost(confirm: false);
        host.Answers.Enqueue([Call("klicken", """{"nummer":5}""")]);
        host.Answers.Enqueue([ChatChunk.FromText("ok")]);

        await Tool(browser).RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), host, Ct);

        Assert.Empty(host.Questions);
        Assert.Contains("click 5", browser.Actions);
    }

    [Fact]
    public async Task Typing_IntoPasswordOrCardNumber_IsRefused()
    {
        var browser = new FakeBrowser();
        var host = new ScriptedHost();
        host.Answers.Enqueue([Call("tippen", """{"nummer":3,"text":"geheim"}""")]);
        host.Answers.Enqueue([Call("tippen", """{"nummer":2,"text":"4111 1111 1111 1111"}""")]);
        host.Answers.Enqueue([Call("tippen", """{"nummer":2,"text":"Mael"}""")]);
        host.Answers.Enqueue([ChatChunk.FromText("fertig")]);

        await Tool(browser).RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), host, Ct);

        Assert.Equal(["begin", "type 2 Mael"], browser.Actions);
        Assert.Contains(host.Requests[1].Messages, m => m.Role == ChatRole.Tool && m.Content.Contains("uebergeben", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HandOver_EndsTheRun()
    {
        var browser = new FakeBrowser();
        var host = new ScriptedHost();
        host.Answers.Enqueue([Call("uebergeben", """{"grund":"Bitte bezahlen"}""")]);

        var result = await Tool(browser).RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), host, Ct);

        Assert.Single(host.Requests);
        Assert.Contains("handover Bitte bezahlen", browser.Actions);
        Assert.Contains("bei dir", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Screenshot_OnlyForVision_AndShownToTheModel()
    {
        var host = new ScriptedHost();
        host.Answers.Enqueue([Call("ansehen", "{}")]);
        host.Answers.Enqueue([ChatChunk.FromText("gesehen")]);

        await Tool(new FakeBrowser(), canSee: true).RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), host, Ct);

        Assert.Contains(host.Requests[0].Tools!, t => t.Name == "klicken_bei");
        var last = host.Requests[1].Messages[^1];
        Assert.Equal(ChatRole.User, last.Role);
        Assert.Equal(["foto.png"], last.ImagePaths);

        var blind = new ScriptedHost();
        await Tool(new FakeBrowser()).RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), blind, Ct);
        Assert.DoesNotContain(blind.Requests[0].Tools!, t => t.Name is "ansehen" or "klicken_bei");
    }

    [Theory]
    [InlineData("Jetzt bezahlen", true)]
    [InlineData("Tisch reservieren", true)]
    [InlineData("Place order", true)]
    [InlineData("Absenden", true)]
    [InlineData("Weiter", false)]
    [InlineData("Speisekarte", false)]
    public void IsCommitting(string label, bool expected) => Assert.Equal(expected, BrowserTool.IsCommitting(label));

    [Theory]
    [InlineData("4111 1111 1111 1111", true)]
    [InlineData("CH93 0076 2011 6238 5295 7", true)]
    [InlineData("Mael", false)]
    [InlineData("079 123 45 67", false)]
    [InlineData("2 Personen, 19:30", false)]
    public void LooksSensitive(string text, bool expected) => Assert.Equal(expected, BrowserTool.LooksSensitive(text));

    [Fact]
    public void ParseAndDescribe_Page()
    {
        var page = BrowserTool.ParsePage("""
            {"url":"https://x.ch/","title":"X","text":"Willkommen","elements":[
              {"n":1,"kind":"link","label":"Start","value":"","sensitive":false},
              {"n":7,"kind":"input:password","label":"Passwort","value":"","sensitive":true}]}
            """);

        Assert.Equal(2, page.Elements.Count);
        Assert.True(page.Elements[1].Sensitive);
        var text = BrowserTool.Describe(page);
        Assert.Contains("[1] link „Start“", text, StringComparison.Ordinal);
        Assert.Contains("[7] input:password „Passwort“ (nur der Benutzer)", text, StringComparison.Ordinal);
        Assert.Contains("Willkommen", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenWindow_IsReadFirst_AndShownToTheMainChat()
    {
        var browser = new FakeBrowser { CurrentPage = "Lichess (https://lichess.org/abc)" };
        var tool = Tool(browser);
        var host = new ScriptedHost();

        Assert.Contains("Im Fenster ist gerade offen: Lichess (https://lichess.org/abc)", tool.ShortDescription, StringComparison.Ordinal);
        await tool.RunAsync(new ToolInvocation(1, new KiProfile(), "Mach den nächsten Zug", []), host, Ct);

        var task = host.Requests[0].Messages[1].Content;
        Assert.StartsWith("Mach den nächsten Zug", task, StringComparison.Ordinal);
        Assert.Contains("schon diese Seite offen", task, StringComparison.Ordinal);
        Assert.Contains("[5] button „Weiter“", task, StringComparison.Ordinal);
        Assert.DoesNotContain("Im Fenster ist gerade offen", Tool(new FakeBrowser()).ShortDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void SubAgent_ShortensOldResults_KeepsTheLast()
    {
        var messages = new List<ChatMessage> { new(ChatRole.System, "s"), new(ChatRole.User, "u") };
        for (var i = 1; i <= 4; i++)
        {
            messages.Add(new ChatMessage(ChatRole.Tool, $"Adresse: seite{i}\n" + new string('x', 500)) { ToolCallId = $"c{i}" });
        }

        SubAgent.ShortenOldResults(messages, 2);

        var tools = messages.Where(m => m.Role == ChatRole.Tool).ToList();
        Assert.Equal("Adresse: seite1 [älteres Ergebnis gekürzt]", tools[0].Content);
        Assert.Equal("c2", tools[1].ToolCallId);
        Assert.EndsWith("gekürzt]", tools[1].Content, StringComparison.Ordinal);
        Assert.True(tools[2].Content.Length > 500);
        Assert.True(tools[3].Content.Length > 500);
    }

    [Fact]
    public void Describe_MarksElementsOutOfView()
    {
        var page = new BrowserPage("u", "t", "x", [new BrowserElement(9, "link", "Impressum", InView: false)]);

        Assert.Contains("[9] link „Impressum“ (unten/oben, scrollen)", BrowserTool.Describe(page), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ Musik: Modelle und LoRAs

    [Fact]
    public void MusicModelSet_FindsModelsAndLoras_BuiltInFirst()
    {
        var music = _temp.Combine("music");
        Directory.CreateDirectory(Path.Combine(music, "diffusion_models"));
        Directory.CreateDirectory(Path.Combine(music, "loras"));
        File.WriteAllBytes(Path.Combine(music, "diffusion_models", "aaa-eigenes.safetensors"), [1]);
        File.WriteAllBytes(Path.Combine(music, "diffusion_models", MusicModelSet.AceStep15Turbo.Model), [1]);
        File.WriteAllBytes(Path.Combine(music, "loras", "stil.safetensors"), [1]);

        Assert.Equal([MusicModelSet.AceStep15Turbo.Model, "aaa-eigenes.safetensors"], MusicModelSet.FindModels(music));
        Assert.Equal(["stil.safetensors"], MusicModelSet.FindLoras(music));
        Assert.Empty(MusicModelSet.FindLoras(_temp.Combine("fehlt")));
        Assert.EndsWith(Path.Combine("loras", "stil.safetensors"), (MusicModelSet.AceStep15Turbo with { Lora = "stil.safetensors" }).Files(music)[^1], StringComparison.Ordinal);
    }

    public void Dispose() => _temp.Dispose();
}
