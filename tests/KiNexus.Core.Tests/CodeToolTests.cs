using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Tools;

namespace KiNexus.Core.Tests;

/// <summary>Runner nur für Tests: gibt eine feste Antwort und legt auf Wunsch ein Diagramm an.</summary>
internal sealed class FakeCodeRunner : ICodeRunner
{
    public string? ProblemText { get; set; }
    public List<string> Codes { get; } = [];
    public Func<string, string, CodeRunResult>? Answer { get; set; }

    public string? Problem() => ProblemText;

    public Task<CodeRunResult> RunAsync(string code, string folder, TimeSpan timeout, CancellationToken ct)
    {
        Codes.Add(code);
        return Task.FromResult(Answer?.Invoke(code, folder) ?? new CodeRunResult(true, "42\n", "", [], [], 0.1));
    }
}

/// <summary>Bauplan Module N2: Code ausführen.</summary>
public sealed class CodeToolTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeCodeRunner _runner = new();
    private CodeToolOptions _options = new(60, AskBeforeRun: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    private CodeTool Tool() => new(_runner, new AttachmentStore(_temp.Combine("anhaenge")), _temp.Combine("code"),
        () => [_temp.Combine("arbeit")], () => _options, () => 4);

    private static ChatChunk Call(string name, string args) => ChatChunk.FromToolCalls([new ToolCall("c1", name, args)]);

    [Fact]
    public async Task Run_AsksFirst_RunsCode_AndReturnsAnswer()
    {
        var host = new ScriptedHost();
        host.Answers.Enqueue([Call("ausfuehren", """{"code":"print(6*7)"}""")]);
        host.Answers.Enqueue([ChatChunk.FromText("Das Ergebnis ist 42.")]);

        var result = await Tool().RunAsync(new ToolInvocation(7, new KiProfile { Id = "t" }, "Rechne 6 mal 7", []), host, Ct);

        Assert.Equal("Das Ergebnis ist 42.", result.Text);
        Assert.Equal(["print(6*7)"], _runner.Codes);
        Assert.Contains("print(6*7)", Assert.Single(host.Questions), StringComparison.Ordinal);
        Assert.Contains("Ausgabe:\n42", host.Requests[1].Messages.Last(m => m.Role == ChatRole.Tool).Content, StringComparison.Ordinal);
        Assert.True(Directory.Exists(_temp.Combine("code", "7")));
    }

    [Fact]
    public async Task Run_RefusedByUser_DoesNotExecute()
    {
        var host = new ScriptedHost(confirm: false);
        host.Answers.Enqueue([Call("ausfuehren", """{"code":"print(1)"}""")]);
        host.Answers.Enqueue([ChatChunk.FromText("Nicht ausgeführt.")]);

        await Tool().RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), host, Ct);

        Assert.Empty(_runner.Codes);
        Assert.Contains("abgelehnt", host.Requests[1].Messages.Last(m => m.Role == ChatRole.Tool).Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_WithoutAsking_WhenSwitchedOff()
    {
        _options = new CodeToolOptions(30, AskBeforeRun: false);
        var host = new ScriptedHost(confirm: false);
        host.Answers.Enqueue([Call("ausfuehren", """{"code":"print(1)"}""")]);

        await Tool().RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), host, Ct);

        Assert.Single(_runner.Codes);
        Assert.Empty(host.Questions);
    }

    [Fact]
    public async Task Run_PutsDiagramsIntoTheChat()
    {
        _runner.Answer = (_, folder) =>
        {
            Directory.CreateDirectory(folder);
            var png = Path.Combine(folder, "diagramm-1.png");
            File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47]);
            return new CodeRunResult(true, "", "", [png], [], 0.2);
        };
        var host = new ScriptedHost();
        host.Answers.Enqueue([Call("ausfuehren", """{"code":"plt.plot([1,2])"}""")]);
        host.Answers.Enqueue([ChatChunk.FromText("Hier ist die Kurve.")]);

        var result = await Tool().RunAsync(new ToolInvocation(3, new KiProfile(), "Zeichne", []), host, Ct);

        var image = Assert.Single(result.Images!);
        Assert.StartsWith(_temp.Combine("anhaenge"), image, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(image));
    }

    [Fact]
    public async Task Unavailable_WhenEnvironmentMissing()
    {
        _runner.ProblemText = "Umgebung fehlt";
        var tool = Tool();

        Assert.Equal("Umgebung fehlt", tool.Unavailable(new KiProfile()));
        Assert.True((await tool.RunAsync(new ToolInvocation(1, new KiProfile(), "x", []), new ScriptedHost(), Ct)).Failed);
    }

    [Fact]
    public void Fetch_CopiesOnlyFromAllowedFolders()
    {
        Directory.CreateDirectory(_temp.Combine("arbeit"));
        File.WriteAllText(_temp.Combine("arbeit", "daten.csv"), "a,b\n1,2\n");
        File.WriteAllText(_temp.Combine("geheim.txt"), "nein");
        var folder = _temp.Combine("code", "1");
        Directory.CreateDirectory(folder);
        var tool = Tool();

        Assert.StartsWith("Kopiert", tool.Fetch("daten.csv", folder), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(folder, "daten.csv")));
        Assert.Contains("nicht in einem erlaubten Ordner", tool.Fetch(_temp.Combine("geheim.txt"), folder), StringComparison.Ordinal);
        Assert.Contains("gibt es nicht", tool.Fetch("fehlt.csv", folder), StringComparison.Ordinal);
        Assert.Contains("daten.csv", CodeTool.List(folder), StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_ExplainsErrorsTimeoutsAndMissingOutput()
    {
        Assert.Contains("länger als 60 Sekunden", CodeTool.Describe(new CodeRunResult(false, "", "", [], [], 60) { TimedOut = true }, 60), StringComparison.Ordinal);
        Assert.Contains("Fehlermeldung:\nZeroDivisionError", CodeTool.Describe(new CodeRunResult(false, "", "ZeroDivisionError", [], [], 0.1), 60), StringComparison.Ordinal);
        Assert.Contains("print()", CodeTool.Describe(new CodeRunResult(true, "", "", [], [], 0.1), 60), StringComparison.Ordinal);
        Assert.Contains("ergebnis.csv", CodeTool.Describe(new CodeRunResult(true, "ok", "", [], [@"C:\x\ergebnis.csv"], 0.1), 60), StringComparison.Ordinal);
    }
}
