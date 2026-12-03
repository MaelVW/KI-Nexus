using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Mcp;
using KiNexus.Core.Tools;

namespace KiNexus.Core.Tests;

public sealed class McpTests
{
    /// <summary>Kleiner MCP-Server in PowerShell: initialize, tools/list (ein Werkzeug "addieren"), tools/call.</summary>
    private const string FakeServer = """
        $ErrorActionPreference = 'Stop'
        while ($null -ne ($line = [Console]::In.ReadLine())) {
          $m = $line | ConvertFrom-Json
          if ($null -eq $m.id) { continue }
          $r = switch ($m.method) {
            'initialize' { @{ protocolVersion = '2025-06-18'; capabilities = @{ tools = @{} }; serverInfo = @{ name = 'fake'; version = '1' } } }
            'tools/list' { @{ tools = @(@{ name = 'addieren'; description = 'Zählt a und b zusammen'; inputSchema = @{ type = 'object'; properties = @{ a = @{ type = 'number' }; b = @{ type = 'number' } } } }) } }
            'tools/call' { @{ content = @(@{ type = 'text'; text = "Summe: $($m.params.arguments.a + $m.params.arguments.b)" }) } }
          }
          [Console]::Out.WriteLine((@{ jsonrpc = '2.0'; id = $m.id; result = $r } | ConvertTo-Json -Depth 10 -Compress))
          [Console]::Out.Flush()
        }
        """;

    [Fact]
    public async Task Stdio_ListsAndCallsTools()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = Path.Combine(Path.GetTempPath(), $"kinexus-mcp-{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(script, FakeServer, ct);
        try
        {
            var config = new McpServerConfig { Name = "Rechner Test", Command = $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{script}\"" };
            await using var hub = new McpHub(() => [config], new HttpClient());
            var problems = new List<string>();
            var connections = await hub.ConnectAllAsync(problems, ct);

            Assert.Empty(problems);
            var connection = Assert.Single(connections);
            Assert.Equal("fake", connection.Client.ServerName);
            Assert.Equal("addieren", Assert.Single(connection.Tools).Name);

            var host = new AnswerHost(allow: true);
            var tool = Assert.Single(McpTool.Build(connections, host));
            Assert.Equal("rechner_test__addieren", tool.Name);
            using var args = JsonDocument.Parse("""{"a": 2, "b": 3}""");
            var output = await tool.Execute(args.RootElement, ct);
            Assert.Equal("Summe: 5", output.Text);
            Assert.Equal(1, host.Asked);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task Call_AsksAndRespectsNo()
    {
        var info = new McpToolInfo("loeschen", "Löscht", new JsonObject { ["type"] = "object" });
        var connection = new McpHub.Connection(new McpServerConfig { Name = "x" }, new McpClient(new NeverTransport()), [info]);
        var host = new AnswerHost(allow: false);
        var tool = Assert.Single(McpTool.Build([connection], host));
        using var args = JsonDocument.Parse("{}");

        var output = await tool.Execute(args.RootElement, TestContext.Current.CancellationToken);

        Assert.Contains("abgelehnt", output.Text);
        Assert.Equal(1, host.Asked);
    }

    [Fact]
    public async Task Http_ReadsJsonAndEventStreamAndKeepsSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/mcp/");
        listener.Start();
        var sessions = new List<string?>();
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                var context = await listener.GetContextAsync();
                using var reader = new StreamReader(context.Request.InputStream);
                var message = JsonNode.Parse(await reader.ReadToEndAsync())!;
                sessions.Add(context.Request.Headers["Mcp-Session-Id"]);
                var id = message["id"];
                var method = message["method"]!.GetValue<string>();
                context.Response.AddHeader("Mcp-Session-Id", "s1");
                if (id is null)
                {
                    context.Response.StatusCode = 202;
                    context.Response.Close();
                    continue;
                }

                JsonNode result = method switch
                {
                    "initialize" => new JsonObject { ["serverInfo"] = new JsonObject { ["name"] = "web" } },
                    "tools/list" => new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "zeit", ["description"] = "Uhrzeit" }) },
                    _ => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "12:00" }) },
                };
                var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString();
                var sse = method != "initialize";
                context.Response.ContentType = sse ? "text/event-stream" : "application/json";
                var body = Encoding.UTF8.GetBytes(sse ? $"event: message\ndata: {answer}\n\n" : answer);
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
        }, ct);

        using var http = new HttpClient();
        await using var client = await McpClient.ConnectAsync(new McpServerConfig { Name = "web", Command = $"http://127.0.0.1:{port}/mcp/" }, http, ct);
        var tools = await client.ListToolsAsync(ct);
        using var args = JsonDocument.Parse("{}");
        var call = await client.CallToolAsync("zeit", args.RootElement, ct);
        await server;

        Assert.Equal("web", client.ServerName);
        Assert.Equal("zeit", Assert.Single(tools).Name);
        Assert.Equal("object", tools[0].InputSchema["type"]!.GetValue<string>());
        Assert.Equal("12:00", call.Text);
        Assert.Null(sessions[0]);
        Assert.All(sessions.Skip(1), s => Assert.Equal("s1", s));
    }

    [Theory]
    [InlineData("Mein Server", "read-file", "mein_server__read_file")]
    [InlineData("äö", "x.y", "x__x_y")]
    public void ToolName_IsSafe(string server, string tool, string expected) => Assert.Equal(expected, McpTool.ToolName(server, tool));

    [Fact]
    public void ReadResult_JoinsTextAndFlagsErrors()
    {
        var result = McpClient.ReadResult(JsonNode.Parse("""{"content":[{"type":"text","text":"a"},{"type":"image","data":""},{"type":"text","text":"b"}],"isError":true}"""));
        Assert.Equal("a\n[Bild]\nb", result.Text);
        Assert.True(result.IsError);
    }

    [Fact]
    public void Allows_FiltersTools()
    {
        var config = new McpServerConfig { OnlyTools = "lesen, suchen" };
        Assert.True(config.Allows("Suchen"));
        Assert.False(config.Allows("loeschen"));
        Assert.True(new McpServerConfig().Allows("alles"));
    }

    private static int FreePort()
    {
        var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    private sealed class NeverTransport : IMcpTransport
    {
        public Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken ct) => throw new InvalidOperationException("darf nicht aufgerufen werden");

        public Task NotifyAsync(string method, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class AnswerHost(bool allow) : IToolHost
    {
        public int Asked { get; private set; }

        public IAsyncEnumerable<KiNexus.Core.Inference.ChatChunk> StreamAsync(KiNexus.Core.Inference.ChatRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> ConfirmAsync(string title, string message, string confirmText)
        {
            Asked++;
            return Task.FromResult(allow);
        }

        public void Report(ToolStep step)
        {
        }
    }
}
