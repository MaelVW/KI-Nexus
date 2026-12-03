using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KiNexus.Core.Mcp;

/// <summary>Ein MCP-Server in den Einstellungen. Entweder ein Befehl (stdio) oder eine Adresse (HTTP).</summary>
public sealed class McpServerConfig
{
    /// <summary>Kurzer Name, z.B. "kalender". Wird Teil der Werkzeugnamen.</summary>
    public string Name { get; set; } = "";

    /// <summary>Befehl mit Argumenten, z.B. <c>npx -y @modelcontextprotocol/server-filesystem C:\Daten</c>. Oder eine Adresse http(s)://…</summary>
    public string Command { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>Vor jedem Aufruf eines Werkzeugs nachfragen.</summary>
    public bool AskBeforeCall { get; set; } = true;

    /// <summary>Nur diese Werkzeuge (durch Komma getrennt). Leer = alle.</summary>
    public string OnlyTools { get; set; } = "";

    public bool IsHttp => Command.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || Command.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public bool Allows(string tool)
    {
        var only = OnlyTools.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return only.Length == 0 || only.Contains(tool, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Ein Werkzeug eines MCP-Servers.</summary>
public sealed record McpToolInfo(string Name, string Description, JsonObject InputSchema);

/// <summary>Ergebnis eines Aufrufs: Text (alle Text-Teile) und ob der Server einen Fehler meldet.</summary>
public sealed record McpCallResult(string Text, bool IsError);

/// <summary>Leitung zum Server: eine JSON-RPC-Anfrage hin, Antwort zurück.</summary>
public interface IMcpTransport : IAsyncDisposable
{
    Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken ct);

    Task NotifyAsync(string method, CancellationToken ct);
}

/// <summary>
/// MCP-Client (Model Context Protocol, JSON-RPC 2.0). Kann: verbinden, Werkzeuge auflisten, Werkzeug aufrufen.
/// Ressourcen und Prompts braucht KI-Nexus nicht.
/// </summary>
public sealed class McpClient(IMcpTransport transport) : IAsyncDisposable
{
    public const string ProtocolVersion = "2025-06-18";

    public string ServerName { get; private set; } = "";

    public static async Task<McpClient> ConnectAsync(McpServerConfig config, HttpClient http, CancellationToken ct)
    {
        IMcpTransport transport = config.IsHttp ? new McpHttpTransport(http, config.Command.Trim()) : McpStdioTransport.Start(config.Command);
        var client = new McpClient(transport);
        try
        {
            await client.InitializeAsync(ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        var result = await transport.RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "KI-Nexus", ["version"] = "1" },
        }, ct).ConfigureAwait(false);
        ServerName = result?["serverInfo"]?["name"]?.GetValue<string>() ?? "";
        await transport.NotifyAsync("notifications/initialized", ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken ct)
    {
        var tools = new List<McpToolInfo>();
        string? cursor = null;
        do
        {
            var result = await transport.RequestAsync("tools/list", cursor is null ? null : new JsonObject { ["cursor"] = cursor }, ct).ConfigureAwait(false);
            foreach (var tool in result?["tools"]?.AsArray() ?? [])
            {
                if (tool?["name"]?.GetValue<string>() is not { Length: > 0 } name)
                {
                    continue;
                }

                var schema = tool["inputSchema"] as JsonObject is { } s ? (JsonObject)s.DeepClone() : new JsonObject();
                schema["type"] = "object";
                schema["properties"] ??= new JsonObject();
                tools.Add(new McpToolInfo(name, tool["description"]?.GetValue<string>() ?? "", schema));
            }

            cursor = result?["nextCursor"]?.GetValue<string>();
        }
        while (!string.IsNullOrEmpty(cursor) && tools.Count < 500);

        return tools;
    }

    public async Task<McpCallResult> CallToolAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        var args = arguments.ValueKind == JsonValueKind.Object ? JsonNode.Parse(arguments.GetRawText()) : new JsonObject();
        var result = await transport.RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args }, ct).ConfigureAwait(false);
        return ReadResult(result);
    }

    public static McpCallResult ReadResult(JsonNode? result)
    {
        var text = new StringBuilder();
        foreach (var part in result?["content"]?.AsArray() ?? [])
        {
            var piece = part?["type"]?.GetValue<string>() switch
            {
                "text" => part["text"]?.GetValue<string>(),
                "resource" => part["resource"]?["text"]?.GetValue<string>() ?? $"[Datei {part["resource"]?["uri"]}]",
                "resource_link" => $"[Link {part["uri"]}]",
                "image" => "[Bild]",
                "audio" => "[Ton]",
                _ => null,
            };
            if (!string.IsNullOrEmpty(piece))
            {
                text.Append(text.Length > 0 ? "\n" : "").Append(piece);
            }
        }

        if (text.Length == 0 && result?["structuredContent"] is { } structured)
        {
            text.Append(structured.ToJsonString());
        }

        return new McpCallResult(text.ToString(), result?["isError"]?.GetValue<bool>() == true);
    }

    public ValueTask DisposeAsync() => transport.DisposeAsync();
}

/// <summary>Fehler, den der Server meldet (JSON-RPC error) oder wenn die Leitung abbricht.</summary>
public sealed class McpException(string message) : Exception(message);

