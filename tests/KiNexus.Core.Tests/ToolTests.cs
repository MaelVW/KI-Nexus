using System.Runtime.CompilerServices;
using System.Text.Json;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Settings;
using KiNexus.Core.Tools;
using KiNexus.Core.Video;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KiNexus.Core.Tests;

/// <summary>Ein Tool nur für Tests: gibt den Auftrag zurück und zählt die Aufrufe.</summary>
internal sealed class EchoTool(bool endsTurn = false, IReadOnlyList<string>? images = null) : ITool
{
    public List<ToolInvocation> Calls { get; } = [];
    public string Name => "echo";
    public string DisplayName => "Echo";
    public string ShortDescription => "Gibt den Auftrag zurück.";
    public string? Problem { get; set; }

    public string? Unavailable(KiProfile ki) => Problem;

    public Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        Calls.Add(invocation);
        host.Report(new ToolStep("aufruf", "echo()"));
        return Task.FromResult(new ToolResult($"Echo: {invocation.Task}", images, endsTurn, new Dictionary<string, string> { ["x"] = "1" }));
    }
}

/// <summary>Ein Host nur für Tests: spielt feste Antworten ab und merkt sich die Schritte.</summary>
internal sealed class ScriptedHost(bool confirm = true) : IToolHost
{
    public Queue<List<ChatChunk>> Answers { get; } = new();
    public List<ChatRequest> Requests { get; } = [];
    public List<ToolStep> Steps { get; } = [];
    public List<string> Questions { get; } = [];

    public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        Requests.Add(request);
        var answer = Answers.Count > 0 ? Answers.Dequeue() : [ChatChunk.FromText("fertig")];
        foreach (var chunk in answer)
        {
            await Task.Yield();
            yield return chunk;
        }
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        Questions.Add(message);
        return Task.FromResult(confirm);
    }

    public void Report(ToolStep step) => Steps.Add(step);
}

