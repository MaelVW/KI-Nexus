using System.Net;
using System.Text.Json.Nodes;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Tools;
using KiNexus.Engines.LlamaCpp;
using KiNexus.Engines.Tools;

namespace KiNexus.Engines.Tests;

/// <summary>W1: Tool-Aufrufe im llama.cpp-Protokoll, DuckDuckGo, Webseiten lesen.</summary>
public class ToolEngineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static KiProfile Ki => new() { Id = "t", DisplayName = "T" };

    // ------------------------------------------------------------------ Protokoll

    [Fact]
    public void Request_WithTools_SendsFunctionsAndParseFlag()
    {
        var tool = new ToolDefinition("websuche", "Sucht", ToolSchema.Object(("auftrag", "Was", true)));
        var body = LlamaCppProtocol.BuildChatRequest(new ChatRequest(Ki, [new ChatMessage(ChatRole.User, "Hi")], false, Tools: [tool]), stream: true);

        var function = body["tools"]![0]!["function"]!;
        Assert.Equal("function", body["tools"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("websuche", function["name"]!.GetValue<string>());
        Assert.Equal("auftrag", function["parameters"]!["required"]![0]!.GetValue<string>());
        Assert.True(body["parse_tool_calls"]!.GetValue<bool>());
    }

    [Fact]
    public void Request_WithoutTools_HasNoToolFields()
    {
        var body = LlamaCppProtocol.BuildChatRequest(new ChatRequest(Ki, [new ChatMessage(ChatRole.User, "Hi")], false), stream: true);

        Assert.Null(body["tools"]);
        Assert.Null(body["parse_tool_calls"]);
    }

    [Fact]
    public void Request_SendsAssistantCallsAndToolResults()
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "Wetter?"),
            new(ChatRole.Assistant, "") { ToolCalls = [new ToolCall("c1", "websuche", """{"auftrag":"Wetter Bern"}""")] },
            new(ChatRole.Tool, "Sonnig") { ToolCallId = "c1" },
        };

        var json = (JsonArray)LlamaCppProtocol.BuildChatRequest(new ChatRequest(Ki, messages, false), stream: true)["messages"]!;

        Assert.Equal("c1", json[1]!["tool_calls"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("""{"auftrag":"Wetter Bern"}""", json[1]!["tool_calls"]![0]!["function"]!["arguments"]!.GetValue<string>());
        Assert.Equal("tool", json[2]!["role"]!.GetValue<string>());
        Assert.Equal("c1", json[2]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal("Sonnig", json[2]!["content"]!.GetValue<string>());
    }

    [Fact]
    public void Stream_ToolCallDeltas_AreJoinedByIndex()
    {
        string[] lines =
        [
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_a","type":"function","function":{"name":"websuche","arguments":""}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"auftrag\":"}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":1,"id":"call_b","function":{"name":"bild","arguments":"{}"}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"Bern\"}"}}]}}]}""",
            "data: [DONE]",
        ];
        var accumulator = new ToolCallAccumulator();

        foreach (var line in lines)
        {
            if (LlamaCppProtocol.ParseStreamLine(line) is { } streamEvent)
            {
                accumulator.Add(streamEvent.ToolCallDeltas);
            }
        }

        var calls = accumulator.Build();
        Assert.True(accumulator.HasCalls);
        Assert.Equal(2, calls.Count);
        Assert.Equal(new ToolCall("call_a", "websuche", """{"auftrag":"Bern"}"""), calls[0]);
        Assert.Equal(new ToolCall("call_b", "bild", "{}"), calls[1]);
    }

    [Fact]
    public void Stream_TextOnly_HasNoToolCalls()
    {
        var streamEvent = LlamaCppProtocol.ParseStreamLine("""data: {"choices":[{"delta":{"content":"Hallo"}}]}""")!;

        Assert.Equal("Hallo", streamEvent.Text);
        Assert.Empty(streamEvent.ToolCallDeltas);
    }

    [Fact]
    public void Accumulator_MissingIdAndArgs_GetDefaults()
    {
        var accumulator = new ToolCallAccumulator();
        accumulator.Add([new ToolCallDelta(3, null, "dateien", "")]);

        Assert.Equal(new ToolCall("call_3", "dateien", "{}"), Assert.Single(accumulator.Build()));
    }

    // ------------------------------------------------------------------ DuckDuckGo

    private const string DuckDuckGoPage = """
        <div class="result results_links">
          <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fgodotengine.org%2Fde%2F&amp;rut=abc">Godot <b>Engine</b></a>
          <a class="result__snippet" href="x">Freie <b>Spiel</b>-Engine &amp; mehr</a>
        </div>
        <div class="result">
          <a class="result__a" href="https://duckduckgo.com/y.js?ad_provider=x">Werbung</a>
          <a class="result__snippet" href="x">Kauf mich</a>
        </div>
        <div class="result">
          <a class="result__a" href="https://docs.godotengine.org/en/stable/">Godot Docs</a>
          <a class="result__snippet" href="x">Dokumentation</a>
        </div>
        """;

    [Fact]
    public void DuckDuckGo_Parse_DecodesLinks_SkipsAds()
    {
        var hits = DuckDuckGoSearch.Parse(DuckDuckGoPage, 8);

        Assert.Equal(2, hits.Count);
        Assert.Equal(new SearchHit("Godot Engine", "https://godotengine.org/de/", "Freie Spiel -Engine & mehr"), hits[0]);
        Assert.Equal("https://docs.godotengine.org/en/stable/", hits[1].Url);
    }

    [Fact]
    public void DuckDuckGo_Parse_RespectsMaxResults() => Assert.Single(DuckDuckGoSearch.Parse(DuckDuckGoPage, 1));

    // ------------------------------------------------------------------ Webseiten

    [Fact]
    public void HtmlText_RemovesScriptsMenus_KeepsStructure()
    {
        const string html = """
            <html><head><title>Test &amp; Seite</title><style>body{}</style></head>
            <body><nav>Menü</nav><script>alert(1)</script>
            <h1>Titel</h1><p>Erster <b>Absatz</b>.</p><ul><li>Eins</li><li>Zwei</li></ul>
            <!-- Kommentar --><footer>Fuss</footer></body></html>
            """;

        var text = HtmlText.ToText(html);

        Assert.Equal("Test & Seite", HtmlText.Title(html));
        Assert.Contains("## Titel", text, StringComparison.Ordinal);
        Assert.Contains("Erster Absatz .", text, StringComparison.Ordinal);
        Assert.Contains("- Eins", text, StringComparison.Ordinal);
        Assert.DoesNotContain("alert", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Menü", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Fuss", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Kommentar", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:192.168.0.1", true)]
    [InlineData("2001:4860:4860::8888", false)]
    public void WebPageReader_IsPrivate(string address, bool expected) =>
        Assert.Equal(expected, WebPageReader.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("http://localhost:8090/v1/models")]
    [InlineData("http://127.0.0.1:8080/")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("ftp://example.org/")]
    [InlineData("kein link")]
    public async Task WebPageReader_BlocksLocalAndNonHttp(string url)
    {
        using var http = new HttpClient(new ThrowingHandler());
        var reader = new WebPageReader(http);

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(url, Ct));
    }

    /// <summary>Darf nie aufgerufen werden: Gesperrte Adressen gehen gar nicht erst ins Netz.</summary>
    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Es wurde trotzdem gesendet: " + request.RequestUri);
    }
}

/// <summary>Stimmen-Worker: Protokoll.</summary>
public class StimmenProtocolTests
{
    [Fact]
    public void Parse_FileDone_AndFallsBackToVoiceEvents()
    {
        var file = Assert.IsType<KiNexus.Engines.Voice.SpeechFileDone>(
            KiNexus.Engines.Voice.StimmenProtocol.Parse("""{"type":"file_done","id":4,"path":"C:/a.wav","seconds":3.5}"""));
        Assert.Equal(4, file.Id);
        Assert.Equal("C:/a.wav", file.Path);
        Assert.Equal(3.5, file.Seconds);

        Assert.IsType<KiNexus.Engines.Voice.VoiceReady>(KiNexus.Engines.Voice.StimmenProtocol.Parse("""{"type":"ready","sampleRate":24000,"device":"cuda","loadMs":9800}"""));
        Assert.Null(KiNexus.Engines.Voice.StimmenProtocol.Parse(" "));
    }

    [Fact]
    public void Commands_HaveTheRightShape()
    {
        var speak = KiNexus.Engines.Voice.StimmenProtocol.Speak(2, "Hallo", 22050);
        Assert.Equal("speak", speak["type"]!.GetValue<string>());
        Assert.Equal(22050, speak["sampleRate"]!.GetValue<int>());

        var voice = KiNexus.Engines.Voice.StimmenProtocol.Voice(null, "de", 0.5, 0.4);
        Assert.Null(voice["reference"]);
        Assert.Equal(0.4, voice["cfg"]!.GetValue<double>());
    }

    [Fact]
    public void Installation_ReportsMissingParts()
    {
        var missing = new KiNexus.Engines.Voice.StimmenInstallation(@"C:\gibtsnicht\python.exe", "w.py", @"C:\gibtsnicht", "log.txt");
        Assert.Contains("setup-stimmen.ps1", missing.Problem(), StringComparison.Ordinal);
    }
}
