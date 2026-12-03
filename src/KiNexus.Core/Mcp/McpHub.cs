namespace KiNexus.Core.Mcp;

/// <summary>
/// Hält die Verbindungen zu den MCP-Servern. Verbindet erst beim ersten Gebrauch und hält sie offen,
/// bis sich der Eintrag ändert oder die App schliesst (dann werden die Server-Prozesse beendet).
/// </summary>
public sealed class McpHub(Func<IReadOnlyList<McpServerConfig>> servers, HttpClient http) : IAsyncDisposable
{
    private readonly Dictionary<string, (string Key, McpClient Client, IReadOnlyList<McpToolInfo> Tools)> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lock = new(1, 1);

    public IReadOnlyList<McpServerConfig> Enabled => [.. servers().Where(s => s.Enabled && s.Name.Trim().Length > 0 && s.Command.Trim().Length > 0)];

    /// <summary>Ein verbundener Server mit seinen (erlaubten) Werkzeugen.</summary>
    public sealed record Connection(McpServerConfig Config, McpClient Client, IReadOnlyList<McpToolInfo> Tools);

    /// <summary>Verbindet alle eingeschalteten Server. Fehler pro Server landen in <paramref name="problems"/>.</summary>
    public async Task<IReadOnlyList<Connection>> ConnectAllAsync(List<string> problems, CancellationToken ct)
    {
        var result = new List<Connection>();
        foreach (var config in Enabled)
        {
            try
            {
                result.Add(await ConnectAsync(config, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is McpException or IOException or HttpRequestException or TimeoutException or OperationCanceledException
                or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                problems.Add($"{config.Name}: {ex.Message}");
            }
        }

        return result;
    }

    public async Task<Connection> ConnectAsync(McpServerConfig config, CancellationToken ct)
    {
        var key = $"{config.Command}|{config.OnlyTools}";
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_open.TryGetValue(config.Name, out var open))
            {
                if (open.Key == key)
                {
                    return new Connection(config, open.Client, open.Tools);
                }

                _open.Remove(config.Name);
                await open.Client.DisposeAsync().ConfigureAwait(false);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            McpClient client;
            try
            {
                client = await McpClient.ConnectAsync(config, http, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new McpException("Keine Antwort innert 60 s.");
            }

            try
            {
                var tools = (await client.ListToolsAsync(timeout.Token).ConfigureAwait(false)).Where(t => config.Allows(t.Name)).ToList();
                _open[config.Name] = (key, client, tools);
                return new Connection(config, client, tools);
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Trennt einen Server (z.B. nach einem Absturz, damit der nächste Gebrauch neu startet).</summary>
    public async Task DropAsync(string name)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_open.Remove(name, out var open))
            {
                await open.Client.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var open in _open.Values)
        {
            await open.Client.DisposeAsync().ConfigureAwait(false);
        }

        _open.Clear();
    }
}
