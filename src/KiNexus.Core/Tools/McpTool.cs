using System.Text;
using System.Text.RegularExpressions;
using KiNexus.Core.Kis;
using KiNexus.Core.Mcp;

namespace KiNexus.Core.Tools;

/// <summary>
/// Externe Tools (Bauplan Module, MCP-Anschluss): die Werkzeuge der eingerichteten MCP-Server in einem Unter-Chat.
/// Werkzeugnamen: <c>server__werkzeug</c>. Vor jedem Aufruf fragt es nach, ausser der Server ist als vertrauenswürdig markiert.
/// </summary>
public sealed partial class McpTool(McpHub hub, Func<int> maxSteps) : ITool
{
    public const int MaxChars = 12_000;

    public string Name => "externe_tools";

    public string DisplayName => "Externe Tools (MCP)";

    public string ShortDescription
    {
        get
        {
            var names = hub.Enabled.Select(s => s.Name).ToList();
            return "Werkzeuge fremder Programme über MCP"
                + (names.Count > 0 ? $" (Server: {string.Join(", ", names)})" : "")
                + ". Nutzen, wenn der Benutzer etwas will, das diese Server können.";
        }
    }

    public string? Unavailable(KiProfile ki) => hub.Enabled.Count == 0 ? "Kein MCP-Server eingerichtet (Einstellungen → Tools)." : null;

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var problems = new List<string>();
        host.Report(new ToolStep("hinweis", "Verbindet mit den MCP-Servern …"));
        var connections = await hub.ConnectAllAsync(problems, ct).ConfigureAwait(false);
        foreach (var problem in problems)
        {
            host.Report(new ToolStep("hinweis", $"Nicht erreichbar: {problem}"));
        }

        var tools = Build(connections, host);
        if (tools.Count == 0)
        {
            return ToolResult.Error(problems.Count > 0
                ? $"Kein MCP-Server erreichbar. {string.Join(" ", problems)}"
                : "Die MCP-Server bieten keine Werkzeuge an.");
        }

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(connections, problems), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: MaxChars, MaxAnswerTokens: 2048), ct).ConfigureAwait(false);
        return result.Text.Length == 0 ? ToolResult.Error("Die externen Tools haben kein Ergebnis geliefert.") : new ToolResult(result.Text);
    }

    public static string Instructions(IReadOnlyList<McpHub.Connection> connections, IReadOnlyList<string> problems)
    {
        var text = new StringBuilder("""
            Du erledigst einen Auftrag für eine andere KI mit Werkzeugen fremder Programme (MCP-Server).
            Werkzeugnamen: server__werkzeug. Nimm nur die Werkzeuge, die zum Auftrag passen. Erfinde keine Ergebnisse.
            Meldet ein Werkzeug einen Fehler oder lehnt der Benutzer ab: nicht stur wiederholen, sondern erklären.
            Antwort am Ende (ohne Werkzeug): auf Deutsch, kurz, mit den wichtigen Ergebnissen.

            Server:
            """);
        foreach (var connection in connections)
        {
            text.Append($"\n- {connection.Config.Name}: {connection.Tools.Count} Werkzeuge");
        }

        if (problems.Count > 0)
        {
            text.Append($"\nNicht erreichbar: {string.Join("; ", problems)}");
        }

        return text.ToString();
    }

    public static IReadOnlyList<SubTool> Build(IReadOnlyList<McpHub.Connection> connections, IToolHost host)
    {
        var tools = new List<SubTool>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var connection in connections)
        {
            foreach (var info in connection.Tools)
            {
                var name = ToolName(connection.Config.Name, info.Name);
                for (var i = 2; !used.Add(name); i++)
                {
                    name = $"{ToolName(connection.Config.Name, info.Name)}_{i}";
                }

                var config = connection.Config;
                var client = connection.Client;
                var description = info.Description.Length > 600 ? info.Description[..600] + " …" : info.Description;
                tools.Add(new SubTool(name, $"[{config.Name}] {description}", info.InputSchema, async (args, token) =>
                {
                    var shown = args.ValueKind == System.Text.Json.JsonValueKind.Object ? args.GetRawText() : "{}";
                    if (config.AskBeforeCall && !await host.ConfirmAsync("Externes Tool ausführen?",
                            $"Die KI möchte beim MCP-Server „{config.Name}“ das Werkzeug „{info.Name}“ ausführen mit:\n\n{(shown.Length > 1500 ? shown[..1500] + " …" : shown)}",
                            "Ausführen", ConfirmRisk.High).ConfigureAwait(false))
                    {
                        host.Report(new ToolStep("hinweis", $"Abgelehnt: {config.Name} → {info.Name}"));
                        return new SubToolOutput("Der Benutzer hat diesen Aufruf abgelehnt. Nichts ausgeführt.");
                    }

                    host.Report(new ToolStep("hinweis", $"{config.Name} → {info.Name}"));
                    try
                    {
                        var answer = await client.CallToolAsync(info.Name, args, token).ConfigureAwait(false);
                        var text = answer.Text.Length == 0 ? "(keine Ausgabe)" : answer.Text;
                        return new SubToolOutput(answer.IsError ? $"Fehler vom Server: {text}" : text);
                    }
                    catch (McpException ex)
                    {
                        return new SubToolOutput($"Der Server „{config.Name}“ meldet: {ex.Message}");
                    }
                }));
            }
        }

        return tools;
    }

    /// <summary>Werkzeugname für das Modell: nur a–z, 0–9 und _, höchstens 64 Zeichen.</summary>
    public static string ToolName(string server, string tool)
    {
        var name = $"{Clean(server)}__{Clean(tool)}";
        return name.Length > 64 ? name[..64] : name;
    }

    private static string Clean(string text) => NotAllowed().Replace(text.Trim().ToLowerInvariant(), "_").Trim('_') is { Length: > 0 } clean ? clean : "x";

    [GeneratedRegex("[^a-z0-9_]+")]
    private static partial Regex NotAllowed();
}