public sealed class ToolTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeBackend _backend = new(EngineKind.LlamaCpp);
    private readonly ChatRepository _repository;
    private readonly SettingsService _settings;
    private readonly EngineManager _engines;

    public ToolTests()
    {
        _repository = new ChatRepository(_temp.Combine("chats.db"), NullLogger<ChatRepository>.Instance);
        _settings = new SettingsService(_temp.Combine("settings.json"), NullLogger<SettingsService>.Instance);
        _engines = new EngineManager([_backend, new FakeBackend(EngineKind.Ollama)], NullLogger<EngineManager>.Instance, new FakeTimeProvider());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static KiProfile Ki => new() { Id = "test", DisplayName = "Test", SystemPrompt = "Sei nett." };

    private static ChatChunk Call(string name, string args, string id = "c1") => ChatChunk.FromToolCalls([new ToolCall(id, name, args)]);

    private ChatService Service(params ITool[] tools) => new(_repository, _engines, new AttachmentStore(_temp.Combine("attachments")), _settings,
        NullLogger<ChatService>.Instance, new ToolRegistry(tools));

    private async Task<ChatRecord> ChatWithToolsAsync(ChatService service, params string[] tools)
    {
        await _repository.InitializeAsync(Ct);
        var chat = await service.CreateChatAsync(Ki, false, Ct);
        return await service.UpdateChatAsync(chat with { Tools = tools }, Ct);
    }

    private static async Task<List<ChatTurnEvent>> RunAsync(IAsyncEnumerable<ChatTurnEvent> events)
    {
        var list = new List<ChatTurnEvent>();
        await foreach (var turnEvent in events)
        {
            list.Add(turnEvent);
        }

        return list;
    }

    // ------------------------------------------------------------------ ChatService mit Tools

    [Fact]
    public async Task ToolLoop_RunsTool_ThenAsksModelAgain_AndSavesRun()
    {
        var echo = new EchoTool();
        var service = Service(echo);
        var chat = await ChatWithToolsAsync(service, "echo");
        _backend.Scripts.Enqueue([Call("echo", """{"auftrag":"Sag hallo"}""")]);
        _backend.Scripts.Enqueue([ChatChunk.FromText("Das Tool sagt hallo.")]);

        var events = await RunAsync(service.SendAsync(chat, Ki, "Frag das Tool", [], false, null, Ct));

        Assert.Single(events.OfType<ToolStarted>());
        Assert.Single(events.OfType<ToolProgressed>());
        var finished = Assert.Single(events.OfType<ToolFinished>());
        Assert.Equal("Echo: Sag hallo", finished.Run.Result);
        Assert.Equal("Sag hallo", Assert.Single(echo.Calls).Task);

        // Erste Anfrage mit Tool-Beschreibung (nur „auftrag“), zweite mit dem Ergebnis als Tool-Nachricht.
        var definition = Assert.Single(_backend.Requests[0].Tools!);
        Assert.Equal("echo", definition.Name);
        Assert.Contains("auftrag", definition.Parameters.ToJsonString(), StringComparison.Ordinal);
        var toolMessage = _backend.Requests[1].Messages[^1];
        Assert.Equal(ChatRole.Tool, toolMessage.Role);
        Assert.Equal("c1", toolMessage.ToolCallId);

        var saved = Assert.IsType<AnswerSaved>(events[^1]).Message!;
        Assert.Equal("Das Tool sagt hallo.", saved.Content);
        var run = Assert.Single(saved.ToolRuns);
        Assert.Equal("1", run.Data["x"]);

        // Gespeichert und wieder gelesen (Spalte tool_runs).
        var stored = (await _repository.GetMessagesAsync(chat.Id, Ct))[^1];
        Assert.Equal("Echo: Sag hallo", Assert.Single(stored.ToolRuns).Result);
    }

    [Fact]
    public async Task ToolLoop_EndsTurn_WithoutSecondRequest_AndKeepsImages()
    {
        var image = _temp.Combine("bild.png");
        await File.WriteAllBytesAsync(image, [1, 2, 3], Ct);
        var service = Service(new EchoTool(endsTurn: true, images: [image]));
        var chat = await ChatWithToolsAsync(service, "echo");
        _backend.Scripts.Enqueue([Call("echo", """{"auftrag":"Bild"}""")]);

        var events = await RunAsync(service.SendAsync(chat, Ki, "Mal was", [], false, null, Ct));

        Assert.Single(_backend.Requests);
        var saved = Assert.IsType<AnswerSaved>(events[^1]).Message!;
        Assert.Equal("Echo: Bild", saved.Content);
        Assert.Equal([image], saved.AttachmentPaths);
    }

    [Fact]
    public async Task ToolLoop_ToolsNotLoaded_AreNotOffered()
    {
        var service = Service(new EchoTool());
        var chat = await ChatWithToolsAsync(service);

        await RunAsync(service.SendAsync(chat, Ki, "Hallo", [], false, null, Ct));

        Assert.Null(_backend.Requests[0].Tools);
    }

    [Fact]
    public async Task ToolLoop_StopsOfferingTools_AfterMaxRounds()
    {
        var service = Service(new EchoTool());
        var chat = await ChatWithToolsAsync(service, "echo");
        for (var i = 0; i < ToolRegistry.MaxRoundsPerAnswer; i++)
        {
            _backend.Scripts.Enqueue([Call("echo", """{"auftrag":"nochmals"}""", $"c{i}")]);
        }

        _backend.Scripts.Enqueue([ChatChunk.FromText("Schluss.")]);

        await RunAsync(service.SendAsync(chat, Ki, "Endlos", [], false, null, Ct));

        Assert.Equal(ToolRegistry.MaxRoundsPerAnswer + 1, _backend.Requests.Count);
        Assert.Null(_backend.Requests[^1].Tools);
    }

    [Fact]
    public async Task ToolLoop_PassesPreviousRunsAndUserImages()
    {
        var echo = new EchoTool();
        var service = Service(echo);
        var chat = await ChatWithToolsAsync(service, "echo");
        _backend.Scripts.Enqueue([Call("echo", """{"auftrag":"eins"}""")]);
        _backend.Scripts.Enqueue([ChatChunk.FromText("ok")]);
        await RunAsync(service.SendAsync(chat, Ki, "Erste", [], false, null, Ct));

        var image = _temp.Combine("foto.png");
        await File.WriteAllBytesAsync(image, [1, 2, 3], Ct);
        _backend.Scripts.Enqueue([Call("echo", """{"auftrag":"zwei"}""")]);
        _backend.Scripts.Enqueue([ChatChunk.FromText("ok")]);
        await RunAsync(service.SendAsync(chat, Ki, "Zweite", [image], false, null, Ct));

        var second = echo.Calls[^1];
        Assert.Equal("eins", Assert.Single(second.PreviousRuns).Task);
        Assert.Single(second.UserImages);
        Assert.Equal(second.UserImages, second.ChatMedia);
    }

    [Fact]
    public void Registry_OllamaHasNoTools_AndUnavailableToolsAreSkipped()
    {
        var echo = new EchoTool { Problem = "braucht NVIDIA" };
        var registry = new ToolRegistry([echo]);

        Assert.NotNull(ToolRegistry.KiProblem(new KiProfile { Engine = EngineKind.Ollama }));
        Assert.Null(ToolRegistry.KiProblem(Ki));
        Assert.Empty(registry.Usable(["echo"], Ki));
        echo.Problem = null;
        Assert.Single(registry.Usable(["ECHO"], Ki));
        Assert.Empty(registry.Usable(["echo"], new KiProfile { Engine = EngineKind.Ollama }));
    }

    [Theory]
    [InlineData("""{"auftrag":"Suche Wetter"}""", "Suche Wetter")]
    [InlineData("kein json", "kein json")]
    [InlineData("""{"anderes":1}""", """{"anderes":1}""")]
    public void ReadTask_ReadsAuftrag_OrFallsBackToText(string json, string expected) =>
        Assert.Equal(expected, ChatService.ReadTask(json));

    [Fact]
    public void ToolRun_Summary_CountsCallsAndTokens()
    {
        var run = new ToolRun
        {
            DisplayName = "Websuche",
            Steps = [new ToolStep("aufruf", "suchen"), new ToolStep("ergebnis", "…"), new ToolStep("aufruf", "seite_lesen")],
            SubTokens = 1820,
            DurationMs = 12_300,
        };

        Assert.Equal("Websuche · 2 Schritte · 1'820 Token im Unter-Chat · 12.3 s", run.Summary);
    }

    // ------------------------------------------------------------------ Unter-Chat

    [Fact]
    public async Task SubAgent_RunsSubTool_ThenReturnsAnswer()
    {
        var host = new ScriptedHost();
        host.Answers.Enqueue([ChatChunk.FromToolCalls([new ToolCall("a", "suchen", """{"anfrage":"katzen"}""")])]);
        host.Answers.Enqueue([ChatChunk.FromText("Katzen schlafen viel.")]);
        var calls = new List<string>();
        SubTool search = new("suchen", "Sucht", ToolSchema.Object(("anfrage", "Begriff", true)), (args, _) =>
        {
            calls.Add(ToolSchema.GetText(args, "anfrage"));
            return Task.FromResult(new SubToolOutput("Treffer 1"));
        });

        var result = await SubAgent.RunAsync(Ki, "Anleitung", "Was machen Katzen?", [search], host, new SubAgentLimits(), Ct);

        Assert.Equal("Katzen schlafen viel.", result.Text);
        Assert.Equal(["katzen"], calls);
        Assert.Equal("Anleitung", host.Requests[0].Messages[0].Content);
        Assert.False(host.Requests[0].Think);
        Assert.Equal(ChatRole.Tool, host.Requests[1].Messages[^1].Role);
        Assert.Contains(host.Steps, s => s.Kind == "aufruf");
    }

    [Fact]
    public async Task SubAgent_StopsAtMaxSteps_AndAsksForSummary()
    {
        var host = new ScriptedHost();
        for (var i = 0; i < 5; i++)
        {
            host.Answers.Enqueue([ChatChunk.FromToolCalls([new ToolCall($"a{i}", "suchen", "{}")])]);
        }

        host.Answers.Enqueue([ChatChunk.FromText("Zusammenfassung")]);
        SubTool search = new("suchen", "Sucht", new System.Text.Json.Nodes.JsonObject(), (_, _) => Task.FromResult(new SubToolOutput("nichts")));

        var result = await SubAgent.RunAsync(Ki, "A", "B", [search], host, new SubAgentLimits(MaxSteps: 2), Ct);

        Assert.Equal(3, host.Requests.Count);
        Assert.Null(host.Requests[^1].Tools);
        Assert.Contains(host.Steps, s => s.Kind == "hinweis");
        Assert.True(result.Finished);
    }

    [Fact]
    public async Task SubAgent_FinishFlag_EndsImmediately_WithImagesAndData()
    {
        var host = new ScriptedHost();
        host.Answers.Enqueue([ChatChunk.FromToolCalls([new ToolCall("a", "bild_erzeugen", "{}")])]);
        SubTool make = new("bild_erzeugen", "Bild", new System.Text.Json.Nodes.JsonObject(), (_, _) =>
            Task.FromResult(new SubToolOutput("Hier", ["x.png"], Finish: true, new Dictionary<string, string> { ["seed"] = "7" })));

        var result = await SubAgent.RunAsync(Ki, "A", "B", [make], host, new SubAgentLimits(), Ct);

        Assert.Single(host.Requests);
        Assert.Equal(["x.png"], result.Images);
        Assert.Equal("7", result.Data!["seed"]);
    }

    [Fact]
    public async Task SubAgent_UnknownToolAndBadJson_AreReportedToTheModel()
    {
        var host = new ScriptedHost();
        host.Answers.Enqueue([ChatChunk.FromToolCalls([new ToolCall("a", "gibtsnicht", "{}"), new ToolCall("b", "suchen", "{kaputt")])]);
        host.Answers.Enqueue([ChatChunk.FromText("ok")]);
        SubTool search = new("suchen", "Sucht", new System.Text.Json.Nodes.JsonObject(), (_, _) => Task.FromResult(new SubToolOutput("x")));

        await SubAgent.RunAsync(Ki, "A", "B", [search], host, new SubAgentLimits(), Ct);

        var toolMessages = host.Requests[1].Messages.Where(m => m.Role == ChatRole.Tool).Select(m => m.Content).ToList();
        Assert.Contains(toolMessages, m => m.Contains("gibt es nicht", StringComparison.Ordinal));
        Assert.Contains(toolMessages, m => m.Contains("kein gültiges JSON", StringComparison.Ordinal));
    }

    [Fact]
    public void ToolSchema_ReadsTextNumbersAndFlags()
    {
        using var document = JsonDocument.Parse("""{"a":"x","n":3,"s":"4","f":true,"g":"ja"}""");
        var args = document.RootElement;

        Assert.Equal("x", ToolSchema.GetText(args, "a"));
        Assert.Equal("", ToolSchema.GetText(args, "fehlt"));
        Assert.Equal(3, ToolSchema.GetNumber(args, "n"));
        Assert.Equal(4, ToolSchema.GetNumber(args, "s"));
        Assert.Null(ToolSchema.GetNumber(args, "a"));
        Assert.True(ToolSchema.GetFlag(args, "f"));
        Assert.True(ToolSchema.GetFlag(args, "g"));
        Assert.False(ToolSchema.GetFlag(args, "fehlt"));
    }

    // ------------------------------------------------------------------ Dateien (T2)

    private FileTool Files(params string[] allowed) => new(_temp.Combine("arbeitsordner"), () => allowed, () => 8);

    [Fact]
    public void FileTool_Resolve_RelativePathsGoToWorkspace()
    {
        var tool = Files();

        Assert.Equal(_temp.Combine("arbeitsordner", "notiz.md"), tool.Resolve("notiz.md", mustBeTextFile: true));
        Assert.Equal(_temp.Combine("arbeitsordner"), tool.Resolve("", mustBeTextFile: false));
    }

    [Fact]
    public void FileTool_Resolve_BlocksOutsideAndTricks()
    {
        var allowed = _temp.Combine("projekt");
        var tool = Files(allowed);

        Assert.Throws<InvalidOperationException>(() => tool.Resolve(@"..\geheim.txt", mustBeTextFile: true));
        Assert.Throws<InvalidOperationException>(() => tool.Resolve(_temp.Combine("projekt-andere", "a.txt"), mustBeTextFile: true));
        Assert.Throws<InvalidOperationException>(() => tool.Resolve(@"C:\Windows\win.ini", mustBeTextFile: true));
        Assert.Equal(Path.Combine(allowed, "a.cs"), tool.Resolve(Path.Combine(allowed, "a.cs"), mustBeTextFile: true));
        Assert.Throws<InvalidOperationException>(() => tool.Resolve("bild.exe", mustBeTextFile: true));
    }

    [Theory]
    [InlineData("Senden", true)]
    [InlineData("Datei löschen", true)]
    [InlineData("Deinstallieren", true)]
    [InlineData("Speichern", false)]
    [InlineData("Datei", false)]
    public void DesktopTool_IsRisky(string label, bool expected) => Assert.Equal(expected, DesktopTool.IsRisky(label));

    [Fact]
    public void DesktopTool_RiskyKeys()
    {
        Assert.NotNull(DesktopTool.RiskyKeys("ctrl+s", allSelected: false));
        Assert.NotNull(DesktopTool.RiskyKeys("Strg + S", allSelected: false));
        Assert.NotNull(DesktopTool.RiskyKeys("delete", allSelected: true));
        Assert.Null(DesktopTool.RiskyKeys("delete", allSelected: false));
        Assert.Null(DesktopTool.RiskyKeys("ctrl+n", allSelected: true));
        Assert.True(DesktopTool.IsSelectAll("ctrl+a"));
    }

    [Fact]
    public void DesktopTool_DescribesViewAndClickKinds()
    {
        var text = DesktopTool.Describe(new DesktopView("Editor", "notepad", "Hallo",
            [new DesktopElement(1, "button", "Speichern"), new DesktopElement(2, "edit", "Kennwort", Sensitive: true)]));
        Assert.Contains("[1] button „Speichern“", text, StringComparison.Ordinal);
        Assert.Contains("Passwort: nur der Benutzer", text, StringComparison.Ordinal);
        Assert.Equal(ClickKind.Double, DesktopTool.Kind("doppel"));
        Assert.Equal(ClickKind.Right, DesktopTool.Kind("rechts"));
        Assert.Equal(ClickKind.Left, DesktopTool.Kind(""));
    }

    [Fact]
    public async Task FileTool_Replace_ChangesOnlyThePlaceAndReportsDiff()
    {
        var tool = Files();
        var file = _temp.Combine("arbeitsordner", "seite.html");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "a\nb\nc\nb\n", Ct);
        var host = new ScriptedHost();

        Assert.Contains("2-mal", await tool.ReplaceAsync("seite.html", "b", "x", host, Ct), StringComparison.Ordinal);
        Assert.Contains("nicht vor", await tool.ReplaceAsync("seite.html", "zzz", "x", host, Ct), StringComparison.Ordinal);
        Assert.Empty(host.Questions);

        await tool.ReplaceAsync("seite.html", "c\nb", "c\nneu", host, Ct);
        Assert.Equal("a\nb\nc\nneu\n", await File.ReadAllTextAsync(file, Ct));
        Assert.Equal("a\nb\nc\nb\n", await File.ReadAllTextAsync(file + ".bak", Ct));
        var change = Assert.Single(host.Steps, s => s.Kind == "änderung");
        Assert.Contains("+1 −1", change.Title, StringComparison.Ordinal);
        Assert.Contains("- b", change.Detail, StringComparison.Ordinal);
        Assert.Contains("+ neu", change.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void LineDiff_ShowsOnlyChangedLinesWithContext()
    {
        var diff = LineDiff.Compute("1\n2\n3\n4\n5\n6\n7\n8", "1\n2\n3\nvier\n5\n6\n7\n8\n9");
        Assert.Equal(2, diff.Added);
        Assert.Equal(1, diff.Removed);
        Assert.Equal("  3\n- 4\n+ vier\n  5\n…\n  8\n+ 9", diff.Text);
        Assert.False(LineDiff.Compute("x", "x").Changed);
        Assert.Equal(2, LineDiff.Compute("", "a\nb").Added);
    }

    [Theory]
    [InlineData("manuell", ConfirmRisk.Low, false)]
    [InlineData("auto", ConfirmRisk.Low, true)]
    [InlineData("auto", ConfirmRisk.High, false)]
    [InlineData("immer", ConfirmRisk.High, true)]
    [InlineData("immer", ConfirmRisk.Question, false)]
    [InlineData(null, ConfirmRisk.Low, false)]
    public void ConfirmModes_AutoAllows(string? mode, ConfirmRisk risk, bool expected) => Assert.Equal(expected, ConfirmModes.AutoAllows(mode, risk));

    [Theory]
    [InlineData(@"C:\a\b", @"C:\a", true)]
    [InlineData(@"C:\a", @"C:\a\", true)]
    [InlineData(@"C:\ab\c", @"C:\a", false)]
    [InlineData(@"c:\A\B", @"C:\a", true)]
    public void FileTool_IsInside(string path, string root, bool expected) => Assert.Equal(expected, FileTool.IsInside(path, root));

    [Fact]
    public async Task FileTool_Write_AsksFirst_AndBacksUp()
    {
        var tool = Files();
        var file = tool.Resolve("text.txt", mustBeTextFile: true);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "alt", Ct);

        var no = new ScriptedHost(confirm: false);
        Assert.Contains("abgelehnt", await tool.WriteAsync("text.txt", "neu", append: false, no, Ct), StringComparison.Ordinal);
        Assert.Equal("alt", await File.ReadAllTextAsync(file, Ct));
        Assert.Single(no.Questions);

        var yes = new ScriptedHost(confirm: true);
        await tool.WriteAsync("text.txt", "neu", append: false, yes, Ct);
        Assert.Equal("neu", await File.ReadAllTextAsync(file, Ct));
        Assert.Equal("alt", await File.ReadAllTextAsync(file + ".bak", Ct));

        await tool.WriteAsync("text.txt", "+", append: true, yes, Ct);
        Assert.Equal("neu+", await File.ReadAllTextAsync(file, Ct));
    }

    [Fact]
    public async Task FileTool_ReadAndList()
    {
        var tool = Files();
        var yes = new ScriptedHost();
        await tool.WriteAsync(@"unter\a.md", "# Titel", append: false, yes, Ct);

        Assert.Contains("# Titel", await tool.ReadAsync(@"unter\a.md", Ct), StringComparison.Ordinal);
        Assert.Contains("gibt es nicht", await tool.ReadAsync("fehlt.md", Ct), StringComparison.Ordinal);
        Assert.Contains("[Ordner] unter", tool.List(""), StringComparison.Ordinal);
        Assert.Contains("a.md", tool.List("unter"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ Bild (T3)

    [Fact]
    public void ImageTool_Instructions_ListModels_AndLastImage()
    {
        var models = new[] { new ImageModelChoice("FLUX.2 klein 4B (Q8_0)", "x.gguf", true, "Allrounder.", ImageModelSet.Flux2Klein4B) };
        var last = new ToolRun
        {
            Data = new Dictionary<string, string> { [ImageTool.Keys.Prompt] = "a red fox", [ImageTool.Keys.Seed] = "42" },
        };

        var text = ImageTool.Instructions(models, last, hasUserImage: true);

        Assert.Contains("FLUX.2 klein 4B (Q8_0): Allrounder.", text, StringComparison.Ordinal);
        Assert.Contains("a red fox", text, StringComparison.Ordinal);
        Assert.Contains("Seed 42", text, StringComparison.Ordinal);
        Assert.Contains("angehaengtes_bild", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Letztes Bild", ImageTool.Instructions(models, null, false), StringComparison.Ordinal);
    }

    [Fact]
    public void ImageTool_LastImage_SkipsMissingFilesAndFailures()
    {
        var existing = _temp.Combine("da.png");
        File.WriteAllBytes(existing, [1]);
        ToolRun Run(string path, bool failed = false) => new() { Failed = failed, Data = new Dictionary<string, string> { [ImageTool.Keys.Image] = path } };

        Assert.Equal(existing, ImageTool.LastImage([Run(existing), Run(_temp.Combine("weg.png"))])!.Data[ImageTool.Keys.Image]);
        Assert.Null(ImageTool.LastImage([Run(existing, failed: true)]));
        Assert.Null(ImageTool.LastImage([]));
    }

    // ------------------------------------------------------------------ Komprimieren und Kontext (C1, C2)

    private static MessageRecord Message(long id, ChatRole role, string text = "Text") => new() { Id = id, Role = role, Content = text };

    [Fact]
    public void Compaction_Select_KeepsLastMessages_AndCutsBeforeAQuestion()
    {
        var messages = Enumerable.Range(1, 8).Select(i => Message(i, i % 2 == 1 ? ChatRole.User : ChatRole.Assistant)).ToList();

        Assert.Equal([1L, 2, 3, 4], Compaction.Select(messages, 0, 4).Select(m => m.Id));
        Assert.Equal([1L, 2, 3, 4], Compaction.Select(messages, 0, 3).Select(m => m.Id));
        Assert.Equal([3L, 4], Compaction.Select(messages, 2, 4).Select(m => m.Id));
        Assert.Empty(Compaction.Select(messages, 0, 8));
    }

    [Fact]
    public void Compaction_BuildRequest_ContainsOldSummaryAndToolResults()
    {
        var withTool = Message(2, ChatRole.Assistant, "Antwort") with { ToolRuns = [new ToolRun { DisplayName = "Websuche", Result = "Quelle X" }] };

        var request = Compaction.BuildRequest("Alt: A", [Message(1, ChatRole.User, "Frage"), withTool], 8192);

        Assert.Equal(ChatRole.System, request[0].Role);
        Assert.Contains("Alt: A", request[1].Content, StringComparison.Ordinal);
        Assert.Contains("Benutzer: Frage", request[1].Content, StringComparison.Ordinal);
        Assert.Contains("[Tool Websuche: Quelle X]", request[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Compaction_Clean_RemovesThinking() =>
        Assert.Equal("- Punkt", Compaction.Clean("<think>hmm</think>\n- Punkt\n"));

    [Fact]
    public async Task Compact_StoresSummary_AndLaterRequestsUseIt()
    {
        var service = Service();
        var chat = await ChatWithToolsAsync(service);
        for (var i = 1; i <= 3; i++)
        {
            await RunAsync(service.SendAsync(chat, Ki, $"Frage {i}", [], false, null, Ct));
        }

        _backend.Scripts.Enqueue([ChatChunk.FromText("<think>x</think>- Es ging um Fragen.")]);
        chat = await service.CompactAsync(chat, Ki, null, Ct);

        Assert.Equal("- Es ging um Fragen.", chat.Summary);
        Assert.True(chat.IsCompacted);
        var stored = await _repository.GetChatAsync(chat.Id, Ct);
        Assert.Equal(chat.SummaryUntil, stored!.SummaryUntil);

        await RunAsync(service.SendAsync(chat, Ki, "Frage 4", [], false, null, Ct));
        var request = _backend.Requests[^1];
        Assert.Contains("Es ging um Fragen.", request.Messages[0].Content, StringComparison.Ordinal);
        Assert.DoesNotContain(request.Messages, m => m.Content == "Frage 1");
        Assert.Contains(request.Messages, m => m.Content == "Frage 3");

        chat = await service.ClearSummaryAsync(chat, Ct);
        Assert.False(chat.IsCompacted);
    }

    [Fact]
    public async Task Migration_FromVersion2_AddsSummaryAndProjects_AndKeepsChats()
    {
        // Simulate the released version-2 schema before summary and project migrations.
        await _repository.InitializeAsync(Ct);
        var chat = await _repository.CreateChatAsync("test", false, Ct);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_temp.Combine("chats.db")}"))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "DROP INDEX ix_chats_project; ALTER TABLE chats DROP COLUMN project_id; DROP TABLE chat_projects; "
                                  + "ALTER TABLE chats DROP COLUMN summary_until; ALTER TABLE chats DROP COLUMN summary; PRAGMA user_version = 2;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        SqliteCleanup();
        var reopened = new ChatRepository(_temp.Combine("chats.db"), NullLogger<ChatRepository>.Instance);
        await reopened.InitializeAsync(Ct);

        var chats = await reopened.ListChatsAsync(null, Ct);
        Assert.Equal(chat.Id, Assert.Single(chats).Id);
        Assert.False(chats[0].IsCompacted);
        await using var verify = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_temp.Combine("chats.db")}");
        await verify.OpenAsync(Ct);
        await using var versionCommand = verify.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        Assert.Equal((long)ChatRepository.LatestVersion, await versionCommand.ExecuteScalarAsync(Ct));
        Assert.Empty(await reopened.ListProjectsAsync(Ct));
    }

    [Fact]
    public async Task Compact_WithTooFewMessages_Throws()
    {
        var service = Service();
        var chat = await ChatWithToolsAsync(service);
        await RunAsync(service.SendAsync(chat, Ki, "Nur eine", [], false, null, Ct));

        await Assert.ThrowsAsync<InferenceException>(() => service.CompactAsync(chat, Ki, null, Ct));
    }

    [Fact]
    public void ContextOverview_SplitsIntoParts_AndCountsSummarized()
    {
        var ki = new KiProfile { SystemPrompt = new string('a', 320), Parameters = new KiParameters { ContextLength = 4096, MaxTokens = 1024 } };
        var chat = new ChatRecord(1, "t", null, DateTimeOffset.Now, DateTimeOffset.Now, false, null) { Summary = "kurz", SummaryUntil = 2 };
        var messages = Enumerable.Range(1, 6).Select(i => Message(i, i % 2 == 1 ? ChatRole.User : ChatRole.Assistant, new string('x', 64))).ToList();
        var tools = new[] { ToolRegistry.MainDefinition(new EchoTool()) };

        var breakdown = ContextOverview.Describe(chat, ki, messages, tools);

        Assert.Equal(["system", "summary", "tools", "history", "reserve", "free"], breakdown.Parts.Select(p => p.Key));
        Assert.Equal(4096, breakdown.Parts.Sum(p => p.Tokens));
        Assert.Equal(1024, breakdown.Parts.Single(p => p.Key == "reserve").Tokens);
        Assert.Equal(2, breakdown.MessagesSummarized);
        Assert.Equal(4, breakdown.MessagesInContext);
        Assert.Equal(0, breakdown.MessagesDropped);
        Assert.False(breakdown.ShouldCompact);
    }

    [Fact]
    public void ContextOverview_FullContext_DropsOldest_AndSuggestsCompacting()
    {
        var ki = new KiProfile { Parameters = new KiParameters { ContextLength = 1024, MaxTokens = 256 } };
        var chat = new ChatRecord(1, "t", null, DateTimeOffset.Now, DateTimeOffset.Now, false, null);
        var messages = Enumerable.Range(1, 10).Select(i => Message(i, i % 2 == 1 ? ChatRole.User : ChatRole.Assistant, new string('x', 600))).ToList();

        var breakdown = ContextOverview.Describe(chat, ki, messages, []);

        Assert.True(breakdown.MessagesDropped > 0);
        Assert.True(breakdown.ShouldCompact);
        Assert.Equal(1024, breakdown.Parts.Sum(p => p.Tokens));
    }

    [Theory]
    [InlineData("/tools", TerminalCommandKind.Tools, "")]
    [InlineData("/tool websuche", TerminalCommandKind.ToggleTool, "websuche")]
    [InlineData("/kontext", TerminalCommandKind.Context, "")]
    [InlineData("/komprimieren", TerminalCommandKind.Compact, "")]
    [InlineData("/compact", TerminalCommandKind.Compact, "")]
    [InlineData("/tool", TerminalCommandKind.Invalid, "")]
    public void TerminalCommands_ToolsAndContext(string input, TerminalCommandKind kind, string argument)
    {
        var command = TerminalCommands.Parse(input);

        Assert.Equal(kind, command.Kind);
        Assert.Equal(argument, command.Argument);
    }

    public void Dispose()
    {
        SqliteCleanup();
        _temp.Dispose();
    }

    private static void SqliteCleanup() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
}