/// <summary>stdio: der Server ist ein Prozess, eine JSON-Nachricht pro Zeile.</summary>
public sealed class McpStdioTransport : IMcpTransport
{
    private readonly Process _process;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Queue<string> _errors = new();
    private long _nextId;

    private McpStdioTransport(Process process)
    {
        _process = process;
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(ReadErrorsAsync);
    }

    /// <summary>Startet den Befehl. Ohne .exe über cmd.exe, damit npx, uvx und .cmd/.bat gehen.</summary>
    public static McpStdioTransport Start(string command)
    {
        var (file, arguments) = Split(command);
        if (file.Length == 0)
        {
            throw new McpException("Kein Befehl angegeben.");
        }

        var direct = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(direct ? file : "cmd.exe", direct ? arguments : $"/d /s /c \"{command.Trim()}\"")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        var process = Process.Start(info) ?? throw new McpException($"„{file}“ liess sich nicht starten.");
        return new McpStdioTransport(process);
    }

    public static (string File, string Arguments) Split(string command)
    {
        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end < 0 ? (text.Trim('"'), "") : (text[1..end], text[(end + 1)..].Trim());
        }

        var space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
    }

    public async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            await SendAsync(Message(method, parameters, id), ct).ConfigureAwait(false);
            using var registration = ct.Register(() => answer.TrySetCanceled(ct));
            return await answer.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public Task NotifyAsync(string method, CancellationToken ct) => SendAsync(Message(method, null, null), ct);

    internal static JsonObject Message(string method, JsonObject? parameters, long? id)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0" };
        if (id is { } value)
        {
            message["id"] = value;
        }

        message["method"] = method;
        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        return message;
    }

    private async Task SendAsync(JsonObject message, CancellationToken ct)
    {
        if (_process.HasExited)
        {
            throw new McpException("Der Server läuft nicht mehr." + LastErrors());
        }

        await _write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.TrimStart().StartsWith('{'))
                {
                    HandleMessage(line, _pending, reply => _ = SendAsync(reply, CancellationToken.None));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        var error = new McpException("Der Server hat sich beendet." + LastErrors());
        foreach (var waiting in _pending.Values)
        {
            waiting.TrySetException(error);
        }
    }

    /// <summary>Ordnet eine Antwort ihrer Anfrage zu. Anfragen des Servers an uns (z.B. ping) beantwortet <paramref name="reply"/>.</summary>
    internal static void HandleMessage(string line, ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> pending, Action<JsonObject>? reply)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return;
        }

        if (node is not JsonObject message || message["id"] is not JsonValue idValue || !idValue.TryGetValue<long>(out var id))
        {
            return;
        }

        if (message["method"] is not null)
        {
            reply?.Invoke(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() });
            return;
        }

        if (!pending.TryGetValue(id, out var waiting))
        {
            return;
        }

        if (message["error"] is { } error)
        {
            waiting.TrySetException(new McpException(error["message"]?.GetValue<string>() ?? error.ToJsonString()));
        }
        else
        {
            waiting.TrySetResult(message["result"]?.DeepClone());
        }
    }

    private async Task ReadErrorsAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_errors)
                {
                    _errors.Enqueue(line);
                    while (_errors.Count > 5)
                    {
                        _errors.Dequeue();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private string LastErrors()
    {
        lock (_errors)
        {
            return _errors.Count == 0 ? "" : " Meldung: " + string.Join(" | ", _errors);
        }
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        _process.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>HTTP (Streamable HTTP): jede Nachricht ein POST, Antwort als JSON oder als Ereignis-Strom (SSE).</summary>
public sealed class McpHttpTransport(HttpClient http, string url) : IMcpTransport
{
    private string? _session;
    private long _nextId;

    public async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        using var response = await PostAsync(McpStdioTransport.Message(method, parameters, id), ct).ConfigureAwait(false);
        var pending = new ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>>();
        var answer = new TaskCompletionSource<JsonNode?>();
        pending[id] = answer;

        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
            var data = new StringBuilder();
            while (!answer.Task.IsCompleted && await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    data.Append(line[5..].TrimStart());
                }
                else if (line.Length == 0 && data.Length > 0)
                {
                    McpStdioTransport.HandleMessage(data.ToString(), pending, null);
                    data.Clear();
                }
            }

            if (data.Length > 0)
            {
                McpStdioTransport.HandleMessage(data.ToString(), pending, null);
            }
        }
        else
        {
            McpStdioTransport.HandleMessage(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), pending, null);
        }

        return answer.Task.IsCompleted ? await answer.Task.ConfigureAwait(false) : throw new McpException("Der Server hat nicht geantwortet.");
    }

    public async Task NotifyAsync(string method, CancellationToken ct)
    {
        using var response = await PostAsync(McpStdioTransport.Message(method, null, null), ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> PostAsync(JsonObject message, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", McpClient.ProtocolVersion);
        if (_session is not null)
        {
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
        }

        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new McpException($"Der Server antwortet mit HTTP {status}.");
        }

        if (response.Headers.TryGetValues("Mcp-Session-Id", out var values))
        {
            _session = values.FirstOrDefault() ?? _session;
        }

        return response;
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, url);
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var _ = await http.SendAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
        }
    }
}
